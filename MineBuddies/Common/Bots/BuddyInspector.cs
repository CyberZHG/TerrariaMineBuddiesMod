using System.IO;
using MineBuddies.Common.Systems;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;
using Terraria.UI;

namespace MineBuddies.Common.Bots;

// Right-click a buddy to open its bag and worn gear in a read-only chest-style panel.
// In single-player the buddy's hidden avatar is local, so it is read live. In
// multiplayer the avatar lives on the server, so the client asks for a snapshot and
// the server replies; the panel refreshes the snapshot periodically while open.
public static class BuddyInspector
{
	const int InventorySlots = 50;   // the main bag
	const int EquipSlots = 10;       // armour 0-2 + accessories 3-9
	const int MiscSlots = 5;         // pet, light pet, minecart, mount, hook

	public static int OpenBotId { get; private set; } = -1;

	static readonly Item[] inventory = Fresh(InventorySlots);
	static readonly Item[] equips = Fresh(EquipSlots);
	static readonly Item[] misc = Fresh(MiscSlots);
	static int snapshotFor = -1;     // the bot the client snapshot currently holds
	static uint lastRequestAt;

	const uint RefreshTicks = 60;

	static Item[] Fresh(int n)
	{
		var a = new Item[n];
		for (int i = 0; i < n; i++)
			a[i] = new Item();
		return a;
	}

	public static void Reset()
	{
		OpenBotId = -1;
		snapshotFor = -1;
	}

	public static void Toggle(int botId)
	{
		if (OpenBotId == botId)
		{
			Close();
			return;
		}
		OpenBotId = botId;
		snapshotFor = -1;
		if (Main.netMode == NetmodeID.MultiplayerClient)
			SendRequest(botId);
	}

	public static void Close() => OpenBotId = -1;

	// Keep the displayed items current: read the live avatar in single-player, or
	// re-request a snapshot from the server now and then in multiplayer.
	public static void Refresh()
	{
		if (OpenBotId < 0)
			return;
		var bot = BotWorldSystem.FindBot(OpenBotId);
		if (bot is not { IsAlive: true })
		{
			Close();
			return;
		}
		if (Main.netMode == NetmodeID.SinglePlayer)
		{
			CopyFrom(bot.Avatar);
			snapshotFor = OpenBotId;
		}
		else if (Main.netMode == NetmodeID.MultiplayerClient && Main.GameUpdateCount - lastRequestAt > RefreshTicks)
		{
			SendRequest(OpenBotId);
		}
	}

	public static bool HasSnapshot => snapshotFor == OpenBotId;

	public static Item[] Inventory => inventory;
	public static Item[] Equips => equips;
	public static Item[] Misc => misc;

	static void CopyFrom(Player avatar)
	{
		for (int i = 0; i < InventorySlots; i++)
			inventory[i] = avatar.inventory[i] ?? new Item();
		for (int i = 0; i < EquipSlots; i++)
			equips[i] = avatar.armor[i] ?? new Item();
		for (int i = 0; i < MiscSlots; i++)
			misc[i] = avatar.miscEquips[i] ?? new Item();
	}

	// ---- networking ----

	static Mod Mod => ModContent.GetInstance<MineBuddies>();

	static void SendRequest(int botId)
	{
		lastRequestAt = Main.GameUpdateCount;
		var packet = Mod.GetPacket();
		packet.Write((byte)BuddyMessage.InspectRequest);
		packet.Write(botId);
		packet.Send();
	}

	// Server: a client asked for a buddy's gear; reply to just that client.
	public static void ReceiveRequest(BinaryReader reader, int fromClient)
	{
		int botId = reader.ReadInt32();
		if (Main.netMode != NetmodeID.Server)
			return;
		var bot = BotWorldSystem.FindBot(botId);
		if (bot is not { IsAlive: true })
			return;
		var packet = Mod.GetPacket();
		packet.Write((byte)BuddyMessage.InspectReply);
		packet.Write(botId);
		var avatar = bot.Avatar;
		for (int i = 0; i < InventorySlots; i++)
			ItemIO.Send(avatar.inventory[i] ?? new Item(), packet, writeStack: true);
		for (int i = 0; i < EquipSlots; i++)
			ItemIO.Send(avatar.armor[i] ?? new Item(), packet, writeStack: true);
		for (int i = 0; i < MiscSlots; i++)
			ItemIO.Send(avatar.miscEquips[i] ?? new Item(), packet, writeStack: true);
		packet.Send(fromClient);
	}

