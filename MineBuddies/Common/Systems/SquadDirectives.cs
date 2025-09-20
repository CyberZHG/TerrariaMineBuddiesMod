using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Xna.Framework;
using MineBuddies.Common.World;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

public enum SquadKind : byte
{
	DigToCavity, // tunnel in a direction until it breaks into an open cavity
	DigToEdge,   // tunnel until the world edge or an undiggable tile
	PlatformRun, // lay a platform walkway, digging through anything in the way
	RopeRun      // drop/raise a rope column, never digging
}

public enum SquadDir : byte { Left, Right, Up, Down }

public enum SquadWork : byte { Dig, Platform, Rope }

// A single, transient, whole-squad engineering job the player issues with the Commander's
// Baton: every Work/Normal buddy converges and drives one shared frontier outward from the
// player's position until the job's stop condition is met, then they revert to normal.
// Host-authoritative and not persisted (a fresh world/session starts with none); a client
// turns a command into a request packet and the host echoes the active state back for the
// UI. Only the command (kind/direction/origin) is synced — the frontier and stop bookkeeping
// live on the host, where the buddies actually run.
public sealed class SquadDirectives : ModSystem
{
	public static bool Active { get; private set; }
	public static SquadKind Kind { get; private set; }
	public static SquadDir Dir { get; private set; }
	public static int OriginX { get; private set; }
	public static int OriginY { get; private set; }

	// Host-side progress: the trailing slice that is fully done. Buddies work the window
	// just ahead of it; the host advances it as each slice completes.
	public static int Frontier { get; private set; }

	// A dig job starts where the player stands, whose own body space is already open — so a
	// "cavity" is only called once the tunnel has actually bitten into solid ground, not for
	// that opening room around the origin.
	static bool enteredSolid;

	// When the current job became active, so a build run that can never get its material can
	// give up with a clear message instead of leaving buddies stuck restocking forever.
	public static uint StartedAt { get; private set; }

	const int WorldMargin = 20;
	const uint BuildStallTimeout = 75 * 60;

	public override void OnWorldLoad() => ClearLocal();
	public override void OnWorldUnload() => ClearLocal();

	static void ClearLocal()
	{
		Active = false;
		Frontier = 0;
	}

	// ---------- geometry ----------

	public static int DirSignX => Dir switch { SquadDir.Left => -1, SquadDir.Right => 1, _ => 0 };
	public static int DirSignY => Dir switch { SquadDir.Up => -1, SquadDir.Down => 1, _ => 0 };
	public static bool Horizontal => Dir is SquadDir.Left or SquadDir.Right;

	// The work items that make up the slice `step` tiles out from the origin: for a dig the
	// lane tiles to clear (3 tall across, or a 2-wide shaft down); for a platform run the
	// headroom to clear plus the plank to lay; for a rope run the single rope tile.
	public static IEnumerable<(Point tile, SquadWork work)> WorkAt(int step)
	{
		switch (Kind)
		{
			case SquadKind.DigToCavity:
			case SquadKind.DigToEdge:
				if (Horizontal)
				{
					int x = OriginX + step * DirSignX;
					yield return (new Point(x, OriginY), SquadWork.Dig);
					yield return (new Point(x, OriginY - 1), SquadWork.Dig);
					yield return (new Point(x, OriginY - 2), SquadWork.Dig);
				}
				else
				{
					int y = OriginY + step * DirSignY;
					yield return (new Point(OriginX, y), SquadWork.Dig);
					yield return (new Point(OriginX + 1, y), SquadWork.Dig);
				}
				break;
			case SquadKind.PlatformRun:
			{
				int x = OriginX + step * DirSignX;
				// Clear three tiles of headroom above the walkway and lay a plank one below the
				// feet — but only where there is no floor already, so existing blocks are reused
				// (blocks and planks mixed) rather than dug out and replaced.
				yield return (new Point(x, OriginY - 2), SquadWork.Dig);
				yield return (new Point(x, OriginY - 1), SquadWork.Dig);
				yield return (new Point(x, OriginY), SquadWork.Dig);
				yield return (new Point(x, OriginY + 1), SquadWork.Platform);
				break;
			}
			case SquadKind.RopeRun:
			{
				// A 3-wide channel: clear the tile to the left and right and run the rope up the
				// middle, so it is never walled in.
				int y = OriginY + step * DirSignY;
				yield return (new Point(OriginX - 1, y), SquadWork.Dig);
				yield return (new Point(OriginX + 1, y), SquadWork.Dig);
				yield return (new Point(OriginX, y), SquadWork.Rope);
				break;
			}
		}
	}

	public static bool WorkDone((Point tile, SquadWork work) item) => item.work switch
	{
		// For a rope run the two side columns must be cleared of any rope too: vanilla refuses to
		// place a rope with another rope right beside it, so an existing parallel rope has to come
		// down first or the centre rope can never attach.
		SquadWork.Dig => !IsBlocking(item.tile) && !ClutterToBreak(item.tile)
			&& !(Kind == SquadKind.RopeRun && IsRope(item.tile)),
		SquadWork.Platform => IsWalkableFloor(item.tile),
		SquadWork.Rope => IsRope(item.tile),
		_ => true
	};

