using System;
using System.Linq;
using Microsoft.Xna.Framework;
using MineBuddies.Common.Planning;
using MineBuddies.Common.Systems;
using MineBuddies.Common.World;
using Terraria;

namespace MineBuddies.Common.Bots.Tasks;

// Drives this buddy's share of the squad engineering job the player set with the Commander's
// Baton: it heads for the nearest unclaimed, unfinished tile in the window just ahead of the
// shared frontier and digs / lays a plank / strings a rope there. The host advances the
// frontier and decides when the job is over (cavity, edge, blocked, max length); this task
// only reports the stops a buddy is first to discover — an undiggable tile, or being out of
// planks/rope with no way to make more. When no directive is active it scores nothing, so
// buddies simply fall back to their ordinary behaviour.
public sealed class SquadDirectiveTask : BotTask
{
	const float Score = 85f; // below combat/escape (safety still preempts), above ordinary work
	const float ReachRadius = 16f * 2.5f;
	const uint OutOfMaterialTimeout = 45 * 60;
	const float HomeRadius = 16f * 48f;

	bool AtBase() => Planning.Shops.WithinShoppingTrip(Bot, Bot.Faction.BaseCenter);

	public SquadDirectiveTask(Bot bot) : base(bot) { }

	public override string NameKey => "Squad";

	public override float Evaluate()
	{
		if (!SquadDirectives.Active)
			return 0f;
		SquadDebug();
		// Give this buddy a fresh idle window each time a new job is issued, even if it never ran the
		// squad task before (so lastWorkedAt is stale from a past job or zero). Without this a buddy
		// that isn't already at the face evaluates with a huge idle age, yields to IdleScore on the
		// first tick, and never commits to travel in — which left a whole crew doing base chores and
		// NOBODY working a dig started a little way off (the "no bot worked" the player saw).
		if (seenJobStart != SquadDirectives.StartedAt)
		{
			seenJobStart = SquadDirectives.StartedAt;
			lastWorkedAt = Main.GameUpdateCount;
		}
		// A build run needs planks/rope in hand. When out, the buddy heads back to base and
		// restocks there — withdraw stored planks/rope, craft stone planks, or buy rope — then
		// warps back to carry on. Away from base, this task drives the trip home (Tick); at
		// base, it yields so the supply plan (withdraw/craft/buy) can run.
		if (OutOfBuildMaterial())
		{
			// The buddy's current plan is specifically our squad material (not some gear upgrade
			// that happens to be a craft). Once that plan is running — or we've reached base so
			// one can form and the craft/withdraw/buy task can engage — hand off and stop driving
			// home, so the supply task can freely walk to the chest, the work bench (even one in
			// the player's house across the map) or the merchant without being yanked back.
			bool hasPlan = Bot.Brain.RestockingSquadMaterial;
			if (hasPlan && (AtBase() || restocking))
			{
				restocking = true;
				if (SquadDirectives.Frontier == 0 && Main.GameUpdateCount - SquadDirectives.StartedAt > OutOfMaterialTimeout)
				{
					SquadDirectives.Report("OutOfMaterial");
					restocking = false;
				}
				return 0f;
			}
			restocking = false;
			// Away from base with nothing to hand off to yet: head home so a plan forms and the
			// craft/withdraw/buy task will engage (those won't run far out in the field).
			if (!AtBase())
				return Score;
			// At base but no supply plan at all — the material can't be had here; give up clearly.
			if (SquadDirectives.Frontier == 0 && Main.GameUpdateCount - SquadDirectives.StartedAt > OutOfMaterialTimeout)
				SquadDirectives.Report("OutOfMaterial");
			return 0f;
		}
		restocking = false;
		// A single-file dig face only has room for a few buddies to reach-mine it at once (its three
		// stacked tiles); beyond that they just crowd the lane, contend for the same column and slow
		// each other down (worse than one buddy). So only the few nearest the face work the dig; the
		// rest yield to the squad-capped follow and wait clear, ready to rotate in. Platform/rope runs
		// spread along the window, so they aren't capped.
		if ((SquadDirectives.Kind is SquadKind.DigToEdge or SquadKind.DigToCavity) && OverFaceCapacity())
			return IdleScore;
		// Yield the job (drop below the follow cap) when this buddy has made no headway on it for a
		// while — it can't reach the frontier (stranded across open air, or on a rope) or there is
		// nothing left for it to do — so it frees up to follow the player / get back to base upkeep
		// instead of standing glued to a job it can't contribute to. It re-commits the instant the
		// frontier is reachable again.
		if (Main.GameUpdateCount - lastWorkedAt > IdleYieldTicks)
		{
			if (FindTarget(out var t, out var w) && CanReach(t, w))
				lastWorkedAt = Main.GameUpdateCount;
			else
				return IdleScore;
		}
		Detail = Terraria.Localization.Language.GetTextValue("Mods.MineBuddies.Squad.Working");
		return Score;
	}

