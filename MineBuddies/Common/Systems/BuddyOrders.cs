using System.IO;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MineBuddies.Common.Systems;

public enum OrderMode : byte
{
	Normal, // buddies act on their own
	Hold    // buddies wait where they are
}

// One set of standing orders shared by every buddy, toggled from the keybinds, the
// on-screen strip, chat commands or the right-click inspector. Buddies run only on the
// host, so a client turns a toggle into a request packet; the host applies it and
// echoes the new state back so every client's UI shows the truth. Persisted with the
// world.
public sealed class BuddyOrders : ModSystem
{
	public static OrderMode Mode { get; private set; }
	public static bool NoDig { get; private set; }
	public static bool NoPlace { get; private set; }

	public static OrderMode NextMode => (OrderMode)(((byte)Mode + 1) % 2);

	static uint announceAt;

	public override void OnWorldLoad()
	{
		// A joining client clears to defaults, then asks the host for the real state.
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			Mode = OrderMode.Normal;
			NoDig = NoPlace = false;
			Send(Mode, NoDig, NoPlace, toClient: -1, query: true);
		}
		// Remind the player if the buddies are parked on Hold, once the (possibly synced) state
		// has settled — so a world entered with buddies holding doesn't look like they're just
		// refusing to come.
		announceAt = Main.GameUpdateCount + 180;
	}

	public override void PostUpdateEverything()
	{
		if (announceAt == 0 || Main.GameUpdateCount < announceAt)
			return;
		announceAt = 0;
		if (Mode == OrderMode.Hold && !Main.dedServ && !Main.gameMenu)
			Main.NewText(Terraria.Localization.Language.GetTextValue("Mods.MineBuddies.UI.BuddiesHolding"), 255, 220, 120);
	}

	public override void SaveWorldData(TagCompound tag)
	{
		tag["ordersMode"] = (byte)Mode;
		tag["ordersNoDig"] = NoDig;
		tag["ordersNoPlace"] = NoPlace;
	}

	public override void LoadWorldData(TagCompound tag)
	{
		byte mode = tag.GetByte("ordersMode");
		Mode = mode <= (byte)OrderMode.Hold ? (OrderMode)mode : OrderMode.Normal;
		NoDig = tag.GetBool("ordersNoDig");
		NoPlace = tag.GetBool("ordersNoPlace");
	}

	// Called by every control surface. On a client it asks the host; otherwise it
	// applies at once and (on a server) tells the clients.
	public static void Request(OrderMode mode, bool noDig, bool noPlace)
	{
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			Send(mode, noDig, noPlace, toClient: -1, query: false);
			return;
		}
		Apply(mode, noDig, noPlace);
		if (Main.netMode == NetmodeID.Server)
			Send(mode, noDig, noPlace, toClient: -1, query: false);
	}

	public static void CycleMode() => Request((OrderMode)(((byte)Mode + 1) % 2), NoDig, NoPlace);
	public static void SetMode(OrderMode mode) => Request(mode, NoDig, NoPlace);
	public static void ToggleNoDig() => Request(Mode, !NoDig, NoPlace);
	public static void ToggleNoPlace() => Request(Mode, NoDig, !NoPlace);

	static void Apply(OrderMode mode, bool noDig, bool noPlace)
	{
		// Leaving Hold drops every buddy's hold spot, so the next Hold anchors afresh.
		if (mode != OrderMode.Hold && Mode == OrderMode.Hold)
		{
			foreach (var bot in BotWorldSystem.Bots)
				bot.HoldAnchor = null;
		}
		Mode = mode;
		NoDig = noDig;
		NoPlace = noPlace;
	}

	static void Send(OrderMode mode, bool noDig, bool noPlace, int toClient, bool query)
	{
		var mod = ModContent.GetInstance<MineBuddies>();
		var packet = mod.GetPacket();
		packet.Write((byte)BuddyMessage.Orders);
		packet.Write(query);
		packet.Write((byte)mode);
		packet.Write(noDig);
		packet.Write(noPlace);
		packet.Send(toClient);
	}

	// Host: a query → reply to that client with the current state (don't change it);
	// a change from a client → apply and relay to everyone. Client: store what the
	// host sent, for the UI to show.
	public static void Receive(BinaryReader reader, int whoAmI)
	{
		bool query = reader.ReadBoolean();
		var mode = (OrderMode)reader.ReadByte();
		bool noDig = reader.ReadBoolean();
		bool noPlace = reader.ReadBoolean();
		if (query)
		{
			if (Main.netMode == NetmodeID.Server)
				Send(Mode, NoDig, NoPlace, toClient: whoAmI, query: false);
			return;
		}
		Apply(mode, noDig, noPlace);
		if (Main.netMode == NetmodeID.Server)
			Send(mode, noDig, noPlace, toClient: -1, query: false);
	}

	public static string Describe() =>
		(Mode == OrderMode.Hold ? "Hold position" : "Work freely")
		+ (NoDig ? ", no digging" : "") + (NoPlace ? ", no placing" : "");
}