	// Client: the server sent a buddy's gear snapshot.
	public static void ReceiveReply(BinaryReader reader)
	{
		int botId = reader.ReadInt32();
		for (int i = 0; i < InventorySlots; i++)
			inventory[i] = ItemIO.Receive(reader, readStack: true);
		for (int i = 0; i < EquipSlots; i++)
			equips[i] = ItemIO.Receive(reader, readStack: true);
		for (int i = 0; i < MiscSlots; i++)
			misc[i] = ItemIO.Receive(reader, readStack: true);
		snapshotFor = botId;
	}
}

// Client-side input + drawing for the inspector panel.
public sealed class BuddyInspectorSystem : ModSystem
{
	bool prevRight;

	public override void PostUpdateInput()
	{
		if (Main.dedServ || Main.gameMenu)
			return;
		BuddyInspector.Refresh();
		if (BuddyInspector.OpenBotId >= 0 && Main.keyState.IsKeyDown(Microsoft.Xna.Framework.Input.Keys.Escape))
			BuddyInspector.Close();

		bool press = Main.mouseRight && !prevRight;
		prevRight = Main.mouseRight;
		if (!press || Main.LocalPlayer == null || Main.LocalPlayer.mouseInterface || Main.LocalPlayer.talkNPC >= 0 || Main.playerInventory)
			return;
		var world = Main.MouseWorld;
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not Content.NPCs.BotNPC bot || bot.BotId < 0)
				continue;
			if (!npc.Hitbox.Contains((int)world.X, (int)world.Y))
				continue;
			BuddyInspector.Toggle(bot.BotId);
			Main.mouseRight = false;
			Main.mouseRightRelease = false;
			break;
		}
	}

	public override void ModifyInterfaceLayers(System.Collections.Generic.List<GameInterfaceLayer> layers)
	{
		if (BuddyInspector.OpenBotId < 0)
			return;
		int anchor = layers.FindIndex(layer => layer.Name == "Vanilla: Inventory");
		if (anchor < 0)
			anchor = layers.Count - 1;
		layers.Insert(anchor + 1, new LegacyGameInterfaceLayer("MineBuddies: Buddy Inspector", Draw, InterfaceScaleType.None));
	}

	static bool Draw()
	{
		int id = BuddyInspector.OpenBotId;
		if (id < 0)
			return true;
		var bot = BotWorldSystem.FindBot(id);
		if (bot is not { IsAlive: true })
		{
			BuddyInspector.Close();
			return true;
		}

		var sb = Main.spriteBatch;
		float scale = 0.72f;
		Main.inventoryScale = scale;
		int pitch = (int)(TextureAssets.InventoryBack.Value.Width * scale) + 4;
		const int cols = 10, rows = 5, pad = 14;
		int gridW = cols * pitch;
		int panelW = gridW + pad * 2;
		int equipRows = 2; // armour/accessory row + misc row
		int panelH = 30 + rows * pitch + 24 + equipRows * (pitch + 18) + pad + (18 + Input.BuddyOrderBar.Height);
		int x0 = (Main.screenWidth - panelW) / 2;
		int y0 = 96;

		var panel = new Rectangle(x0, y0, panelW, panelH);
		sb.Draw(TextureAssets.MagicPixel.Value, panel, new Color(20, 22, 40) * 0.92f);
		DrawBorder(sb, panel, bot.Faction.Color * 0.8f);

		int cx = x0 + pad, cy = y0 + 8;
		Utils.DrawBorderString(sb, Language.GetTextValue("Mods.MineBuddies.Inspect.Title", bot.Name), new Vector2(cx, cy), Color.White, 0.9f);

		// Close button.
		var close = new Rectangle(x0 + panelW - 22, y0 + 6, 16, 16);
		bool overClose = close.Contains(Main.mouseX, Main.mouseY);
		Utils.DrawBorderString(sb, "X", new Vector2(close.X, close.Y), overClose ? Color.Red : Color.LightGray, 0.9f);
		if (overClose)
		{
			Main.LocalPlayer.mouseInterface = true;
			if (Main.mouseLeft && Main.mouseLeftRelease)
			{
				Main.mouseLeftRelease = false;
				BuddyInspector.Close();
				return true;
			}
		}

		bool haveData = BuddyInspector.HasSnapshot;
		int gridY = y0 + 30;
		if (!haveData)
		{
			Utils.DrawBorderString(sb, Language.GetTextValue("Mods.MineBuddies.Inspect.Loading"), new Vector2(cx, gridY + 10), Color.LightGray, 0.8f);
			BlockWorld(panel);
			return true;
		}

		// Main bag, chest-style.
		for (int i = 0; i < 50; i++)
		{
			int col = i % cols, row = i / cols;
			DrawSlot(sb, BuddyInspector.Inventory[i], x0 + pad + col * pitch, gridY + row * pitch);
		}

		// Armour (0-2) + accessories (3-9).
		int equipY = gridY + rows * pitch + 22;
		Utils.DrawBorderString(sb, Language.GetTextValue("Mods.MineBuddies.Inspect.Gear"), new Vector2(cx, equipY - 18), Color.White, 0.75f);
		for (int i = 0; i < 10; i++)
			DrawSlot(sb, BuddyInspector.Equips[i], x0 + pad + i * pitch, equipY);

		// Misc equips (pet / light pet / minecart / mount / hook).
		int miscY = equipY + pitch + 18;
		Utils.DrawBorderString(sb, Language.GetTextValue("Mods.MineBuddies.Inspect.Equipment"), new Vector2(cx, miscY - 18), Color.White, 0.75f);
		for (int i = 0; i < 5; i++)
			DrawSlot(sb, BuddyInspector.Misc[i], x0 + pad + i * pitch, miscY);

		// Global orders for every buddy (not just this one).
		int ordersY = miscY + pitch + 18;
		Utils.DrawBorderString(sb, Language.GetTextValue("Mods.MineBuddies.Inspect.AllBuddies"), new Vector2(cx, ordersY - 18), Color.White, 0.75f);
		Input.BuddyOrderBar.DrawRow(sb, cx, ordersY);

		BlockWorld(panel);
		return true;
	}

	static void DrawSlot(SpriteBatch sb, Item item, int x, int y)
	{
		var pos = new Vector2(x, y);
		var slotRect = new Rectangle(x, y, (int)(TextureAssets.InventoryBack.Value.Width * Main.inventoryScale), (int)(TextureAssets.InventoryBack.Value.Height * Main.inventoryScale));
		ItemSlot.Draw(sb, ref item, ItemSlot.Context.ChestItem, pos);
		if (slotRect.Contains(Main.mouseX, Main.mouseY) && item != null && !item.IsAir)
		{
			Main.LocalPlayer.mouseInterface = true;
			Main.HoverItem = item.Clone();
			Main.hoverItemName = item.Name;
		}
	}

	static void BlockWorld(Rectangle panel)
	{
		if (panel.Contains(Main.mouseX, Main.mouseY))
			Main.LocalPlayer.mouseInterface = true;
	}

	static void DrawBorder(SpriteBatch sb, Rectangle r, Color c)
	{
		var px = TextureAssets.MagicPixel.Value;
		sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, 2), c);
		sb.Draw(px, new Rectangle(r.X, r.Bottom - 2, r.Width, 2), c);
		sb.Draw(px, new Rectangle(r.X, r.Y, 2, r.Height), c);
		sb.Draw(px, new Rectangle(r.Right - 2, r.Y, 2, r.Height), c);
	}
}
