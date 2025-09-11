using System;
using System.Linq;
using MineBuddies.Common.Building;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Bots.Tasks;

// The baseline behaviour: loosely trail the player this buddy follows. There is a
// slack band so buddies do not mirror every step — a buddy only sets off once it
// has drifted well past its (randomly assigned) follow distance, then closes back
// in and holds, ignoring small moves until it drifts out again. Combat, pickups
// and mining still outscore this.
public sealed class FollowTask : BotTask
{
	public FollowTask(Bot bot) : base(bot)
	{
	}

	public override void Start()
	{
		base.Start();
		noRouteSince = 0;
	}

	public override string NameKey => "Follow";

	const float CatchUpScore = 30f;
	// Beyond this from a player who is home, a stranded buddy still regroups instead of being
	// left scattered across the map.
	const float RegroupRange = 110f;
	// Follow is held under the squad task's priority (85) during a job, so working buddies stay
	// put while idle ones can still regroup.
	const float SquadFollowCap = 55f;
	// Once a buddy has drifted well past its follow distance, catching up outranks
	// mining and critter-catching, so nobody gets left behind underground.
	const float MaxFollowScore = 100f;
	const float EscalateTiles = 25f;
	const float SlackTiles = 8f;
	// After a spacing change, re-settle to the new distance within this window using only a tiny
	// margin (so buddies already inside the old slack band still close to the new, tighter distance).
	const uint SpacingResettleTicks = 300;
	const float ResettleMargin = 1.5f;
	// Once a buddy is behind by its follow distance plus this, catching up is treated as
	// urgent: it interrupts the task-commitment window (MinimumCommitmentTicks) so a busy
	// buddy drops mining/looting to follow at once, instead of finishing its current job
	// and only then setting off — which left it far behind when the player dove down.
	const float UrgentTiles = 30f;
	// Any active boss within this of the player means a fight is on, and following stands
	// down so buddies engage instead of trailing at distance.
	const float BossDefendRadius = 16f * 200f;
	// When the player is holding something placeable they are probably building;
	// buddies give the site a wide berth so they do not stand in the way.
	const float BuildBackoffTiles = 20f;
	// On a rope with the player above/below, close to within this of their level rather
	// than holding the horizontal standoff (which otherwise strands the buddy on the rope).
	const float RopeArriveTiles = 2.5f;

	// When a buddy has fallen this far behind and nobody can see it, it is quietly
	// warped onto an also-unseen spot near the player instead of trudging back.
	const float FarWarpTiles = 160f;
	const float WarpMarginPx = 32f;
	const int WarpStepTiles = 8;
	const int WarpVerticalSearchTiles = 40;
	// Short so a far-behind buddy catches up quickly; the warp still only fires when the
	// buddy and its landing spot are both off every screen, so it stays unobserved.
	const int WarpCooldownTicks = 60;
	const int WarpCandidates = 4;
	// Keep looking for a walk/drop route this long before resorting to the tunnel, so a
	// buddy takes a longer cave route rather than carving a vertical shaft the moment the
	// first (small) search fails to reach the player.
	const int TunnelPatienceTicks = 90;

	bool catchingUp;
	bool urgent;
	uint lastWarpAt;
	uint noRouteSince;

	// True only while badly behind (see UrgentTiles), so Reconsider lets it break into a
	// committed task; set each Evaluate.
	public override bool IsUrgent => urgent;

	Player Owner => Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers && Main.player[Bot.FollowPlayer] is { active: true, dead: false } player ? player : null;

	static bool IsBuildingItem(Item item) => item is { IsAir: false } && (item.createTile >= 0 || item.createWall > 0) && item.pick <= 0 && item.axe <= 0 && item.hammer <= 0;

	float KeepDistance(Player owner) => EffectiveFollowDistance() + (IsBuildingItem(owner.HeldItem) ? BuildBackoffTiles : 0f);

	static bool Participating(Bot b) => b.Npc is { active: true } && b.Avatar is { statLife: > 0 };

	// A buddy trails at the slot matching its rank among the LIVING buddies that follow this player,
	// not its own fixed distance — so when a nearer buddy dies, the ones behind each move up one
	// slot and the player always has a buddy close by (the emptied slots are the farthest ones).
	float EffectiveFollowDistance() => RankedFollowDistance() * Systems.BuddyOrders.SpacingScale;

	float RankedFollowDistance()
	{
		var peers = Systems.BotWorldSystem.Bots
			.Where(b => b.FactionId == Bot.FactionId && b.FollowPlayer == Bot.FollowPlayer)
			.OrderBy(b => b.FollowDistanceTiles).ThenBy(b => b.Id)
			.ToList();
		if (peers.Count <= 1)
			return Bot.FollowDistanceTiles;
		int rank = peers.Where(Participating).ToList().IndexOf(Bot);
		return rank >= 0 && rank < peers.Count ? peers[rank].FollowDistanceTiles : Bot.FollowDistanceTiles;
	}

