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

public enum FollowSpacing : byte
{
	Near,    // buddies crowd in close
	Default, // the per-buddy spread they were born with
	Far      // buddies trail well back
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
	public static FollowSpacing Spacing { get; private set; } = FollowSpacing.Default;

	// When the crew's spacing was last changed. FollowTask uses this to re-close buddies to the
	// new distance at once (even those sitting inside the old hysteresis band), so picking Near
	// visibly pulls everyone in instead of waiting for them to drift out and re-settle.
	public static uint SpacingChangedAt { get; private set; }

	public static OrderMode NextMode => (OrderMode)(((byte)Mode + 1) % 2);
	public static FollowSpacing NextSpacing => (FollowSpacing)(((byte)Spacing + 1) % 3);

	// Scales each buddy's own follow distance so the whole crew tightens up or spreads out
	// together, without losing the per-buddy spread that keeps them from stacking.
	public static float SpacingScale => Spacing switch
	{
		FollowSpacing.Near => 0.6f,
		FollowSpacing.Far => 1.8f,
		_ => 1f
	};

	static uint announceAt;

	public override void OnWorldLoad()
	{
		// A joining client clears to defaults, then asks the host for the real state.
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			Mode = OrderMode.Normal;
			NoDig = NoPlace = false;
			Spacing = FollowSpacing.Default;
			Send(Mode, NoDig, NoPlace, Spacing, toClient: -1, query: true);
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
		tag["ordersSpacing"] = (byte)Spacing;
	}

	public override void LoadWorldData(TagCompound tag)
	{
		byte mode = tag.GetByte("ordersMode");
		Mode = mode <= (byte)OrderMode.Hold ? (OrderMode)mode : OrderMode.Normal;
		NoDig = tag.GetBool("ordersNoDig");
		NoPlace = tag.GetBool("ordersNoPlace");
		byte spacing = tag.GetByte("ordersSpacing");
		Spacing = spacing <= (byte)FollowSpacing.Far ? (FollowSpacing)spacing : FollowSpacing.Default;
	}

	// Called by every control surface. On a client it asks the host; otherwise it
	// applies at once and (on a server) tells the clients.
	public static void Request(OrderMode mode, bool noDig, bool noPlace, FollowSpacing spacing)
	{
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			Send(mode, noDig, noPlace, spacing, toClient: -1, query: false);
			return;
		}
		Apply(mode, noDig, noPlace, spacing);
		if (Main.netMode == NetmodeID.Server)
			Send(mode, noDig, noPlace, spacing, toClient: -1, query: false);
	}

	public static void CycleMode() => Request((OrderMode)(((byte)Mode + 1) % 2), NoDig, NoPlace, Spacing);
	public static void SetMode(OrderMode mode) => Request(mode, NoDig, NoPlace, Spacing);
	public static void ToggleNoDig() => Request(Mode, !NoDig, NoPlace, Spacing);
	public static void ToggleNoPlace() => Request(Mode, NoDig, !NoPlace, Spacing);
	public static void CycleSpacing() => Request(Mode, NoDig, NoPlace, NextSpacing);
	public static void SetSpacing(FollowSpacing spacing) => Request(Mode, NoDig, NoPlace, spacing);

	static void Apply(OrderMode mode, bool noDig, bool noPlace, FollowSpacing spacing)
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
		if (spacing != Spacing)
			SpacingChangedAt = Main.GameUpdateCount;
		Spacing = spacing;
	}

	static void Send(OrderMode mode, bool noDig, bool noPlace, FollowSpacing spacing, int toClient, bool query)
	{
		var mod = ModContent.GetInstance<MineBuddies>();
		var packet = mod.GetPacket();
		packet.Write((byte)BuddyMessage.Orders);
		packet.Write(query);
		packet.Write((byte)mode);
		packet.Write(noDig);
		packet.Write(noPlace);
		packet.Write((byte)spacing);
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
		var spacing = (FollowSpacing)reader.ReadByte();
		if (query)
		{
			if (Main.netMode == NetmodeID.Server)
				Send(Mode, NoDig, NoPlace, Spacing, toClient: whoAmI, query: false);
			return;
		}
		Apply(mode, noDig, noPlace, spacing);
		if (Main.netMode == NetmodeID.Server)
			Send(mode, noDig, noPlace, spacing, toClient: -1, query: false);
	}

	public static string SpacingName(FollowSpacing spacing) => spacing switch
	{
		FollowSpacing.Near => "close",
		FollowSpacing.Far => "far back",
		_ => "default spacing"
	};

	public static string Describe() =>
		(Mode == OrderMode.Hold ? "Hold position" : "Work freely")
		+ (NoDig ? ", no digging" : "") + (NoPlace ? ", no placing" : "")
		+ ", " + SpacingName(Spacing);
}
