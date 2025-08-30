using System;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.World;

public sealed class ShrineGuard : GlobalTile
{
	static int botActing;
	static int bulbAllowed;
	static int larvaAllowed;

	// True while a buddy is running its own update (set by BotBrain.Tick). Guards the
	// Plantera bulb against bot mining and tells TileSync to ship the bot's tile edits
	// to multiplayer clients.
	public static bool IsBotActing => botActing > 0;

	// Non-allocating scope entered once around each buddy's brain tick.
	public static BotActionScope ActAsBot()
	{
		botActing++;
		return default;
	}

	public readonly struct BotActionScope : IDisposable
	{
		public void Dispose() => botActing--;
	}

	public static IDisposable AllowBulb() => new Scope(() => bulbAllowed++, () => bulbAllowed--);

	// Entered only by the Queen Bee ritual while it deliberately breaks the larva, so buddies don't
	// destroy the Queen Bee summon in passing the way they are kept off the Plantera bulb.
	public static IDisposable AllowLarva() => new Scope(() => larvaAllowed++, () => larvaAllowed--);

	public override void KillTile(int i, int j, int type, ref bool fail, ref bool effectOnly, ref bool noItem)
	{
		if (type == TileID.PlanteraBulb && bulbAllowed == 0 && (botActing > 0 || !PlayerNear(i, j)))
			fail = true;
		if (type == TileID.Larva && larvaAllowed == 0 && (botActing > 0 || !PlayerNear(i, j)))
			fail = true;
	}

	public override bool CanKillTile(int i, int j, int type, ref bool blockDamaged) => !GuardsBulb(i, j) && !GuardsLarva(i, j, type);

	public override bool CanExplode(int i, int j, int type) => !GuardsBulb(i, j) && !GuardsLarva(i, j, type);

	static bool GuardsBulb(int i, int j) =>
		bulbAllowed == 0 && WorldGen.InWorld(i, j - 1, 2) && Main.tile[i, j - 1].HasTile && Main.tile[i, j - 1].TileType == TileID.PlanteraBulb && (botActing > 0 || !PlayerNear(i, j));

	static bool GuardsLarva(int i, int j, int type) =>
		larvaAllowed == 0 && (type == TileID.Larva || WorldGen.InWorld(i, j, 2) && Main.tile[i, j].HasTile && Main.tile[i, j].TileType == TileID.Larva) && (botActing > 0 || !PlayerNear(i, j));

	const float PlayerReach = 16f * 30f;

	static bool PlayerNear(int i, int j)
	{
		var bulb = new Vector2(i * 16f, j * 16f);
		return Main.player.Any(player => player.active && !player.dead && Vector2.Distance(player.Center, bulb) < PlayerReach && !Systems.BotWorldSystem.Bots.Any(bot => bot.Avatar == player));
	}

	sealed class Scope : IDisposable
	{
		readonly Action exit;

		public Scope(Action enter, Action exit)
		{
			enter();
			this.exit = exit;
		}

		public void Dispose() => exit();
	}
}