	const float IdleScore = 20f; // below FollowTask's SquadFollowCap, so a stuck/idle buddy follows
	const uint IdleYieldTicks = 180; // ~3s of no headway before giving the job up
	uint lastWorkedAt;
	uint seenJobStart;
	const int DigFaceCapacity = 3; // the three stacked tiles of a column can be reach-mined at once

	// True when at least DigFaceCapacity other buddies are already working the dig closer to the face
	// than this one, so this buddy would only crowd the lane behind them.
	bool OverFaceCapacity()
	{
		var face = SquadDirectives.WorkCenter(SquadDirectives.WorkAt(SquadDirectives.Frontier).First().tile);
		float myD = Vector2.DistanceSquared(Bot.Center, face);
		int closer = 0;
		foreach (var other in BotWorldSystem.Bots)
		{
			if (!other.IsAlive || other.Id == Bot.Id || other.Brain.Current is not SquadDirectiveTask)
				continue;
			if (Vector2.DistanceSquared(other.Center, face) < myD && ++closer >= DigFaceCapacity)
				return true;
		}
		return false;
	}

	uint lastSquadLog;

	// Periodic per-buddy snapshot (only when DebugLogging is on) of exactly why this buddy works the
	// squad job or stands off it: the frontier, how far it is from the face, whether it is out of
	// material, over the dig-face capacity, has any target and can reach it, how long since it last
	// made headway, and what task it is actually running. Turn on Mine Buddies > DebugLogging and
	// read tModLoader's client.log (single-player) / server.log.
	void SquadDebug()
	{
		if (!BotDiagnostics.Enabled || Main.GameUpdateCount - lastSquadLog < 60)
			return;
		lastSquadLog = Main.GameUpdateCount;
		var faceTile = SquadDirectives.WorkAt(SquadDirectives.Frontier).First().tile;
		float dFace = Vector2.Distance(Bot.Center, SquadDirectives.WorkCenter(faceTile)) / 16f;
		bool found = FindTarget(out var t, out var w);
		bool reach = found && CanReach(t, w);
		BotDiagnostics.Log(Bot, $"SQUAD {SquadDirectives.Kind} {SquadDirectives.Dir} frontier={SquadDirectives.Frontier} face={faceTile} distToFace={dFace:0}t at={Bot.CenterTile} " +
			$"outOfMat={OutOfBuildMaterial()} target={(found ? t.ToString() : "none")} reach={reach} idleAgeTicks={Main.GameUpdateCount - lastWorkedAt} running={Bot.Brain.Current?.NameKey}");
	}


	bool OutOfBuildMaterial() => SquadDirectives.Kind switch
	{
		SquadKind.PlatformRun => !Bot.Hands.HasPlatform,
		SquadKind.RopeRun => !Bot.Hands.HasRope,
		_ => false
	};

	Point claimed;
	bool hasClaim;
	bool restocking; // we've handed off to a supply task — don't drag the buddy back home

	public override void Start()
	{
		base.Start();
		hasClaim = false;
		lastWorkedAt = Main.GameUpdateCount;
	}

	public override void Stop()
	{
		base.Stop();
		DropClaim();
	}

