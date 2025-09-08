using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;
using MineBuddies.Common.Systems;

namespace MineBuddies.Common.Input;

// A row of clickable chips that set the global buddy orders: the mode (cycles
// Work → Follow → Hold), and the No-dig / No-place toggles. Shared by the standalone
// strip (shown while the inventory is open) and the right-click inspector's "all
// buddies" row. Drawn with InterfaceScaleType.None, so it hit-tests in screen pixels
// like the inspector.
public static class BuddyOrderBar
{
	static readonly Color ModeTone = new(140, 200, 255);
	static readonly Color OnTone = new(120, 220, 120);
	static readonly Color OffTone = new(230, 120, 120);

	public const int Height = 24;

	const string LocPrefix = "Mods.MineBuddies.OrderBar.";

	// allowClicks is false while a host panel (the Commander's Baton) has not yet armed input,
	// so the press that opened the panel can't fall straight through and toggle an order.
	public static float DrawRow(SpriteBatch sb, float x, float y, bool allowClicks = true)
	{
		float start = x;
		x += Chip(sb, Language.GetTextValue(LocPrefix + "Mode", ModeName(BuddyOrders.Mode)), x, y, ModeTone, BuddyOrders.CycleMode, allowClicks);
		x += Chip(sb, Language.GetTextValue(LocPrefix + (BuddyOrders.NoDig ? "DigOff" : "DigOn")), x, y, BuddyOrders.NoDig ? OffTone : OnTone, BuddyOrders.ToggleNoDig, allowClicks);
		x += Chip(sb, Language.GetTextValue(LocPrefix + (BuddyOrders.NoPlace ? "PlaceOff" : "PlaceOn")), x, y, BuddyOrders.NoPlace ? OffTone : OnTone, BuddyOrders.ToggleNoPlace, allowClicks);
		x += Chip(sb, SpacingLabel(), x, y, ModeTone, BuddyOrders.CycleSpacing, allowClicks);
		return x - start;
	}

	const float ChipScale = 0.8f;
	const int ChipPadX = 8;
	const int ChipGap = 6;

	// The width DrawRow will occupy, without drawing — so a host panel can size itself to fit
	// the localized chips (Chinese text is wider than English).
	public static float MeasureRow()
	{
		return ChipW(Language.GetTextValue(LocPrefix + "Mode", ModeName(BuddyOrders.Mode)))
			+ ChipW(Language.GetTextValue(LocPrefix + (BuddyOrders.NoDig ? "DigOff" : "DigOn")))
			+ ChipW(Language.GetTextValue(LocPrefix + (BuddyOrders.NoPlace ? "PlaceOff" : "PlaceOn")))
			+ ChipW(SpacingLabel());
	}

	static string SpacingLabel() => Language.GetTextValue(LocPrefix + "Spacing", Language.GetTextValue(LocPrefix + "Spacing" + BuddyOrders.Spacing));

	static float ChipW(string text) => FontAssets.MouseText.Value.MeasureString(text).X * ChipScale + ChipPadX * 2 + ChipGap;

	static float Chip(SpriteBatch sb, string text, float x, float y, Color color, Action onClick, bool allowClicks = true)
	{
		var font = FontAssets.MouseText.Value;
		var size = font.MeasureString(text) * ChipScale;
		var box = new Rectangle((int)x, (int)y, (int)size.X + ChipPadX * 2, Height - 2);
		bool over = box.Contains(Main.mouseX, Main.mouseY);
		sb.Draw(TextureAssets.MagicPixel.Value, box, new Color(20, 22, 40) * 0.92f);
		DrawBorder(sb, box, (over ? Color.White : color) * 0.85f);
		Utils.DrawBorderString(sb, text, new Vector2(x + ChipPadX, y + 2), over ? Color.White : color, ChipScale);
		if (over && Main.LocalPlayer != null)
		{
			Main.LocalPlayer.mouseInterface = true;
			if (allowClicks && Main.mouseLeft && Main.mouseLeftRelease)
			{
				Main.mouseLeftRelease = false;
				onClick();
			}
		}
		return box.Width + ChipGap;
	}

	static string ModeName(OrderMode mode) => Language.GetTextValue(LocPrefix + (mode == OrderMode.Hold ? "Hold" : "Working"));

	static void DrawBorder(SpriteBatch sb, Rectangle r, Color c)
	{
		var px = TextureAssets.MagicPixel.Value;
		sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, 2), c);
		sb.Draw(px, new Rectangle(r.X, r.Bottom - 2, r.Width, 2), c);
		sb.Draw(px, new Rectangle(r.X, r.Y, 2, r.Height), c);
		sb.Draw(px, new Rectangle(r.Right - 2, r.Y, 2, r.Height), c);
	}
}

// The standalone strip: shown at the top-left while the inventory is open, so a quick
// toggle is a click away without a keybind.
public sealed class BuddyOrderBarSystem : ModSystem
{
	public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
	{
		int anchor = layers.FindIndex(layer => layer.Name == "Vanilla: Inventory");
		if (anchor < 0)
			anchor = layers.Count - 1;
		layers.Insert(anchor + 1, new LegacyGameInterfaceLayer("MineBuddies: Order Bar", Draw, InterfaceScaleType.None));
	}

	static bool Draw()
	{
		if (Main.gameMenu || !Main.playerInventory || Main.dedServ || !ModContent.GetInstance<Config.BuddyClientConfig>().ShowOrderStrip || !AnyBuddy())
			return true;
		BuddyOrderBar.DrawRow(Main.spriteBatch, 20f, Main.screenHeight - 44f);
		return true;
	}

	static bool AnyBuddy()
	{
		foreach (var npc in Main.npc)
		{
			if (npc.active && npc.ModNPC is Content.NPCs.BotNPC { BotId: >= 0 })
				return true;
		}
		return false;
	}
}
