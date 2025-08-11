using System.Linq;
using Microsoft.Xna.Framework;
using MineBuddies.Common.Planning;
using MineBuddies.Common.Systems;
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

	public SquadDirectiveTask(Bot bot) : base(bot) { }

	public override string NameKey => "Squad";

	public override float Evaluate()
	{
		if (!SquadDirectives.Active)
			return 0f;
		// A build run needs planks/rope in hand. If out, step aside so the squad supply plan
		// (withdraw from the base, or craft) can run; if it cannot be obtained at all, end the
		// job for everyone rather than spin.
		if (OutOfBuildMaterial())
		{
			if (Bot.Brain.Plan is WithdrawStep or CraftStep or GatherStep)
				return 0f;
			SquadDirectives.Report("OutOfMaterial");
			return 0f;
		}
		Detail = Terraria.Localization.Language.GetTextValue("Mods.MineBuddies.Squad.Working");
		return Score;
	}

	bool OutOfBuildMaterial() => SquadDirectives.Kind switch
	{
		SquadKind.PlatformRun => !Bot.Hands.HasPlatform,
		SquadKind.RopeRun => !Bot.Hands.HasRope,
		_ => false
	};

	Point claimed;
	bool hasClaim;

	public override void Start()
	{
		base.Start();
		hasClaim = false;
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
		TakeClaim(target);
		var center = SquadDirectives.WorkCenter(target);
		if (!CanReach(target, work))
		{
			Bot.Motor.MoveTo(center, ReachRadius);
			if (Bot.Motor.IsStuck)
				DropClaim(); // let someone better placed take it
			return;
		}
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
					// Headroom for a platform run is only nice-to-have; a dig tunnel that
					// cannot break through has genuinely hit its end.
					if (SquadDirectives.Kind is SquadKind.DigToCavity or SquadKind.DigToEdge)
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
				if (Bot.Hands.PlaceRope(tile))
					DropClaim();
				break;
			}
		}
	}

	static bool Blocking(Point t) =>
		Terraria.WorldGen.InWorld(t.X, t.Y, 1) && Main.tile[t.X, t.Y].HasTile
		&& Main.tileSolid[Main.tile[t.X, t.Y].TileType] && !Main.tileSolidTop[Main.tile[t.X, t.Y].TileType];

	// The nearest unfinished, unclaimed work item in the window just ahead of the frontier.
	bool FindTarget(out Point tile, out SquadWork work)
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
				if (!mine && SquadClaims.TakenByOther(item.tile, Bot.Id))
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