	public override void Tick()
	{
		if (!SquadDirectives.Active)
		{
			IsFinished = true;
			Bot.Motor.Stop();
			DropClaim();
			return;
		}
		if (OutOfBuildMaterial())
		{
			DropClaim();
			if (AtBase())
				Bot.Motor.Stop(); // hold while the supply plan works, or until Evaluate gives up
			else
				Bot.Motor.MoveTo(Bot.Faction.BaseCenter, HomeRadius); // head home to restock
			return;
		}
		if (!Bot.Hands.Ready)
			return;
		if (!FindTarget(out var target, out var work))
		{
			// Nothing to work this moment (others have the face, or we're waiting on the
			// frontier) — hold put so we're ready as it advances.
			Bot.Motor.Stop();
			DropClaim();
			return;
		}
		var center = SquadDirectives.WorkCenter(target);
		if (!CanReach(target, work))
		{
			// Don't reserve a tile we can't work yet: a buddy walking back from a restock run (or
			// one that just died and is trudging in from the base) must not hold the frontier tile
			// the whole way and stall the slice — a closer buddy should take it. We only claim
			// once we're actually in reach, below.
			DropClaim();
			// Stringing a rope downward: ride the rope straight down to the next cell fast (the same
			// direct slide the hellevator uses), rather than inching via the motor's rope handling.
			if (SquadDirectives.Kind == SquadKind.RopeRun && SquadDirectives.Dir == SquadDir.Down && SlideDownRope(center))
			{
				lastWorkedAt = Main.GameUpdateCount;
				return;
			}
			// A long way off — most often just back from a restock run to the base — and nobody is
			// watching: warp onto a hidden spot by the work rather than trudge all the way back,
			// the same courtesy as the follow catch-up warp. Only ever unseen→unseen, so the player
			// never sees a buddy blink out of view or pop in beside them.
			float gapTiles = Vector2.Distance(Bot.Center, center) / 16f;
			if (gapTiles > FarWarpTiles && TryWarpToWork(target))
			{
				lastWorkedAt = Main.GameUpdateCount;
				return;
			}
			// Approach a plank from the walkway above it (so the buddy stands on the growing
			// bridge and reaches down), not from the plank tile itself — which had it dropping
			// below the platform and crawling along underneath.
			var approach = work == SquadWork.Platform ? center - new Vector2(0f, 16f) : center;
			// Walk toward the face normally so buddies spread along the lane and reach-mine their claimed
			// column in parallel (mining reaches through rock). Only when genuinely stuck walking in — the
			// face is walled off with no route (e.g. the player dug a pocket and commanded from it) — does
			// a dig buddy carve its own way in, rather than standing against the rock forever.
			if ((SquadDirectives.Kind is SquadKind.DigToEdge or SquadKind.DigToCavity) && Bot.Motor.IsStuck)
			{
				Bot.Motor.PlacementForbidden = false;
				Bot.Motor.TunnelTo(approach, ReachRadius);
			}
			else
				Bot.Motor.MoveTo(approach, ReachRadius);
			// Count moving toward a reachable face as headway; only being genuinely stuck (no route
			// across the gap) lets the job time out so the buddy frees up.
			if (!Bot.Motor.IsStuck)
				lastWorkedAt = Main.GameUpdateCount;
			return;
		}
		TakeClaim(target);
		lastWorkedAt = Main.GameUpdateCount; // in reach and working the face — real headway
		Bot.Motor.Stop();
		Bot.Motor.Face(center);
		Do(target, work);
	}

	bool CanReach(Point tile, SquadWork work) => work == SquadWork.Platform
		? Bot.Hands.CanReachPlatform(tile)
		: Bot.Hands.CanReach(null, tile);

	void Do(Point tile, SquadWork work)
	{
		switch (work)
		{
			case SquadWork.Dig:
			{
				var result = Bot.Hands.Dig(tile);
				if (result is ToolResult.Unbreakable or ToolResult.NoTool)
				{
					// Headroom for a platform run is only nice-to-have; a dig tunnel that cannot
					// break through a solid wall has genuinely hit its end. An unbreakable bit of
					// clutter (a protected statue) is just skipped, not treated as the end.
					if ((SquadDirectives.Kind is SquadKind.DigToCavity or SquadKind.DigToEdge) && Blocking(tile))
						SquadDirectives.Report("Undiggable");
					DropClaim();
				}
				else if (result == ToolResult.Done)
				{
					DropClaim();
				}
				break;
			}
			case SquadWork.Platform:
			{
				// Clear a solid tile out of the plank's spot first, then lay the plank.
				if (Blocking(tile))
					Bot.Hands.Dig(tile);
				else if (Bot.Hands.PlacePlatform(tile))
					DropClaim();
				break;
			}
			case SquadWork.Rope:
			{
				// Dig a solid tile out of the rope's spot first, then string the rope. If vanilla
				// won't let the rope attach yet (its neighbour above isn't strung), drop the claim
				// so another placeable tile is taken instead of jamming on this one.
				if (Blocking(tile))
				{
					Bot.Hands.Dig(tile);
				}
				else
				{
					Bot.Hands.PlaceRope(tile); // succeeds only where vanilla lets the rope attach
					DropClaim();                // placed or not, release so a placeable tile is taken next
				}
				break;
			}
		}
	}