	public override float Evaluate()
	{
		urgent = false;
		var owner = Owner;
		if (owner == null || Bot.Npc == null || StorageBase.IsBuilder(Bot.Id))
		{
			// The storage-base builder stays at the site; it must not be yanked back
			// to the player mid-build (which stalled clearing to a tile at a time).
			catchingUp = false;
			return 0f;
		}
		MatchTeam(owner);
		// During a boss fight near the player, following is off entirely: buddies fight
		// the boss and defend the player instead of holding at follow distance — holding
		// distance led the boss further away and left buddies standing off while the
		// player was being attacked. FightTask (and its boss priority) takes over.
		if (Bosses.BossCatalog.NearestActiveBoss(owner.Center, BossDefendRadius) != null)
		{
			catchingUp = false;
			return 0f;
		}
		float gap = Vector2.Distance(Bot.Center, owner.Center) / 16f;
		// Near home (the world spawn or the storage base), buddies do their own thing — build,
		// idle, potter about — rather than huddling around the player. But a buddy stranded far
		// off (scattered by a squad job, a flee, or a long trek) still regroups to the player
		// when they are home, so a dead-and-respawned player isn't left with buddies all over
		// the map that never come back.
		if (StorageBase.WithinHomeZone(owner.Center) && gap < RegroupRange)
		{
			catchingUp = false;
			return 0f;
		}
		float keep = KeepDistance(owner);
		// Normally a buddy only sets off to close the gap once it has drifted a slack band past its
		// follow distance (hysteresis, so it doesn't mirror every step). But right after the player
		// changes the spacing (e.g. picks Near out in the field), re-settle at once: a buddy sitting
		// inside the old band is now past the tighter distance, so pull it in immediately instead of
		// waiting for it to drift — otherwise picking Near looked like nothing happened.
		bool resettling = Main.GameUpdateCount - Systems.BuddyOrders.SpacingChangedAt < SpacingResettleTicks;
		float band = resettling ? ResettleMargin : SlackTiles;
		if (!catchingUp && gap > keep + band)
			catchingUp = true;
		if (!catchingUp)
			return 0f;
		urgent = gap > keep + UrgentTiles;
		float reach = MathHelper.Clamp((gap - keep) / EscalateTiles, 0f, 1f);
		float score = MathHelper.Lerp(CatchUpScore, MaxFollowScore, reach);
		// On a squad job the buddy is committed to the work, so follow is held well below the
		// squad task's own priority — a working buddy stays on the job, but an idle one (or one
		// that can't engage) is still free to regroup rather than scatter.
		return Systems.SquadDirectives.Active ? Math.Min(score, SquadFollowCap) : score;
	}

	void MatchTeam(Player owner)
	{
		Bot.Avatar.team = owner.team;
	}

	public override void Tick()
	{
		var owner = Owner;
		if (owner == null)
		{
			Bot.Motor.Stop();
			IsFinished = true;
			return;
		}
		float keep = KeepDistance(owner);
		float gap = Vector2.Distance(Bot.Center, owner.Center) / 16f;
		Detail = $"following {owner.name} at {gap:0}t";
		// Standing on a rope with the player roughly below/above us: the straight-line
		// standoff would stop us a few tiles short on the rope, where we then slide up and
		// down it without ever coming down. Chase to the player's level instead, pathing
		// the whole way down the rope; the horizontal standoff resumes once we are off it.
		float dx = Math.Abs(Bot.Center.X - owner.Center.X) / 16f;
		float dy = Math.Abs(Bot.Center.Y - owner.Center.Y) / 16f;
		bool ropeChase = Bot.Motor.OnRopeNow && dx <= keep && dy > RopeArriveTiles;
		float arrive = ropeChase ? RopeArriveTiles : keep;
		if ((ropeChase ? dy : gap) <= arrive)
		{
			catchingUp = false;
			Bot.Motor.Stop();
			IsFinished = true;
			return;
		}
		// Very far behind and out of sight of everyone: skip the long trek and warp
		// onto a reachable, also-unseen spot beside the player.
		if (gap > FarWarpTiles && TryHiddenWarp(owner))
			return;
		// Path to the player themselves (always reachable — they walked there),
		// stopping at the follow distance. Targeting a fixed offset point instead
		// often lands inside a wall underground, which made buddies dig needlessly.
		Bot.Motor.MoveTo(owner.Center, arrive * 16f);
		// Only tunnel as a genuine last resort: while the walk search keeps failing, let it
		// keep trying (it escalates to a whole-route search and greedily walks toward the
		// player meanwhile) for TunnelPatienceTicks before carving a shaft — otherwise a
		// buddy digs straight down even when a longer cave route would reach the player.
		if (Bot.Motor.HasNoRoute || Bot.Motor.IsStuck)
		{
			if (noRouteSince == 0)
				noRouteSince = Main.GameUpdateCount;
			if (Main.GameUpdateCount - noRouteSince > TunnelPatienceTicks)
				Bot.Motor.TunnelTo(owner.Center, keep * 16f);
		}
		else
			noRouteSince = 0;
		// Don't build just to keep up: while walking a normal route, lay no bridges/
		// platforms/pillars/ropes to close the gap. But a tunnelling catch-up must still
		// bridge a gap it is digging across, or the buddy freezes at the edge of a drop
		// (the motor resets this each tick, so set it after deciding to tunnel).
		Bot.Motor.PlacementForbidden = !Bot.Motor.Tunneling;
	}

