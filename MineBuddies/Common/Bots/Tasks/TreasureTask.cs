using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Systems;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

public sealed class TreasureTask : BotTask
{
	const int SearchRadius = 250;

	readonly HashSet<Point> unreachable = new();
	Point? target;

	public TreasureTask(Bot bot) : base(bot) { }

	public override string NameKey => "Treasure";

	public override float Evaluate()
	{
		var wanted = WantedTreasure();
		if (wanted.Count == 0)
			return 0f;
		// Prefer a known one across the map; but also scan the buddy's immediate surroundings so a
		// buddy standing right next to a crystal breaks it even before the periodic world-scan has
		// catalogued it (which was why one next to a crystal would just ignore it).
		target = BotWorldSystem.KnowledgeOf(Bot.Faction).NearestKnown(Bot.CenterTile, wanted, unreachable, SearchRadius)
			?? DirectNearby(wanted);
		if (target is not Point tile)
			return 0f;
		Detail = Lang.GetMapObjectName(Main.tile[tile.X, tile.Y].TileType) ?? "";
		// A permanent max-life/mana boost is worth stopping for — above routine mining/storing and a
		// casual follow, so a buddy that wants it doesn't just walk past one it's right next to.
		return 80f;
	}

	const int DirectScanRadius = 24;
	uint lastDirectScan;
	Point? directCache;

	Point? DirectNearby(HashSet<int> wanted)
	{
		// Throttled: the sweep is only worth running every so often (crystals are rare and the buddy
		// hasn't moved far between reconsiders).
		if (Main.GameUpdateCount - lastDirectScan < 45)
			return directCache;
		lastDirectScan = Main.GameUpdateCount;
		directCache = Scan(wanted);
		return directCache;
	}

	Point? Scan(HashSet<int> wanted)
	{
		var c = Bot.CenterTile;
		Point? best = null;
		int bestDist = int.MaxValue;
		for (int dy = -DirectScanRadius; dy <= DirectScanRadius; dy++)
			for (int dx = -DirectScanRadius; dx <= DirectScanRadius; dx++)
			{
				int x = c.X + dx, y = c.Y + dy;
				if (!WorldGen.InWorld(x, y, 2) || unreachable.Contains(new Point(x, y)))
					continue;
				var t = Main.tile[x, y];
				int d = dx * dx + dy * dy;
				if (t.HasTile && wanted.Contains(t.TileType) && d < bestDist)
				{
					bestDist = d;
					best = new Point(x, y);
				}
			}
		return best;
	}

	HashSet<int> WantedTreasure()
	{
		var wanted = new HashSet<int>();
		// Collect a Life Crystal / Life Fruit whenever any buddy in the faction still wants the
		// boost, not just this one: a buddy already at max life still breaks it and carries it home,
		// where a mate that is not maxed withdraws and uses it. An unmaxed carrier uses it on the
		// spot (ConsumeUsable runs every upkeep).
		if (FactionWants(StatBoosters.WantsLifeCrystals))
			wanted.Add(TileID.Heart);
		if (FactionWants(StatBoosters.WantsLifeFruit))
			wanted.Add(TileID.LifeFruit);
		return wanted;
	}

	bool FactionWants(System.Func<Player, bool> wants) =>
		BotWorldSystem.Bots.Any(mate => mate.FactionId == Bot.FactionId && wants(mate.Avatar));

	public override void Tick()
	{
		if (target is not Point tile || !WorldScan.IsTreasure(TileQuery.TypeAt(tile)))
		{
			IsFinished = true;
			return;
		}
		var pickaxe = Bot.Hands.BestPickaxe;
		if (pickaxe != null && Bot.Hands.CanReach(pickaxe, tile))
		{
			Bot.Motor.Stop();
			if (Bot.Hands.Dig(tile) is ToolResult.Unbreakable or ToolResult.NoTool)
				GiveUp(tile);
			return;
		}
		Bot.Motor.MoveTo(tile.ToWorldCoordinates(), 24f);
		if (Bot.Motor.IsStuck)
			GiveUp(tile);
	}

	void GiveUp(Point tile)
	{
		unreachable.Add(tile);
		IsFinished = true;
	}
}