	static bool Blocking(Point t) =>
		Terraria.WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].HasTile
		&& Main.tileSolid[Main.tile[t.X, t.Y].TileType] && !Main.tileSolidTop[Main.tile[t.X, t.Y].TileType];

	// The nearest unfinished work item in the window just ahead of the frontier. Prefers one
	// no one else has claimed, but if every remaining tile is claimed it still takes the
	// nearest — so a buddy never stands idle on a diggable face, and a slow/stuck claimer never
	// stalls the whole run (another buddy just digs the same tile; whoever breaks it first wins).
	bool FindTarget(out Point tile, out SquadWork work)
	{
		if (FindTarget(respectClaims: true, out tile, out work))
			return true;
		return FindTarget(respectClaims: false, out tile, out work);
	}

	bool FindTarget(bool respectClaims, out Point tile, out SquadWork work)
	{
		tile = default;
		work = default;
		float best = float.MaxValue;
		bool found = false;
		int from = SquadDirectives.Frontier;
		for (int step = from; step <= from + SquadDirectives.Window; step++)
		{
			foreach (var item in SquadDirectives.WorkAt(step))
			{
				if (SquadDirectives.WorkDone(item))
					continue;
				bool mine = hasClaim && item.tile == claimed;
				if (respectClaims && !mine && SquadClaims.TakenByOther(item.tile, Bot.Id))
					continue;
				float d = Vector2.DistanceSquared(Bot.Center, SquadDirectives.WorkCenter(item.tile));
				if (mine)
					d -= 1f; // stick with what we already started, all else equal
				if (d < best)
				{
					best = d;
					tile = item.tile;
					work = item.work;
					found = true;
				}
			}
		}
		return found;
	}

	const float FarWarpTiles = 80f;
	const int WarpCooldownTicks = 60;
	const uint DeathWarpSuppressTicks = 2 * 60 * 60;
	// Far enough to clear any player's view box in every direction (plus a margin), so the search
	// can always reach an off-screen spot; it returns the nearest one, so a buddy lands just past
	// the edge of the screen closest to the work, not miles away.
	const int MaxWarpSearch = 150;

	uint lastWarpAt;

	bool TryWarpToWork(Point work)
	{
		var body = Bot.Npc;
		// A commanded buddy may warp close to the job even when the player is nearby watching — it
		// just must not pop in right at the player's feet (see StandableAt's player-gap check), and
		// a job starting at the player's own spot keeps buddies walking the short way in instead.
		if (body == null || Main.GameUpdateCount - lastWarpAt < WarpCooldownTicks)
			return false;
		if (Bot.Vitals.DeathAt != 0 && Main.GameUpdateCount - Bot.Vitals.DeathAt < DeathWarpSuppressTicks)
			return false;
		int bodyRows = (int)Math.Ceiling(body.height / 16f);
		if (FindHiddenStand(work.X, work.Y, bodyRows, body) is not Vector2 feet)
			return false;
		// Only warp if the hidden landing is meaningfully CLOSER to the work than the buddy already
		// is. When the frontier is near the player (on-screen), the nearest off-screen spot can be a
		// screen away — warping there would fling a buddy that could just walk in far off instead.
		var workCenter = new Vector2((work.X + 0.5f) * 16f, (work.Y + 0.5f) * 16f);
		if (Vector2.Distance(feet, workCenter) >= Vector2.Distance(body.Center, workCenter) - 16f * 8f)
			return false;
		body.position = new Vector2(feet.X - body.width / 2f, feet.Y - body.height);
		body.velocity = Vector2.Zero;
		body.netUpdate = true;
		Bot.Vitals.Teleported(body);
		if (Bot.Grapple.IsAttached)
			Bot.Grapple.Release(body, jump: false); // don't leave a hook stretched to where we were
		lastWarpAt = Main.GameUpdateCount;
		// Silent on purpose: warping in near the work is meant to be imperceptible, so no message.
		BotDiagnostics.Log(Bot, $"warped to {Bot.CenterTile} to rejoin the squad job");
		return true;
	}

	// The off-screen standable spot closest to the work: rings outward from the work by Chebyshev
	// distance and returns the first hidden one with solid footing, so a buddy lands just past the
	// nearest screen edge to the job (not far away) and walks the rest in — never materialising in
	// anyone's view.
	static Vector2? FindHiddenStand(int cx, int cy, int bodyRows, NPC body)
	{
		for (int r = 0; r <= MaxWarpSearch; r++)
			if (RingStand(cx, cy, r, bodyRows) is Vector2 feet)
				return feet;
		return null;
	}

	// The cells exactly r tiles away (Chebyshev) from the work — the perimeter of the r-ring.
	static Vector2? RingStand(int cx, int cy, int r, int bodyRows)
	{
		if (r == 0)
			return StandableAt(cx, cy, bodyRows) ? Feet(cx, cy) : null;
		for (int dx = -r; dx <= r; dx++)
		{
			if (StandableAt(cx + dx, cy - r, bodyRows)) return Feet(cx + dx, cy - r);
			if (StandableAt(cx + dx, cy + r, bodyRows)) return Feet(cx + dx, cy + r);
		}
		for (int dy = -r + 1; dy <= r - 1; dy++)
		{
			if (StandableAt(cx - r, cy + dy, bodyRows)) return Feet(cx - r, cy + dy);
			if (StandableAt(cx + r, cy + dy, bodyRows)) return Feet(cx + r, cy + dy);
		}
		return null;
	}

	static Vector2 Feet(int x, int y) => new((x + 0.5f) * 16f, (y + 1) * 16f);

	static bool StandableAt(int x, int feetY, int bodyRows)
	{
		// Must be off every screen first (cheap reject for the many in-view cells near the work).
		if (PlayerView.AnyoneSees(new Vector2((x + 0.5f) * 16f, (feetY + 1) * 16f - bodyRows * 8f)))
			return false;
		if (!WorldGen.InWorld(x, feetY - bodyRows, 5) || !TileQuery.CanStandOn(x, feetY + 1) || TileQuery.TouchesLava(x, feetY))
			return false;
		for (int row = 0; row < bodyRows; row++)
			if (TileQuery.IsSolid(x, feetY - row))
				return false;
		return true;
	}

	const float RopeSlideSpeed = 6f;

	// Nudge the body straight down the rope toward a cell below it, fast, bypassing the motor's
	// fall-guard (which otherwise pins a buddy to a rope it is trying to descend). Only slides
	// while on a rope, aligned over the column, with clear space just below.
	bool SlideDownRope(Vector2 spot)
	{
		var body = Bot.Npc;
		if (body == null || !Bot.Motor.OnRopeNow)
			return false;
		if (Math.Abs(Bot.Center.X - spot.X) > 16f * 2.5f || Bot.Center.Y >= spot.Y - 8f)
			return false;
		float nudge = Math.Clamp(spot.X - Bot.Center.X, -RopeSlideSpeed, RopeSlideSpeed);
		int row = (int)((body.position.Y + body.height + RopeSlideSpeed) / 16f);
		for (int x = (int)((body.position.X + nudge) / 16f); x <= (int)((body.position.X + nudge + body.width - 1) / 16f); x++)
			if (TileQuery.IsSolid(x, row) && !TileQuery.IsPlatform(x, row))
				return false; // something solid below — let the normal path handle it
		Bot.Motor.Stop();
		if (Bot.Grapple.IsAttached)
			Bot.Grapple.Release(body, jump: false);
		body.position.X += nudge;
		body.position.Y += RopeSlideSpeed;
		body.velocity = Vector2.Zero;
		Bot.Vitals.Teleported(body);
		Bot.Watchdog.RecordProgress();
		return true;
	}

	void TakeClaim(Point tile)
	{
		if (hasClaim && claimed != tile)
			SquadClaims.Release(claimed);
		claimed = tile;
		hasClaim = true;
		SquadClaims.Claim(tile, Bot.Id);
	}

	void DropClaim()
	{
		if (!hasClaim)
			return;
		SquadClaims.Release(claimed);
		hasClaim = false;
	}
}
