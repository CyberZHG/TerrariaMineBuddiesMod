using System;
using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using MineBuddies.Common.Building;
using MineBuddies.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Planning;

public static class ProgressionPlanner
{
	const int MaxDepth = 10;

	static ProgressionGoal[] ladder;

	public static void Warm() => ladder ??= ProgressionGoals.Build();

	public static void Reset()
	{
		ladder = null;
		upgradeGoals = null;
		expeditions.Clear();
		stuckPlans.Clear();
	}

	const int ExpeditionCommitmentTicks = 3 * 3600;

	static readonly Dictionary<int, (ProgressionGoal goal, uint until)> expeditions = new();

	const double SlowPlanMilliseconds = 10.0;

	static readonly HashSet<int> chainItems = new();

	public static IReadOnlyCollection<int> ChainItems => chainItems;

	public static PlanStep NextStep(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed, out ProgressionGoal source)
	{
		long began = System.Diagnostics.Stopwatch.GetTimestamp();
		resolveCalls = 0;
		chainItems.Clear();
		var result = NextStepInner(bot, isSuppressed, out source);
		double total = (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
		if (total > SlowPlanMilliseconds)
			BotDiagnostics.Log(bot, $"slow plan {total:0.0}ms toward {source?.Describe() ?? "nothing"} ({resolveCalls} resolves, step {result})");
		return result;
	}

	static PlanStep NextStepInner(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed, out ProgressionGoal source)
	{
		ladder ??= ProgressionGoals.Build();
		foreach (var goal in ladder)
		{
			using var probe = Probes.Measure(goal.ProbeLabel);
			if (!goal.IsUrgent(bot) || isSuppressed(goal))
				continue;
			var step = PlanUnlessStuck(bot, goal);
			if (step is not BlockedStep and not IdleStep)
			{
				source = goal;
				return step;
			}
		}
		if (bot.UpgradeAfterDeath)
		{
			expeditions.Remove(bot.Id);
			if (UpgradeAfterDeath(bot, isSuppressed, out source) is PlanStep chore)
				return chore;
			bot.UpgradeAfterDeath = false;
		}
		if (ContinueExpedition(bot, isSuppressed) is PlanStep ongoing)
		{
			source = expeditions[bot.Id].goal;
			return ongoing;
		}
		if (ReadyUpgrade(bot, isSuppressed) is (ProgressionGoal upgrade, PlanStep ready))
		{
			source = upgrade;
			return ready;
		}
		if (ContinueCommitment(bot, isSuppressed, out source) is PlanStep committed)
			return committed;
		var focus = FocusTrack(bot);
		if (WalkLadder(bot, isSuppressed, focus, out source) is PlanStep focused)
			return focused;
		if (WalkLadder(bot, isSuppressed, null, out source) is PlanStep any)
			return any;
		source = null;
		return PlanStep.Idle;
	}

	const uint TrackTurnTicks = 7200;
	static readonly GearTrack[] Tracks = { GearTrack.Tools, GearTrack.Armor, GearTrack.Weapons, GearTrack.Accessories };

	static GearTrack FocusTrack(Bot bot) => BossPrep.Focus(bot) ?? Tracks[(int)((Main.GameUpdateCount / TrackTurnTicks + (uint)bot.Id) % (uint)Tracks.Length)];

	static PlanStep WalkLadder(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed, GearTrack? focus, out ProgressionGoal source)
	{
		foreach (var goal in ladder)
		{
			if (focus is GearTrack track && goal.Track != GearTrack.None && goal.Track != track)
				continue;
			using var probe = Probes.Measure(goal.ProbeLabel);
			if (isSuppressed(goal) || goal.NeedsSurface && bot.CommittedToMining || !goal.AppliesTo(bot) || goal.IsMet(bot))
				continue;
			var step = PlanUnlessStuck(bot, goal);
			if (step is not BlockedStep and not IdleStep)
			{
				if (goal.IsExpedition)
					expeditions[bot.Id] = (goal, Main.GameUpdateCount + ExpeditionCommitmentTicks);
				else if (!commitments.TryGetValue(bot.Id, out var held) || held.goal != goal)
					commitments[bot.Id] = (goal, Main.GameUpdateCount + CommitmentTicks);
				source = goal;
				return step;
			}
		}
		source = null;
		return null;
	}

	const uint CommitmentTicks = 900;

	static readonly Dictionary<int, (ProgressionGoal goal, uint until)> commitments = new();

	static PlanStep ContinueCommitment(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed, out ProgressionGoal source)
	{
		source = null;
		if (!commitments.TryGetValue(bot.Id, out var held) || Main.GameUpdateCount >= held.until)
			return null;
		var goal = held.goal;
		var step = isSuppressed(goal) || goal.NeedsSurface && bot.CommittedToMining || !goal.AppliesTo(bot) || goal.IsMet(bot) ? null : PlanUnlessStuck(bot, goal);
		if (step is null or BlockedStep or IdleStep)
		{
			commitments.Remove(bot.Id);
			return null;
		}
		source = goal;
		return step;
	}

	const int StuckRetryTicks = 240;

	static readonly Dictionary<(int bot, ProgressionGoal goal), (uint until, PlanStep step)> stuckPlans = new();

	static PlanStep PlanUnlessStuck(Bot bot, ProgressionGoal goal)
	{
		if (stuckPlans.TryGetValue((bot.Id, goal), out var stuck) && Main.GameUpdateCount < stuck.until)
			return stuck.step;
		var step = PlanGoal(bot, goal);
		if (step is BlockedStep or IdleStep)
			stuckPlans[(bot.Id, goal)] = (Main.GameUpdateCount + StuckRetryTicks + (uint)(bot.Id * 37 % 120), step);
		else
			stuckPlans.Remove((bot.Id, goal));
		return step;
	}

	public static void Unstick(Bot bot)
	{
		foreach (var key in stuckPlans.Keys)
		{
			if (key.bot == bot.Id)
				stuckPlans.Remove(key);
		}
	}

	const int UpgradeScanTicks = 600;

	static readonly Dictionary<int, (uint at, ProgressionGoal goal)> readyUpgrades = new();

	const int UpgradeChecksPerStep = 3;

	static readonly Dictionary<int, int> upgradeCursor = new();
	static List<ProgressionGoal> upgradeGoals;

	static (ProgressionGoal, PlanStep)? ReadyUpgrade(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed)
	{
		if (readyUpgrades.TryGetValue(bot.Id, out var cached) && cached.goal != null && Main.GameUpdateCount - cached.at < UpgradeScanTicks)
		{
			if (!isSuppressed(cached.goal) && !cached.goal.IsMet(bot) && IsHandsOn(bot, PlanGoal(bot, cached.goal)) is PlanStep again)
			{
				readyUpgrades[bot.Id] = (Main.GameUpdateCount, cached.goal);
				return (cached.goal, again);
			}
			readyUpgrades.Remove(bot.Id);
		}
		upgradeGoals ??= ladder.Where(goal => ProgressionGoals.Unwrap(goal) is GearGoal or OwnGoal or CageGoal).ToList();
		if (upgradeGoals.Count == 0)
			return null;
		int cursor = upgradeCursor.GetValueOrDefault(bot.Id);
		for (int checkedGoals = 0; checkedGoals < UpgradeChecksPerStep; checkedGoals++)
		{
			var goal = upgradeGoals[(cursor + checkedGoals) % upgradeGoals.Count];
			using var probe = Probes.Measure(goal.ProbeLabel);
			if (isSuppressed(goal) || !goal.AppliesTo(bot) || goal.IsMet(bot))
				continue;
			if (IsHandsOn(bot, PlanGoal(bot, goal)) is PlanStep step)
			{
				upgradeCursor[bot.Id] = (cursor + checkedGoals + 1) % upgradeGoals.Count;
				readyUpgrades[bot.Id] = (Main.GameUpdateCount, goal);
				return (goal, step);
			}
		}
		upgradeCursor[bot.Id] = (cursor + UpgradeChecksPerStep) % upgradeGoals.Count;
		return null;
	}

	static ProgressionGoal craftableUpgrade;

	static PlanStep UpgradeAfterDeath(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed, out ProgressionGoal source)
	{
		if (!bot.StoreAfterDeath)
		{
			source = null;
			return null;
		}
		craftableUpgrade ??= ladder.First(goal => ProgressionGoals.Unwrap(goal) is CraftableUpgradeGoal);
		source = craftableUpgrade;
		if (!isSuppressed(craftableUpgrade) && !craftableUpgrade.IsMet(bot))
			return craftableUpgrade.Plan(bot);
		upgradeGoals ??= ladder.Where(goal => ProgressionGoals.Unwrap(goal) is GearGoal or OwnGoal or CageGoal).ToList();
		for (int pass = 0; pass * UpgradeChecksPerStep < upgradeGoals.Count; pass++)
		{
			if (ReadyUpgrade(bot, isSuppressed) is (ProgressionGoal goal, PlanStep step))
			{
				source = goal;
				return step;
			}
		}
		source = null;
		return null;
	}

	const float HandsOnReach = 16f * 25f;

	static PlanStep IsHandsOn(Bot bot, PlanStep step) => step switch
	{
		PlaceStationStep => step,
		WithdrawStep => Microsoft.Xna.Framework.Vector2.Distance(bot.Center, bot.Faction.BaseCenter) < HandsOnReach ? step : null,
		CraftStep craft => craft.Recipe.requiredTile.All(tile => tile < 0 || StationWithin(bot, tile, HandsOnReach)) ? step : null,
		_ => null
	};

	static bool StationWithin(Bot bot, int tile, float reach) =>
		Bots.Tasks.CraftTask.IsPortableStationTile(tile) && Stations.ItemsPlacing(tile).Any(item => Inventory.Count(bot.Avatar, item) > 0)
		|| Stations.LocateAnywhere(bot.Faction, tile, bot.CenterTile) is Microsoft.Xna.Framework.Point station
		&& Microsoft.Xna.Framework.Vector2.Distance(bot.Center, station.ToWorldCoordinates()) <= reach;

	static PlanStep ContinueExpedition(Bot bot, System.Func<ProgressionGoal, bool> isSuppressed)
	{
		if (!expeditions.TryGetValue(bot.Id, out var expedition))
			return null;
		var goal = expedition.goal;
		if (Main.GameUpdateCount > expedition.until || isSuppressed(goal) || !goal.AppliesTo(bot) || goal.IsMet(bot))
		{
			expeditions.Remove(bot.Id);
			return null;
		}
		var step = PlanGoal(bot, goal);
		if (step is BlockedStep or IdleStep)
		{
			expeditions.Remove(bot.Id);
			return null;
		}
		return step;
	}

	public static PlanStep Obtain(Bot bot, int itemType, int amount)
	{
		var context = Context.Rent(bot);
		return context.Release(Resolve(context, itemType, amount, 0) ?? PlanStep.Idle);
	}

	public static PlanStep ObtainAny(Bot bot, IEnumerable<int> options)
	{
		var context = Context.Rent(bot);
		var step = ObtainAny(context, options, 0);
		if (step is BlockedStep && gearPlanning > 0)
			NoteBlockedGear(bot, options, context.Blocked);
		return context.Release(step);
	}

	const uint BlockedGearLogTicks = 10 * 3600;
	static readonly Dictionary<(int bot, int item), uint> blockedGearLogged = new();

	static string DescribeBlocked(Bot bot, int itemType)
	{
		string source = ResourceSources.For(itemType)?.GetType().Name ?? (RecipeIndex.For(itemType).Any() ? "recipe" : "none");
		string boss = Bosses.BossDrops.SourceOf(itemType) is { } challenge ? $" boss={challenge.Name}{(Bosses.BossCredit.HasDefeated(bot.Faction, challenge) ? "" : "(unbeaten)")}" : "";
		return $"{Lang.GetItemNameValue(itemType)}[{source}{boss} stored={BaseStorage.Count(bot.Faction, itemType)}]";
	}

	static void NoteBlockedGear(Bot bot, IEnumerable<int> options, IEnumerable<int> blocked)
	{
		int first = options.FirstOrDefault();
		var key = (bot.Id, first);
		if (blockedGearLogged.TryGetValue(key, out uint at) && Main.GameUpdateCount - at < BlockedGearLogTicks)
			return;
		blockedGearLogged[key] = Main.GameUpdateCount;
		BotDiagnostics.Log(bot, $"cannot work toward {string.Join("/", options.Select(Lang.GetItemNameValue))}: blocked on {string.Join(", ", blocked.Take(12).Select(item => DescribeBlocked(bot, item)))}");
	}

	public static PlanStep ObtainAnyAmount(Bot bot, IReadOnlyList<int> strongestFirst, int amount, bool fresh = false)
	{
		PlanStep cheapest = null;
		var context = Context.Rent(bot);
		context.Fresh = fresh;
		foreach (int option in strongestFirst)
		{
			var step = Resolve(context, option, amount, 0);
			if (step == null)
				return context.Release(PlanStep.Idle);
			if (step is CraftStep or WithdrawStep or BuyStep)
				return context.Release(step);
			if (step is not BlockedStep && step is not GatherStep { Source: NpcSource { IsRare: true } })
				cheapest = step;
		}
		return context.Release(cheapest ?? PlanStep.Blocked);
	}

	public static PlanStep PlanStation(Bot bot, IEnumerable<int> stationItems)
	{
		var context = Context.Rent(bot);
		return context.Release(PlanStation(context, stationItems, 0));
	}

	static PlanStep ObtainAny(Context context, IEnumerable<int> options, int depth, bool allowGrind = true)
	{
		PlanStep grind = null;
		var ranked = RankByReadiness(context, options);
		try
		{
			foreach (var (option, _) in ranked)
			{
				var step = Resolve(context, option, 1, depth);
				if (step == null)
					return PlanStep.Idle;
				if (step is GatherStep { Source: NpcSource { IsRare: true } })
					grind ??= step;
				else if (step is not BlockedStep)
					return step;
			}
		}
		finally
		{
			ranked.Clear();
			rankPool.Push(ranked);
		}
		return allowGrind && grind != null ? grind : PlanStep.Blocked;
	}

	static readonly Stack<List<(int type, int readiness)>> rankPool = new();

	static List<(int type, int readiness)> RankByReadiness(Context context, IEnumerable<int> options)
	{
		var ranked = rankPool.Count > 0 ? rankPool.Pop() : new List<(int, int)>();
		foreach (int option in options)
			ranked.Add((option, context.Readiness(option)));
		if (ranked.Count > 1)
			StableSort(ranked);
		return ranked;
	}

	static void StableSort(List<(int type, int readiness)> ranked)
	{
		for (int index = 1; index < ranked.Count; index++)
		{
			var item = ranked[index];
			int at = index - 1;
			while (at >= 0 && ranked[at].readiness < item.readiness)
			{
				ranked[at + 1] = ranked[at];
				at--;
			}
			ranked[at + 1] = item;
		}
	}

	static PlanStep PlanStation(Context context, IEnumerable<int> stationItems, int depth)
	{
		foreach (int item in stationItems)
		{
			if (context.Count(item) > 0)
				return new PlaceStationStep(item);
		}
		if (Stations.TeammateFetching(context.Bot, stationItems))
			return PlanStep.Blocked;
		var step = ObtainAny(context, stationItems, depth, allowGrind: false);
		if (step is GatherStep or ScoutStep)
			Stations.ClaimFetch(context.Bot, stationItems);
		return step;
	}

	static int resolveCalls;
	// Buddies never craft with wood. The buddy planner calls goals directly
	// (not through PlanGoal), so this default is what their planning actually sees —
	// wood recipes stay blocked, e.g. a plain torch is bought rather than crafted.
	static bool woodAllowed = false;

	static PlanStep PlanGoal(Bot bot, ProgressionGoal goal)
	{
		// Reset the chain each time a goal is resolved so ChainItems ends up holding only the chain
		// of the goal that is actually chosen, not every goal the planner tried and found blocked.
		// A buddy then keeps the materials for the craft it can do now and shelves the rest — a
		// blocked upgrade's ore/bars (no forge/anvil for them yet) go back to storage.
		chainItems.Clear();
		bool outer = woodAllowed;
		var outerGoal = planning;
		planning = goal;
		try
		{
			woodAllowed = false;
			var step = goal.Plan(bot);
			if (step is not BlockedStep || !ProgressionGoals.Unwrap(goal).MayUseWood)
				return step;
			woodAllowed = true;
			return goal.Plan(bot);
		}
		finally
		{
			woodAllowed = outer;
			planning = outerGoal;
		}
	}

	static ProgressionGoal planning;

	const int HardmodePickPower = 100;
	static readonly System.Collections.Generic.Dictionary<int, (uint at, bool lacking)> pickaxeLack = new();

	static bool ReservedForPickaxe(Bot bot, int itemType)
	{
		if (!Main.hardMode || itemType is not (Terraria.ID.ItemID.HellstoneBar or Terraria.ID.ItemID.Hellstone))
			return false;
		if (ProgressionGoals.Unwrap(planning) is GearGoal { Kind: GearKind.Pickaxe })
			return false;
		if (pickaxeLack.TryGetValue(bot.FactionId, out var cached) && cached.at == Main.GameUpdateCount)
			return cached.lacking;
		bool lacking = !Systems.BotWorldSystem.Bots.Any(member => member.FactionId == bot.FactionId && Equipment.BestPower(member.Avatar, GearKind.Pickaxe) >= HardmodePickPower);
		pickaxeLack[bot.FactionId] = (Main.GameUpdateCount, lacking);
		return lacking;
	}

	static bool UsesWood(Recipe recipe) => recipe.requiredItem.Any(required => ResourceSources.IsWood(required.type));

	static PlanStep Resolve(Context context, int itemType, int amount, int depth)
	{
		resolveCalls++;
		if (context.Resolves > ResolveBudget)
			return PlanStep.Blocked;
		if (ReservedForPickaxe(context.Bot, itemType))
			return PlanStep.Blocked;
		var avatar = context.Bot.Avatar;
		int have = context.Count(itemType) + Equipment.WornCount(avatar, itemType);
		if (have >= amount)
			return null;
		if (!woodAllowed && ResourceSources.IsWood(itemType))
			return PlanStep.Blocked;
		int stored = context.Fresh && depth == 0 || !Inventory.HasRoomForType(context.Bot.Avatar, itemType) ? 0 : BaseStorage.Count(context.Bot.Faction, itemType);
		bool awayFromBase = !Shops.WithinShoppingTrip(context.Bot, context.Bot.Faction.BaseCenter);
		if (stored > 0 && !awayFromBase)
			return new WithdrawStep(itemType, Math.Min(stored, amount - have));
		var local = ResolveWithoutStorage(context, itemType, amount, have, depth);
		bool storageCovers = stored >= amount - have && local is GatherStep && !Outpost.IsAfield(context.Bot);
		return stored > 0 && (storageCovers || local is BlockedStep && !context.Bot.CommittedToMining && !Outpost.IsAfield(context.Bot)) ? new WithdrawStep(itemType, Math.Min(stored, amount - have)) : local;
	}

	const int ResolveBudget = 600;

	static PlanStep ResolveWithoutStorage(Context context, int itemType, int amount, int have, int depth)
	{
		if (++context.Resolves > ResolveBudget || context.Blocked.Contains(itemType))
			return PlanStep.Blocked;
		if (depth > MaxDepth || !context.Visiting.Add(itemType))
			return PlanStep.Blocked;
		PlanStep result = null;
		try
		{
			return result = ResolveFresh(context, itemType, amount, have, depth);
		}
		finally
		{
			context.Visiting.Remove(itemType);
			if (result is BlockedStep && context.Resolves <= ResolveBudget)
				context.Blocked.Add(itemType);
		}
	}

	static PlanStep ResolveFresh(Context context, int itemType, int amount, int have, int depth)
	{
		if (CanAffordEasily(context.Bot, itemType, amount - have))
			return PlanPurchase(context.Bot, itemType, amount - have);
		var source = ResourceSources.For(itemType);
		if (source is TileSource { IsTree: false } tiles && (!CanMineAny(context.Bot, tiles) || !World.TilePresence.AnyExists(tiles.TileTypes) || FarmedFromBoss(context.Bot, itemType)))
		{
			WishBossDrop(context.Bot, itemType);
			return PlanStep.Blocked;
		}
		if (source is TileSource { IsTree: false })
			WishBossDrop(context.Bot, itemType);
		if (source is TileSource { IsTree: true } trees && context.Bot.CenterTile.Y > World.TileQuery.SurfaceY(context.Bot.CenterTile.X) + UndergroundMargin
			&& Systems.BotWorldSystem.KnowledgeOf(context.Bot.Faction).NearestKnown(context.Bot.CenterTile, trees.TileTypes, NoExclusions, NearbyTreeTiles) == null)
			return PlanStep.Blocked;
		if (source != null)
			return UnknownGround(context.Bot, source) is World.Landmark ground ? new ScoutStep(ground, false) : new GatherStep(itemType, amount - have, source);
		foreach (var recipe in RecipeIndex.For(itemType).OrderBy(UsesWood))
		{
			int crafts = (amount - have + recipe.createItem.stack - 1) / Math.Max(1, recipe.createItem.stack);
			var step = PlanRecipe(context, recipe, depth, crafts);
			if (step is not BlockedStep)
				return step;
		}
		WishBossDrop(context.Bot, itemType);
		return PlanPurchase(context.Bot, itemType, amount - have);
	}

	public static PlanStep ObtainPlatforms(Bot bot, int amount) =>
		Obtain(bot, Terraria.ID.ItemID.StonePlatform, amount) is var stone and not BlockedStep ? stone : Obtain(bot, Terraria.ID.ItemID.WoodPlatform, amount);

	static int gearPlanning;

	public static PlanStep WithGearPriority(System.Func<PlanStep> plan)
	{
		gearPlanning++;
		try
		{
			return plan();
		}
		finally
		{
			gearPlanning--;
		}
	}

	public static PlanStep ObtainGear(Bot bot, int[] options)
	{
		gearPlanning++;
		try
		{
			return ObtainAny(bot, options);
		}
		finally
		{
			gearPlanning--;
		}
	}

	static bool FarmedFromBoss(Bot bot, int itemType) =>
		Bosses.BossDrops.SourceOf(itemType) is { } boss && Bosses.BossCredit.HasDefeated(bot.Faction, boss);

	static void WishBossDrop(Bot bot, int itemType)
	{
		if (Bosses.BossDrops.SourceOf(itemType) is { } boss && Bosses.BossCredit.HasDefeated(bot.Faction, boss) && Building.BaseStorage.Count(bot.Faction, itemType) == 0)
		{
			if (!bot.Faction.WantsRefight(boss.BossType))
				BotDiagnostics.Log(bot, $"wants to refight {boss.Name} for {Lang.GetItemNameValue(itemType)} (goal {ProgressionGoals.Unwrap(planning)?.Describe()})");
			bot.Faction.WishRefight(boss.BossType, gearPlanning > 0);
		}
	}

	static bool CanMineAny(Bot bot, TileSource tiles)
	{
		int pick = bot.Hands.BestPickaxe?.pick ?? 0;
		foreach (int tile in tiles.TileTypes)
		{
			if (Navigation.PickRequirement.MinimumPick(tile, 0, Main.maxTilesY) <= pick)
				return true;
			if (tile == Terraria.ID.TileID.Hellstone && Main.hardMode && bot.Hands.Explosives.Carries)
				return true;
		}
		return false;
	}

	static PlanStep PlanRecipe(Context context, Recipe recipe, int depth, int crafts)
	{
		if (!ConditionsAchievable(context.Bot, recipe))
			return PlanStep.Blocked;
		var avatar = context.Bot.Avatar;
		bool deep = Outpost.IsAfield(context.Bot);
		foreach (int tile in recipe.requiredTile)
		{
			var stationItems = Stations.ItemsPlacing(tile);
			bool portable = Bots.Tasks.CraftTask.IsPortableStationTile(tile);
			if (portable && stationItems.Any(item => context.Count(item) > 0))
				continue;
			if (deep && !Stations.IsWorldOnly(tile) && !BossPrep.IsSummonMaterial(context.Bot, recipe.createItem.type) && !StationNearby(context.Bot, tile))
				return portable && stationItems.Count > 0 && (stationItems.Any(item => RecipeIndex.For(item).Any()) || !Stations.BaseHas(context.Bot.Faction, tile))
					? PlanStation(context, stationItems, depth + 1) : PlanStep.Blocked;
			if (Stations.IsReachableStation(context.Bot.Faction, tile, context.Bot.CenterTile))
				continue;
			if (tile == Terraria.ID.TileID.DemonAltar)
				return new ScoutStep(World.Landmarks.WorldEvil, true, Terraria.ID.TileID.DemonAltar);
			return stationItems.Count == 0 ? PlanStep.Blocked : PlanStation(context, stationItems, depth + 1);
		}
		bool atStations = recipe.requiredTile.All(tile => tile < 0 || StationWithin(context.Bot, tile, HandsOnReach));
		foreach (var required in recipe.requiredItem)
		{
			var accepted = RecipeIndex.AcceptedTypes(recipe, required);
			int have = context.CountAny(accepted);
			foreach (int type in accepted)
				have += Equipment.WornCount(avatar, type);
			if (have >= required.stack * crafts || have >= required.stack && atStations)
				continue;
			var ingredient = ResolveIngredient(context, accepted, required.stack * crafts, have, depth);
			if (have >= required.stack && ingredient is BlockedStep)
				continue;
			if (ingredient is not BlockedStep)
				foreach (var part in recipe.requiredItem)
					chainItems.UnionWith(RecipeIndex.AcceptedTypes(recipe, part));
			return ingredient;
		}
		return new CraftStep(recipe);
	}

	const float DeepStationReach = 16f * 60f;

	static bool StationNearby(Bot bot, int tile) =>
		Stations.LocateAnywhere(bot.Faction, tile, bot.CenterTile) is Microsoft.Xna.Framework.Point station
		&& Microsoft.Xna.Framework.Vector2.Distance(bot.Center, station.ToWorldCoordinates()) <= DeepStationReach;

	static PlanStep ResolveIngredient(Context context, IEnumerable<int> accepted, int needed, int have, int depth)
	{
		var avatar = context.Bot.Avatar;
		var ranked = rankPool.Count > 0 ? rankPool.Pop() : new List<(int, int)>();
		try
		{
			foreach (int type in accepted)
				ranked.Add((type, context.Count(type)));
			StableSort(ranked);
			foreach (var (candidate, held) in ranked)
			{
				if (context.Visiting.Contains(candidate))
					continue;
				var step = Resolve(context, candidate, needed - have + held, depth + 1);
				if (step != null && step is not BlockedStep)
					return step;
			}
			return PlanStep.Blocked;
		}
		finally
		{
			ranked.Clear();
			rankPool.Push(ranked);
		}
	}

	const int EasyPurchaseShare = 4;
	const int UndergroundMargin = 20;
	const int NearbyTreeTiles = 40;
	static readonly HashSet<Point> NoExclusions = new();

	public static bool CanAffordEasily(Bot bot, int itemType, int amount)
	{
		if (amount <= 0 || !Shops.IsSold(itemType))
			return false;
		long coins = Utils.CoinsCount(out _, bot.Avatar.inventory);
		return coins > 0 && Shops.Offer(bot, itemType) is var (seller, price) && Shops.WithinShoppingTrip(bot, seller.Center) && (long)price * amount * EasyPurchaseShare <= coins;
	}

	const float SurfaceShoppingReach = 16f * 250f;

	static bool SurfaceShoppingTrip(Bot bot, NPC seller) =>
		bot.CenterTile.Y < Main.worldSurface && seller.Center.Y < Main.worldSurface * 16f && Vector2.Distance(bot.Center, seller.Center) < SurfaceShoppingReach;

		public static PlanStep PlanPurchase(Bot bot, int itemType, int amount)
	{
		if (Shops.Offer(bot, itemType) is not var (seller, price) || !Shops.WithinShoppingTrip(bot, seller.Center) && !SurfaceShoppingTrip(bot, seller))
			return PlanStep.Blocked;
		long coins = Utils.CoinsCount(out _, bot.Avatar.inventory);
		return coins >= (long)price * amount ? new BuyStep(itemType, amount, seller.type) : PlanStep.Blocked;
	}

	static World.Landmark? UnknownGround(Bot bot, ResourceSource source)
	{
		var ground = source switch { TileSource tiles => tiles.Ground, NpcSource npcs => npcs.Ground, _ => null };
		return ground is World.Landmark landmark && BotWorldSystem.KnowledgeOf(bot.Faction).LandmarkOf(landmark) == null ? landmark : null;
	}

	static bool ConditionsAchievable(Bot bot, Recipe recipe)
	{
		foreach (var condition in recipe.Conditions)
		{
			if (condition != Condition.NearWater || World.WaterFinder.NearestShore(bot.Faction.BaseTile) == null)
				return false;
		}
		return true;
	}

	public static bool NeedsWater(Recipe recipe) => recipe.Conditions.Contains(Condition.NearWater);

	static int Readiness(Context context, int itemType)
	{
		var bot = context.Bot;
		var recipe = RecipeIndex.For(itemType).FirstOrDefault();
		if (recipe == null)
			return context.Count(itemType);
		var knowledge = BotWorldSystem.KnowledgeOf(bot.Faction);
		int score = 0;
		foreach (var required in recipe.requiredItem)
		{
			score += 4 * Math.Min(required.stack, context.CountAny(RecipeIndex.AcceptedTypes(recipe, required)));
			var subRecipe = RecipeIndex.For(required.type).FirstOrDefault();
			if (subRecipe == null)
				continue;
			foreach (var raw in subRecipe.requiredItem)
			{
				score += Math.Min(raw.stack * required.stack, context.Count(raw.type));
				if (ResourceSources.For(raw.type) is TileSource tiles && knowledge.KnowsAny(tiles.TileTypes))
					score += 10;
			}
		}
		return score;
	}

	const uint BlockedMemoTicks = 600;
	static readonly Dictionary<int, (uint at, HashSet<int> items)> blockedByBot = new();

	static HashSet<int> BlockedFor(Bot bot)
	{
		if (blockedByBot.TryGetValue(bot.Id, out var memo) && Main.GameUpdateCount - memo.at < BlockedMemoTicks)
			return memo.items;
		var items = memo.items ?? new HashSet<int>();
		items.Clear();
		blockedByBot[bot.Id] = (Main.GameUpdateCount, items);
		return items;
	}

	sealed class Context
	{
		static Context idle;

		public Bot Bot { get; private set; }
		public bool Fresh { get; set; }
		public HashSet<int> Visiting { get; } = new();
		public HashSet<int> Blocked { get; private set; }
		public int Resolves { get; set; }
		readonly Dictionary<int, int> held = new();
		readonly Dictionary<int, int> readiness = new();

		public static Context Rent(Bot bot)
		{
			var context = idle ?? new Context();
			idle = null;
			context.Bot = bot;
			context.Fresh = false;
			context.Visiting.Clear();
			context.Blocked = BlockedFor(bot);
			context.Resolves = 0;
			context.readiness.Clear();
			context.counted = false;
			return context;
		}

		bool counted;

		public int Count(int itemType)
		{
			if (!counted)
			{
				counted = true;
				held.Clear();
				foreach (var item in Inventory.Items(Bot.Avatar))
					held[item.type] = held.GetValueOrDefault(item.type) + item.stack;
			}
			return held.GetValueOrDefault(itemType);
		}

		public int CountAny(IReadOnlyList<int> itemTypes)
		{
			int total = 0;
			for (int index = 0; index < itemTypes.Count; index++)
				total += Count(itemTypes[index]);
			return total;
		}

		public int Readiness(int itemType)
		{
			if (!readiness.TryGetValue(itemType, out int score))
				readiness[itemType] = score = ProgressionPlanner.Readiness(this, itemType);
			return score;
		}

		public PlanStep Release(PlanStep step)
		{
			Bot = null;
			idle = this;
			return step;
		}
	}
}