	// Silent catch-up: no sound, no message. Only fires while the buddy is off every
	// screen, and only onto a spot that is also off every screen, so nobody sees it
	// appear or disappear.
	// For a couple of minutes after a buddy dies it should walk back rather than blink to
	// the player, so the warp is held off for this long after the death tick.
	const uint WarpSuppressAfterDeathTicks = 2 * 60 * 60;

	bool TryHiddenWarp(Player owner)
	{
		var body = Bot.Npc;
		if (body == null || Main.GameUpdateCount - lastWarpAt < WarpCooldownTicks || PlayerView.AnyoneSees(body.Center))
			return false;
		if (Bot.Vitals.DeathAt != 0 && Main.GameUpdateCount - Bot.Vitals.DeathAt < WarpSuppressAfterDeathTicks)
			return false;
		if (FindHiddenSpotBeside(owner, body) is not Vector2 feet)
			return false;
		body.position = new Vector2(feet.X - body.width / 2f, feet.Y - body.height);
		body.velocity = Vector2.Zero;
		body.netUpdate = true;
		Bot.Vitals.Teleported(body);
		if (Bot.Grapple.IsAttached)
			Bot.Grapple.Release(body, jump: false); // don't leave a hook stretched to where we were
		lastWarpAt = Main.GameUpdateCount;
		BotDiagnostics.Log(Bot, $"warped unseen to {Bot.CenterTile} to catch up to {owner.name}");
		return true;
	}

	// A standing spot just past the player's view box, along the direction the buddy is
	// already trailing from — taken from the buddy→player vector, so a buddy left above
	// warps in above, one to the side stays to that side. This only closes the gap along
	// the approach; it never drops the buddy out in front. Returns the feet (bottom-centre)
	// in world coordinates, or null if nothing clear and hidden was found.
	static Vector2? FindHiddenSpotBeside(Player owner, NPC body)
	{
		var toward = body.Center - owner.Center;
		if (toward.LengthSquared() < 1f)
			toward = new Vector2(body.direction, 0f);
		float currentGap = (body.Center - owner.Center).Length();
		toward.Normalize();
		float edge = ViewEdgeDistance(toward);
		int bodyRows = (int)Math.Ceiling(body.height / 16f);
		for (int candidate = 0; candidate < WarpCandidates; candidate++)
		{
			float dist = edge + WarpMarginPx + candidate * WarpStepTiles * 16f;
			// Never land the buddy farther from the player than it already is — the warp only ever
			// closes the gap. If even the nearest hidden spot is past where the buddy stands, don't
			// warp; let it walk in instead of blinking backwards.
			if (dist >= currentGap)
				break;
			var target = owner.Center + toward * dist;
			int x = (int)(target.X / 16f);
			int aroundY = (int)(target.Y / 16f);
			if (FindGroundColumn(x, aroundY, bodyRows) is not int feetY)
				continue;
			var feet = new Vector2((x + 0.5f) * 16f, (feetY + 1) * 16f);
			if (!PlayerView.AnyoneSees(feet - new Vector2(0f, body.height / 2f)))
				return feet;
		}
		return null;
	}

	// Distance from the player's centre out to the edge of their view box along a unit
	// direction, so a candidate placed just beyond it is hidden whichever way it lies.
	static float ViewEdgeDistance(Vector2 unit)
	{
		float byWidth = Math.Abs(unit.X) > 0.0001f ? PlayerView.HalfWidthPx / Math.Abs(unit.X) : float.MaxValue;
		float byHeight = Math.Abs(unit.Y) > 0.0001f ? PlayerView.HalfHeightPx / Math.Abs(unit.Y) : float.MaxValue;
		return Math.Min(byWidth, byHeight);
	}

	static int? FindGroundColumn(int x, int aroundY, int bodyRows)
	{
		for (int dy = 0; dy <= WarpVerticalSearchTiles; dy++)
		{
			foreach (int y in dy == 0 ? new[] { aroundY } : new[] { aroundY + dy, aroundY - dy })
			{
				if (StandingSpot(x, y, bodyRows))
					return y;
			}
		}
		return null;
	}

	static bool StandingSpot(int x, int feetY, int bodyRows)
	{
		if (!WorldGen.InWorld(x, feetY - bodyRows, 5) || !TileQuery.CanStandOn(x, feetY + 1) || TileQuery.TouchesLava(x, feetY))
			return false;
		for (int row = 0; row < bodyRows; row++)
		{
			if (TileQuery.IsSolid(x, feetY - row))
				return false;
		}
		return true;
	}
}