	// What it takes for a slice to count as finished: a dig lane fully cleared, a rope laid,
	// or — for a platform run — just the plank down (its headroom clearing is best-effort, so
	// an unbreakable tile overhead never stalls the whole run).
	public static bool SliceDone(int step) => Kind == SquadKind.PlatformRun
		? IsWalkableFloor(new Point(OriginX + step * DirSignX, OriginY + 1))
		: WorkAt(step).All(WorkDone);

	public const int MaxSteps = 2500;

	// A slice counts as open ground (not something to dig) when every lane tile is already
	// passable — used to spot a cavity we have broken into.
	static bool SliceClear(int step) => WorkAt(step).All(item => !IsBlocking(item.tile));

	static bool IsBlocking(Point t) =>
		WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].HasTile && Main.tileSolid[Main.tile[t.X, t.Y].TileType] && !Main.tileSolidTop[Main.tile[t.X, t.Y].TileType];

	static bool IsPlatform(Point t) => WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].HasTile && TileID.Sets.Platforms[Main.tile[t.X, t.Y].TileType];
	static bool IsRope(Point t) => WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].HasTile && Main.tileRope[Main.tile[t.X, t.Y].TileType];
	// A tile the player can stand on: a platform or a solid block (so a platform run reuses
	// existing floor instead of replacing it).
	static bool IsWalkableFloor(Point t) => WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].HasTile
		&& (Main.tileSolid[Main.tile[t.X, t.Y].TileType] || TileID.Sets.Platforms[Main.tile[t.X, t.Y].TileType]);
	static bool IsLava(Point t) => WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].LiquidAmount > 0 && Main.tile[t.X, t.Y].LiquidType == LiquidID.Lava;

	// A pot or statue sitting in the dig lane: knocked down (for its loot and a clean tunnel)
	// unless it's in a player's house or the base, where it's left alone. A protected one is
	// treated as already clear so it never stalls the dig.
	static bool ClutterToBreak(Point t)
	{
		if (!WorldGen.InWorld(t.X, t.Y, 1) || !Main.tile[t.X, t.Y].HasTile)
			return false;
		int type = Main.tile[t.X, t.Y].TileType;
		return (type == TileID.Pots || type == TileID.Statues)
			&& !Building.PlayerHouse.Protects(t.X, t.Y) && !Building.StorageBase.Contains(t.X, t.Y);
	}

	// The world coordinate a buddy heads for to work this item.
	public static Vector2 WorkCenter(Point tile) => new(tile.X * 16f + 8f, tile.Y * 16f + 8f);

	// ---------- progress (host) ----------

	// Buddies work this many slices ahead of the trailing frontier at once, so several can
	// share the face instead of queueing on one tile. A dig-to-cavity run uses no look-ahead,
	// so buddies never pre-dig the slices the cavity check inspects (pre-dug ground would read
	// as an opening and stop the tunnel in the middle of solid rock).
	// Only a dig-to-edge run looks ahead (for throughput). Dig-to-cavity must not pre-dig the
	// slices the cavity check inspects; platform/rope runs must build in order so each plank/
	// rope has its neighbour to attach to (a platform can't be laid in mid-air).
	public static int Window => Kind switch
	{
		// A rope run looks ahead so buddies clear the channel (and spread out) while one strings
		// the rope; native placement keeps the rope itself in order (an unanchored tile just fails).
		SquadKind.RopeRun => 6,
		// A dig face is only reachable within a pickaxe's reach of where a buddy can stand (the dug
		// corridor is single-file, so buddies can't line up far along it). Looking much further just
		// hands a buddy a column it can't reach and sends it walking into solid rock; keep the window
		// to roughly pick reach so buddies claim the nearest columns and dig them in parallel.
		SquadKind.DigToEdge => 4,
		// Dig-to-cavity must not pre-dig the slices the cavity check inspects, and a platform run must lay
		// planks in order (a plank can't hang in mid-air), so those stay on the current slice; spare hands
		// gang up on it via the unclaimed->any claim fallback.
		_ => 0
	};

	public override void PostUpdateWorld()
	{
		if (!Active || Main.netMode == NetmodeID.MultiplayerClient || !BotWorldSystem.IsRunning)
			return;
		// Safety net: a build run that has laid nothing at all after a good while can't get its
		// material (nothing stored, no reachable station/merchant) — end it with a clear message
		// rather than leave it silently active forever.
		if ((Kind is SquadKind.PlatformRun or SquadKind.RopeRun) && Frontier == 0 && Main.GameUpdateCount - StartedAt > BuildStallTimeout)
		{
			Finish("OutOfMaterial");
			return;
		}
		// Advance the trailing frontier over every slice that is finished, stopping the
		// whole job the moment the next step would run past the job's end.
		while (SliceDone(Frontier))
		{
			if (StopsBefore(Frontier + 1, out string reason))
			{
				Finish(reason);
				return;
			}
			Frontier++;
		}
		// The loop stopped at a slice that still needs work (solid to dig / a plank or rope
		// to lay): the job has reached real ground, so cavity-detection is now armed.
		enteredSolid = true;
	}

	// Whether the job should end rather than work the given step.
	static bool StopsBefore(int step, out string reason)
	{
		reason = "Done";
		if (step > MaxSteps)
			return true;
		var sample = WorkAt(step).First().tile;
		if (!WorldGen.InWorld(sample.X, sample.Y, WorldMargin))
		{
			reason = "ReachedEdge";
			return true;
		}
		switch (Kind)
		{
			case SquadKind.DigToCavity:
				// Two already-open slices ahead means we have broken into a real cavity
				// (≥3 tall for a tunnel, ≥2 wide for a shaft) rather than a one-tile gap.
				if (enteredSolid && SliceClear(step) && SliceClear(step + 1))
				{
					reason = "ReachedCavity";
					return true;
				}
				return false;
			case SquadKind.RopeRun:
				// Clears a channel as it goes, so solid rock no longer stops it — it runs up to the
				// sky or down to the world's edge (handled above), and a downward run stops at lava.
				if (DirSignY > 0 && WorkAt(step).Any(item => IsLava(item.tile)))
				{
					reason = "ReachedLava";
					return true;
				}
				return false;
			default:
				return false;
		}
	}

	// ---------- lifecycle / net ----------

	// A buddy that cannot make progress (an undiggable tile, or out of planks/rope with no
	// way to make more) ends the job for everyone and tells the player why.
	public static void Report(string reason)
	{
		if (Active)
			Finish(reason);
	}

	static void Finish(string reason)
	{
		ModContent.GetInstance<MineBuddies>().Logger.Info($"squad job finished: {reason} at frontier {Frontier}");
		Announce("Finished." + reason);
		Apply(active: false, Kind, Dir, OriginX, OriginY);
		if (Main.netMode == NetmodeID.Server)
			Send(active: false, Kind, Dir, OriginX, OriginY, toClient: -1, query: false);
	}

	// Show the player what the squad is doing: on a server, broadcast to every client; in
	// single-player, print locally. (A dedicated server with no players just logs.)
	static void Announce(string key)
	{
		string text = Language.GetTextValue("Mods.MineBuddies.Squad." + key);
		var color = new Color(140, 200, 255);
		if (Main.netMode == NetmodeID.Server)
			Terraria.Chat.ChatHelper.BroadcastChatMessage(Terraria.Localization.NetworkText.FromLiteral(text), color);
		else if (!Main.dedServ)
			Main.NewText(text, color.R, color.G, color.B);
	}

	// Called by the Commander's Baton UI (and the cancel control). On a client this asks the
	// host; otherwise it applies at once and (on a server) tells every client.
	public static void Request(SquadKind kind, SquadDir dir, int originX, int originY)
	{
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			Send(active: true, kind, dir, originX, originY, toClient: -1, query: false);
			return;
		}
		Apply(active: true, kind, dir, originX, originY);
		if (Main.netMode == NetmodeID.Server)
			Send(active: true, kind, dir, originX, originY, toClient: -1, query: false);
	}

	public static void Cancel()
	{
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			Send(active: false, Kind, Dir, OriginX, OriginY, toClient: -1, query: false);
			return;
		}
		if (Active)
			Finish("Cancelled");
	}

	static void Apply(bool active, SquadKind kind, SquadDir dir, int originX, int originY)
	{
		bool wasActive = Active;
		Active = active;
		Kind = kind;
		Dir = dir;
		OriginX = originX;
		OriginY = originY;
		Frontier = 0;
		enteredSolid = false;
		if (active)
		{
			SquadClaims.Clear();
			if (!wasActive)
			{
				StartedAt = Main.GameUpdateCount;
				Announce("Started." + kind);
			}
		}
	}

	static void Send(bool active, SquadKind kind, SquadDir dir, int originX, int originY, int toClient, bool query)
	{
		var mod = ModContent.GetInstance<MineBuddies>();
		var packet = mod.GetPacket();
		packet.Write((byte)BuddyMessage.Squad);
		packet.Write(query);
		packet.Write(active);
		packet.Write((byte)kind);
		packet.Write((byte)dir);
		packet.Write(originX);
		packet.Write(originY);
		packet.Send(toClient);
	}

	public static void Receive(BinaryReader reader, int whoAmI)
	{
		bool query = reader.ReadBoolean();
		bool active = reader.ReadBoolean();
		var kind = (SquadKind)reader.ReadByte();
		var dir = (SquadDir)reader.ReadByte();
		int originX = reader.ReadInt32();
		int originY = reader.ReadInt32();
		if (query)
		{
			if (Main.netMode == NetmodeID.Server)
				Send(Active, Kind, Dir, OriginX, OriginY, toClient: whoAmI, query: false);
			return;
		}
		if (!active && Main.netMode == NetmodeID.Server)
		{
			if (Active)
				Finish("Cancelled");
			return;
		}
		Apply(active, kind, dir, originX, originY);
		if (Main.netMode == NetmodeID.Server)
			Send(active, kind, dir, originX, originY, toClient: -1, query: false);
	}
}
