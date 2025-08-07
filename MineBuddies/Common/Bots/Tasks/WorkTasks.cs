using System;
using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Building;
using MineBuddies.Common.Planning;
using MineBuddies.Common.Systems;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

public sealed class CraftTask : BotTask
{
	const int CraftDelayTicks = 20;
	const float BaseArrivalRadius = 16f * 2f;
	const float StationArrivalRadius = 16f * 3f;
	const float StationStandRadius = 12f;
	const float RecallTripDistance = 16f * 120f;
	const int RecallAfterWorkTicks = 600;

	int craftTimer;

	public CraftTask(Bot bot) : base(bot) { }

	public override string NameKey => Bot.Brain.Plan is PlaceStationStep ? "PlaceStation" : "Craft";

	public override float Evaluate()
	{
		switch (Bot.Brain.Plan)
		{
			case CraftStep craft:
				if (UsesWood(craft.Recipe))
					return 0f;
				if (NeedsHomeTrip(craft.Recipe) && Systems.BotWorldSystem.Bots.Count > 1 && !UpgradeTrips.Available(Bot.Id))
					return 0f;
				Detail = craft.Recipe.createItem.Name;
				break;
			default:
				// Buddies never make or place crafting stations, and never
				// craft with wood — torches and the like come from merchants.
				return 0f;
		}
		return 55f + Traits.Building * 25f;
	}

	const float NearStationRange = Planning.Stations.ReachableStationDistance;

	static bool UsesWood(Recipe recipe) =>
		recipe.acceptedGroups.Contains(Terraria.ID.RecipeGroupID.Wood)
		|| recipe.requiredItem.Any(item => Planning.ResourceSources.IsWood(item.type));

	bool NeedsHomeTrip(Recipe recipe) =>
		recipe.requiredTile.Count > 0
		&& Vector2.Distance(Bot.Center, Bot.Faction.BaseCenter) > NearStationRange
		&& !StationsNearby(recipe);

	// Every station the recipe needs is already standing within reach of where the buddy
	// is now, so it can craft on the spot (e.g. at a work bench it found out in the world)
	// instead of trekking home.
	bool StationsNearby(Recipe recipe)
	{
		foreach (var tile in recipe.requiredTile)
		{
			if (tile < 0)
				continue;
			if (Stations.LocateAnywhere(Bot.Faction, tile, Bot.CenterTile) is not Point station
				|| Vector2.Distance(Bot.Center, station.ToWorldCoordinates()) > NearStationRange)
				return false;
		}
		return true;
	}

	public override void Start()
	{
		base.Start();
		craftTimer = 0;
		if (Bot.Brain.Plan is CraftStep craft && NeedsHomeTrip(craft.Recipe))
			UpgradeTrips.Claim(Bot.Id);
	}

	public override void Tick()
	{
		switch (Bot.Brain.Plan)
		{
			case CraftStep craft:
				TickCraft(craft.Recipe);
				break;
			case PlaceStationStep place:
				TickPlace(place.ItemType);
				break;
			default:
				IsFinished = true;
				break;
		}
	}

	bool AtBase => Vector2.Distance(Bot.Center, Bot.Faction.BaseCenter) < BaseArrivalRadius + 8f;

	void TickCraft(Recipe recipe)
	{
		Avatar.AdjTiles();
		int missingStation = recipe.requiredTile.FirstOrDefault(tile => !Avatar.adjTile[tile], -1);
		if (missingStation >= 0)
		{
			// Buddies never place a station — they only craft at one that is
			// already standing nearby. If none is close, give up on this recipe.
			var station = Stations.LocateAnywhere(Bot.Faction, missingStation, Bot.CenterTile);
			if (station is Point found && Vector2.Distance(Bot.Center, found.ToWorldCoordinates()) <= NearStationRange)
				WalkToStation(missingStation);
			else
				IsFinished = true;
			return;
		}
		if (ProgressionPlanner.NeedsWater(recipe) && !WaterFinder.IsNearWater(Bot.CenterTile))
		{
			WalkToWater();
			return;
		}
		Bot.Motor.Stop();
		Equipment.UnequipIngredients(Avatar, recipe);
		if (!Crafting.HasIngredients(Avatar, recipe))
		{
			BotDiagnostics.Log(Bot, $"missing ingredients for {recipe.createItem.Name}");
			IsFinished = true;
			return;
		}
		if (++craftTimer < CraftDelayTicks)
			return;
		if (Crafting.TryCraft(Avatar, recipe))
		{
			Bot.Watchdog.RecordProgress();
			Accomplished = true;
		}
		BotDiagnostics.Log(Bot, $"crafted {recipe.createItem.Name}");
		PackUpPortableStations();
		IsFinished = true;
	}

	const float PortableStationDistance = 16f * 40f;
	const int PortableDepth = 3;

	static readonly HashSet<int> PortableStationTiles = new()
	{
		TileID.WorkBenches, TileID.Furnaces, TileID.Anvils, TileID.Hellforge, TileID.MythrilAnvil, TileID.AdamantiteForge, TileID.Sawmill, TileID.Loom
	};

	public static bool IsPortableStation(Item item) => item.createTile >= 0 && PortableStationTiles.Contains(item.createTile);

	public static bool IsPortableStationTile(int tileType) => PortableStationTiles.Contains(tileType);

	readonly List<(Point tile, int itemType)> placedStations = new();

	bool FarFromStation(int stationTile)
	{
		if (!PortableStationTiles.Contains(stationTile))
			return false;
		var station = Stations.LocateAnywhere(Bot.Faction, stationTile, Bot.CenterTile);
		return station is not Point found || Vector2.Distance(Bot.Center, found.ToWorldCoordinates()) > PortableStationDistance;
	}

	bool SetUpPortableStation(int stationTile, int depth)
	{
		var carried = Inventory.Items(Avatar).FirstOrDefault(item => item.createTile == stationTile);
		if (carried != null)
			return PlaceNearby(carried, stationTile);
		if (depth <= 0)
			return false;
		foreach (int itemType in Stations.ItemsPlacing(stationTile))
		{
			foreach (var recipe in RecipeIndex.For(itemType))
			{
				if (!Crafting.HasIngredients(Avatar, recipe))
					continue;
				int missing = recipe.requiredTile.FirstOrDefault(tile => !Avatar.adjTile[tile], -1);
				if (missing < 0)
				{
					Crafting.TryCraft(Avatar, recipe);
					BotDiagnostics.Log(Bot, $"crafted a portable {recipe.createItem.Name}");
					return true;
				}
				if (PortableStationTiles.Contains(missing) && SetUpPortableStation(missing, depth - 1))
					return true;
			}
		}
		return false;
	}

	bool PlaceNearby(Item station, int stationTile)
	{
		var feet = Navigation.PathFinder.FeetOf(Bot.Npc);
		string name = station.Name;
		int itemType = station.type;
		foreach (int dx in new[] { 2, -3, 3, -4, 1, -2 })
		{
			for (int dy = 0; dy >= -1; dy--)
			{
				var spot = new Point(feet.X + dx, feet.Y + dy);
				if (!Bot.Hands.CanReach(station, spot) || !Bot.Hands.Place(station, spot))
					continue;
				if (FindPlaced(spot, stationTile) is Point placed)
					placedStations.Add((placed, itemType));
				Avatar.AdjTiles();
				BotDiagnostics.Log(Bot, $"set up a portable {name} at {spot}");
				return true;
			}
		}
		return false;
	}

	static Point? FindPlaced(Point near, int tileType)
	{
		for (int x = near.X - 2; x <= near.X + 2; x++)
		{
			for (int y = near.Y - 2; y <= near.Y + 1; y++)
			{
				if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == tileType)
					return new Point(x, y);
			}
		}
		return null;
	}

	void PackUpPortableStations()
	{
		foreach (var (tile, itemType) in placedStations)
		{
			if (!Main.tile[tile.X, tile.Y].HasTile || !PortableStationTiles.Contains(Main.tile[tile.X, tile.Y].TileType))
				continue;
			WorldGen.KillTile(tile.X, tile.Y);
			Bot.Hands.PickUpDropNear(tile, item => item.type == itemType);
		}
		placedStations.Clear();
	}

	public override void Stop()
	{
		UpgradeTrips.Release(Bot.Id);
		PackUpPortableStations();
		base.Stop();
	}

	void WalkToWater()
	{
		if (WaterFinder.NearestShore(Bot.Faction.BaseTile) is not Point shore)
		{
			BotDiagnostics.Log(Bot, "no water found near base");
			IsFinished = true;
			return;
		}
		Bot.Motor.MoveTo(shore.ToWorldCoordinates(), StationArrivalRadius);
		if (Bot.Motor.IsStuck)
		{
			BotDiagnostics.Log(Bot, $"stuck walking to water at {shore}");
			IsFinished = true;
		}
	}

	const uint StationStuckMemoryTicks = 1800;
	uint stationStuckAt;

	bool MoveAndCheckStuck(Vector2 target)
	{
		Bot.Motor.MoveTo(target, StationStandRadius);
		return Bot.Motor.IsStuck;
	}

		void WalkToStation(int stationTile)
	{
		var location = Stations.LocateAnywhere(Bot.Faction, stationTile, Bot.CenterTile);
		if (location is not Point station)
		{
			BotDiagnostics.Log(Bot, $"station tile {stationTile} not found at base");
			Stations.Invalidate(Bot.Faction);
			IsFinished = true;
			return;
		}
		if (Vector2.Distance(Bot.Center, station.ToWorldCoordinates()) > RecallTripDistance && Bot.Hands.TicksSinceWork > RecallAfterWorkTicks && Bot.Faction.Settlement?.Contains(station.X, station.Y) != false && (RecallLandsAtBase() || Bot.OutpostBed != null) && RecallBringsCloser(station.ToWorldCoordinates()) && TryRecallToCamp())
			return;
		var standAt = World.Grounds.StandingSpotNear(station) is Point feet ? Navigation.PathFinder.BodyCenterAt(feet) : station.ToWorldCoordinates();
		bool remote = Bot.Faction.Settlement?.Contains(station.X, station.Y) != true;
		if (remote ? !TravelOrTunnel(standAt, StationStandRadius) : MoveAndCheckStuck(standAt))
		{
			BotDiagnostics.Log(Bot, $"stuck walking to station tile {stationTile} at {station}; motor: {Bot.Motor.Describe()}{World.TerrainDump.Around(Bot.CenterTile, 30, 12)}");
			stationStuckAt = Main.GameUpdateCount;
			if (Bot.Faction.Settlement is { } camp && camp.Contains(station.X, station.Y) && Bot.CenterTile.Y > camp.Floor)
				Bot.Watchdog.RequestEscape();
			// The station is out of reach — pause this plan instead of immediately
			// re-planning it and jamming against the same spot (e.g. a 2nd-floor bench).
			Bot.Brain.SuppressCurrentGoal();
			IsFinished = true;
		}
	}

	const int FootprintWidth = 3;

	bool FlattenFloors(Item item)
	{
		bool changed = false;
		foreach (var spot in Stations.PlacementSpots(Bot.Faction, item))
		{
			for (int dx = 0; dx < FootprintWidth; dx++)
			{
				var floor = Main.tile[spot.X + dx, spot.Y + 1];
				if (!floor.HasTile || !floor.IsHalfBlock && floor.Slope == SlopeType.Solid || !Main.tileSolid[floor.TileType] || Main.tileSolidTop[floor.TileType])
					continue;
				floor.IsHalfBlock = false;
				floor.Slope = SlopeType.Solid;
				WorldGen.SquareTileFrame(spot.X + dx, spot.Y + 1);
				changed = true;
			}
		}
		return changed;
	}

	Point? GraveOnSpot(Item item)
	{
		if (Bot.Hands.BestPickaxe == null)
			return null;
		foreach (var spot in Stations.PlacementSpots(Bot.Faction, item))
		{
			for (int dx = 0; dx <= 1; dx++)
			{
				for (int dy = -1; dy <= 0; dy++)
				{
					var tile = Main.tile[spot.X + dx, spot.Y + dy];
					if (tile.HasTile && tile.TileType is TileID.Tombstones or TileID.Banners)
						return new Point(spot.X + dx, spot.Y + dy);
				}
			}
		}
		return null;
	}

	const uint FailedSpotTicks = 7200;
	static readonly Dictionary<Point, uint> failedSpots = new();

	static bool Usable(Point spot) => !failedSpots.TryGetValue(spot, out uint at) || Main.GameUpdateCount - at >= FailedSpotTicks;

	void ForgetSpot(Point spot, string itemName)
	{
		if (failedSpots.Count > 256)
			failedSpots.Clear();
		failedSpots[spot] = Main.GameUpdateCount;
		BotDiagnostics.Log(Bot, $"cannot reach {spot} to place {itemName}; trying another spot");
	}

		const float DoorReach = 16f * 5f;

	Point? DoorOnSpot(Item item)
	{
		foreach (var spot in Stations.PlacementSpots(Bot.Faction, item))
		{
			if (!OnGround(spot))
				continue;
			for (int dx = 0; dx <= 1; dx++)
				for (int dy = -1; dy <= 0; dy++)
					if (TileQuery.TypeAt(new Point(spot.X + dx, spot.Y + dy)) == TileID.OpenDoor)
						return new Point(spot.X + dx, spot.Y + dy);
		}
		return null;
	}

	static bool OnGround(Point spot) =>
		World.TileQuery.IsSolid(spot.X, spot.Y + 1) && !Main.tileFrameImportant[Main.tile[spot.X, spot.Y + 1].TileType]
		|| Main.tile[spot.X, spot.Y + 1].HasTile && Main.tileTable[Main.tile[spot.X, spot.Y + 1].TileType]
		|| World.TileQuery.IsPlatform(spot.X, spot.Y + 1);

	void TickPlace(int itemType)
	{
		var item = Inventory.Items(Avatar).FirstOrDefault(candidate => candidate.type == itemType);
		if (item == null)
		{
			IsFinished = true;
			return;
		}
		var spot = Stations.PlacementSpots(Bot.Faction, item).Cast<Point?>().FirstOrDefault(candidate => Usable(candidate.Value) && OnGround(candidate.Value) && Bot.Hands.CanPlaceAt(item, candidate.Value));
		if (spot == null && FlattenFloors(item))
			spot = Stations.PlacementSpots(Bot.Faction, item).Cast<Point?>().FirstOrDefault(candidate => Usable(candidate.Value) && OnGround(candidate.Value) && Bot.Hands.CanPlaceAt(item, candidate.Value));
		if (spot == null)
			spot = Stations.PlacementSpots(Bot.Faction, item).Cast<Point?>().FirstOrDefault(candidate => Usable(candidate.Value) && OnGround(candidate.Value) && Bot.Hands.CanPlaceClearingRopes(item, candidate.Value));
		if (spot == null && GraveOnSpot(item) is Point grave)
		{
			if (!Bot.Hands.CanReach(Bot.Hands.BestPickaxe, grave))
			{
				Bot.Motor.MoveTo(grave.ToWorldCoordinates(), BaseArrivalRadius);
				if (Bot.Motor.IsStuck)
					IsFinished = true;
				return;
			}
			Bot.Motor.Stop();
			if (Bot.Hands.Dig(grave) is ToolResult.Unbreakable or ToolResult.NoTool)
				IsFinished = true;
			return;
		}
		if (spot == null && DoorOnSpot(item) is Point door)
		{
			if (Vector2.Distance(Bot.Center, door.ToWorldCoordinates()) > DoorReach)
			{
				Bot.Motor.MoveTo(door.ToWorldCoordinates(), BaseArrivalRadius);
				if (Bot.Motor.IsStuck)
					IsFinished = true;
				return;
			}
			Bot.Motor.Stop();
			if (!WorldGen.CloseDoor(door.X, door.Y, true))
				IsFinished = true;
			return;
		}
		if (spot is not Point target)
		{
			BotDiagnostics.Log(Bot, $"no valid spot to place {item.Name} near base {Bot.Faction.BaseTile}");
			IsFinished = true;
			return;
		}
		if (!Bot.Hands.CanReach(item, target))
		{
			Bot.Motor.MoveTo(target.ToWorldCoordinates(), BaseArrivalRadius);
			if (Bot.Motor.IsStuck)
			{
				ForgetSpot(target, item.Name);
				IsFinished = true;
			}
			return;
		}
		Bot.Motor.Stop();
		string name = item.Name;
		if (!Bot.Hands.Ready || !Bot.Hands.Place(item, target))
			return;
		Stations.Invalidate(Bot.Faction);
		BaseStorage.Reset();
		BotDiagnostics.Log(Bot, $"placed {name} at {target}");
		Accomplished = true;
		IsFinished = true;
	}
}

public sealed class GatherTask : BotTask
{
	const int KnowledgeSearchRadius = 400;
	const int SearchCooldownTicks = 30;
	const int ForgetUnreachableTicks = 3600;
	const int ProspectStepTiles = 20;
	const int ProspectDepthTiles = 40;
	const int TreeProspectTiles = 40;

	readonly HashSet<Point> unreachable = new();
	GatherStep step;
	Point? target;
	int prospectDirection = 1;
	Vector2? prospectTarget;
	readonly HashSet<Point> visitedCaves = new();
	int searchCooldown;
	uint unreachableClearedAt;

	public GatherTask(Bot bot) : base(bot) { }

	TileSource Tiles => (TileSource)step.Source;

	public override string NameKey => step?.Source is TileSource { IsTree: true } ? "Chop" : target == null ? "Prospect" : "Mine";

	public override float Evaluate()
	{
		// Buddies are companions: they never run off on their own prospecting
		// expeditions (which dig deep shafts). They mine only what is near the
		// player (OpportunisticMine) and help the player's own vein (HelpMine);
		// the storage-base builder fetches its stone through StorageBuildTask.
		return 0f;
	}

	public override void Start()
	{
		base.Start();
		target = null;
		prospectTarget = null;
		searchCooldown = 0;
		prospectDirection = Main.rand.NextBool() ? 1 : -1;
		if (!Tiles.IsTree && Main.rand.NextFloat() < TeleportChance && Shops.WithinShoppingTrip(Bot, Bot.Faction.BaseCenter))
			TryRandomTeleport();
	}

	const float TeleportChance = 0.3f;

	public override void Tick()
	{
		if (Main.GameUpdateCount - unreachableClearedAt > ForgetUnreachableTicks)
		{
			unreachable.Clear();
			unreachableClearedAt = Main.GameUpdateCount;
		}
		if (!TargetStillValid() && --searchCooldown <= 0)
		{
			searchCooldown = SearchCooldownTicks;
			target = FindTarget();
		}
		if (target is not Point tile)
		{
			Prospect();
			return;
		}
		bool chopping = Tiles.IsTree && !TileQuery.IsExposedLivingWood(tile.X, tile.Y);
		bool cutting = !Tiles.IsTree && Main.tileCut[Math.Max(0, TileQuery.TypeAt(tile))];
		var tool = chopping ? Bot.Hands.BestAxe : cutting ? Bot.Hands.BestWeapon() ?? Bot.Hands.BestPickaxe : Bot.Hands.BestPickaxe;
		if (tool != null && Bot.Hands.CanReach(tool, tile))
		{
			Bot.Motor.Stop();
			Bot.Motor.Face(tile.ToWorldCoordinates());
			int tileType = TileQuery.TypeAt(tile);
			if (tileType < 0)
			{
				target = null;
				return;
			}
			var result = chopping ? Bot.Hands.Chop(tile)
				: Main.tileCut[tileType] ? Bot.Hands.Cut(tile)
				: Bot.Hands.Dig(tile);
			if (result is ToolResult.Unbreakable or ToolResult.NoTool && !Blast(tile))
				Abandon(tile);
			return;
		}
		Bot.Motor.MoveTo(tile.ToWorldCoordinates(), 24f);
		if (Bot.Motor.IsStuck)
			Abandon(tile);
	}

	bool Blast(Point tile) => Main.hardMode && TileQuery.TypeAt(tile) == TileID.Hellstone && (Bot.Hands.Explosives.IsFused || Bot.Hands.Explosives.Light(tile));

	bool TargetStillValid()
	{
		if (target is not Point tile || !Tiles.TileTypes.Contains(TileQuery.TypeAt(tile)) || !Tiles.Accepts(tile.X, tile.Y))
			return false;
		return !Tiles.IsTree || TileQuery.IsWoodSource(tile.X, tile.Y);
	}

	void Abandon(Point tile)
	{
		unreachable.Add(tile);
		target = null;
		Bot.Motor.Stop();
	}

	const int KnownCandidates = 8;

	Point? FindTarget()
	{
		var origin = Bot.CenterTile;
		var knowledge = BotWorldSystem.KnowledgeOf(Bot.Faction);
		Func<int, int, bool> accept = Tiles.IsTree ? TileQuery.IsWoodSource : (x, y) => !HouseInspector.IsProtected(x, y) && !TileQuery.InOcean(x, y) && Tiles.Accepts(x, y) && !Bot.Hands.IsReclaimable(new Point(x, y));
		var visible = WorldScan.NearestVisibleTile(origin, Tiles.TileTypes, accept, unreachable, knowledge);
		if (visible != null)
			return visible;
		var rejected = new HashSet<Point>(unreachable);
		for (int attempt = 0; attempt < KnownCandidates; attempt++)
		{
			if (knowledge.NearestKnown(origin, Tiles.TileTypes, rejected, KnowledgeSearchRadius) is not Point tile)
				return null;
			if (accept(tile.X, tile.Y))
				return tile;
			rejected.Add(tile);
		}
		return null;
	}

	void Prospect()
	{
		if (prospectTarget is not Vector2 destination || Bot.Motor.HasArrived)
		{
			destination = ChooseProspectTarget();
			prospectTarget = destination;
			Bot.Motor.Stop();
		}
		bool moving = DeepOre() || Tiles.Ground == Landmark.Underworld ? TravelOrTunnel(destination, 32f) : MoveToward(destination);
		if (moving)
			return;
		prospectDirection = -prospectDirection;
		prospectTarget = null;
		Bot.Motor.Stop();
	}

	bool MoveToward(Vector2 destination)
	{
		Bot.Motor.MoveTo(destination, 32f);
		return !Bot.Motor.IsStuck;
	}

	const int DeepOreMarginTiles = 20;

	static readonly HashSet<int> DeepOres = new()
	{
		TileID.Cobalt, TileID.Palladium, TileID.Mythril, TileID.Orichalcum, TileID.Adamantite, TileID.Titanium
	};

	bool DeepOre() => Tiles.TileTypes.Overlaps(DeepOres);

	Vector2 ChooseProspectTarget()
	{
		var here = Bot.CenterTile;
		var knowledge = BotWorldSystem.KnowledgeOf(Bot.Faction);
		if (Tiles.Ground is Landmark ground && !Grounds.IsInside(knowledge, ground, here) && Grounds.PickSpot(knowledge, ground, here) is Vector2 spot)
			return spot;
		if (Tiles.Ground == Landmark.Underworld)
		{
			int next = here.X + prospectDirection * ProspectDepthTiles;
			if (next < 50 || next > Main.maxTilesX - 50)
				prospectDirection = -prospectDirection;
			return new Vector2(Utils.Clamp(here.X + prospectDirection * ProspectDepthTiles, 50, Main.maxTilesX - 50) * 16f, here.Y * 16f);
		}
		if (Tiles.IsTree || Tiles.OnSurface)
		{
			int x = Utils.Clamp(here.X + prospectDirection * TreeProspectTiles, 50, Main.maxTilesX - 50);
			if (Tiles.Ground is Landmark home && knowledge.SpanOf(home) is var (minX, maxX) && (x < minX || x > maxX))
			{
				prospectDirection = -prospectDirection;
				x = Utils.Clamp(here.X + prospectDirection * TreeProspectTiles, minX, maxX);
			}
			return new Vector2(x * 16f, TileQuery.SurfaceY(x) * 16f - 24f);
		}
		if (DeepOre() && here.Y < Main.rockLayer + DeepOreMarginTiles)
		{
			int x = Utils.Clamp(here.X + prospectDirection * ProspectStepTiles, 50, Main.maxTilesX - 50);
			return new Vector2(x * 16f, (float)(Main.rockLayer + DeepOreMarginTiles * 2) * 16f);
		}
		if (!DeepOre() && !Tiles.TileTypes.Contains(TileID.Hellstone))
			return SidewaysProspect(here);
		if (CaveFinder.NearestUnvisitedCave(here, visitedCaves) is Point cave && (!DeepOre() || cave.Y > Main.rockLayer))
		{
			visitedCaves.Add(CaveFinder.RegionOf(cave));
			return cave.ToWorldCoordinates();
		}
		bool deepEnough = here.Y > Main.UnderworldLayer - 60;
		int targetX = Utils.Clamp(here.X + prospectDirection * ProspectStepTiles, 50, Main.maxTilesX - 50);
		int targetY = deepEnough ? here.Y : here.Y + ProspectDepthTiles;
		return new Vector2(targetX * 16f, targetY * 16f);
	}

	const int SidewaysStepTiles = 40;
	const float LavaFreeShare = 0.35f;

	static int LavaFreeDepth => (int)(Main.rockLayer + (Main.UnderworldLayer - Main.rockLayer) * LavaFreeShare);

	Vector2 SidewaysProspect(Point here)
	{
		int deepest = LavaFreeDepth;
		int edge = here.X + prospectDirection * SidewaysStepTiles;
		if (edge < 50 || edge > Main.maxTilesX - 50)
			prospectDirection = -prospectDirection;
		if (here.Y <= deepest && CaveFinder.NearestUnvisitedCave(here, visitedCaves, prospectDirection, deepest) is Point cave)
		{
			visitedCaves.Add(CaveFinder.RegionOf(cave));
			return cave.ToWorldCoordinates();
		}
		int x = Utils.Clamp(here.X + prospectDirection * SidewaysStepTiles, 50, Main.maxTilesX - 50);
		int shallowest = (int)Main.worldSurface + ProspectDepthTiles / 2;
		int y = here.Y < shallowest ? here.Y + ProspectDepthTiles : Math.Min(here.Y, deepest);
		return new Vector2(x * 16f, y * 16f);
	}
}

public sealed class PickupTask : BotTask
{
	const float SearchRadius = 16f * 20f;
	const int ForgetUnreachableTicks = 600;

	readonly HashSet<int> unreachable = new();
	int itemIndex = -1;
	uint unreachableClearedAt;

	public PickupTask(Bot bot) : base(bot) { }

	public override string NameKey => "Pickup";

	public override float Evaluate()
	{
		if (Main.GameUpdateCount - unreachableClearedAt > ForgetUnreachableTicks)
		{
			unreachable.Clear();
			unreachableClearedAt = Main.GameUpdateCount;
		}
		itemIndex = NearestWantedItem();
		if (itemIndex < 0)
			return 0f;
		var item = Main.item[itemIndex];
		Detail = item.Name;
		if (item.type == ItemID.FallenStar)
			return 58f;
		if (Bosses.BossCredit.RecentLootPoint is Vector2 loot && Vector2.Distance(item.Center, loot) < BossLootRadius)
			return BossLootPriority;
		if ((item.timeSinceItemSpawned < FreshDropTicks || IsMinedTreasure(item) || ResourceSources.IsWood(item.type)) && Vector2.Distance(item.Center, Bot.Center) < FreshDropRadius)
			return FreshDropPriority;
		bool planned = Bot.Brain.Plan is GatherStep gather && gather.ItemType == item.type;
		return planned ? 60f : 40f;
	}

	const float FreshDropRadius = 16f * 8f;
	const float BossLootRadius = 16f * 50f;
	const float BossLootPriority = 90f;
	const float FreshDropPriority = 86f;
	const int FreshDropTicks = 600;

	static readonly HashSet<int> Gems = new() { ItemID.Amethyst, ItemID.Topaz, ItemID.Sapphire, ItemID.Emerald, ItemID.Ruby, ItemID.Diamond, ItemID.Amber };

	static bool IsMinedTreasure(Item item) =>
		Gems.Contains(item.type) || item.createTile >= 0 && TileID.Sets.Ore[item.createTile];

	int NearestWantedItem()
	{
		int fallenStar = NearestVisibleFallenStar();
		if (fallenStar >= 0)
			return fallenStar;
		int nearest = -1;
		var loot = Bosses.BossCredit.RecentLootPoint;
		float nearestDistance = loot is Vector2 spot && Vector2.Distance(spot, Bot.Center) < BossLootRadius ? BossLootRadius * 2f : SearchRadius;
		for (int i = 0; i < Main.maxItems; i++)
		{
			var item = Main.item[i];
			if (!item.active || unreachable.Contains(i) || ItemReservations.IsReservedForOther(i, Bot) || Junk.IsAbandoned(i) || Junk.IsUnwanted(Bot, item) || !DropRules.MayGrab(Bot, item, i))
				continue;
			if (!Inventory.HasRoomFor(Avatar, item) && !Bot.Brain.PlannedItemTypes.Contains(item.type))
				continue;
			float distance = Vector2.Distance(item.Center, Bot.Center);
			if (distance < nearestDistance)
			{
				nearest = i;
				nearestDistance = distance;
			}
		}
		if (nearest >= 0 && !Inventory.HasRoomFor(Avatar, Main.item[nearest]) && !Junk.MakeRoomFor(Bot, Main.item[nearest]))
			return -1;
		return nearest;
	}

	int NearestVisibleFallenStar()
	{
		var origin = Bot.CenterTile;
		int nearest = -1;
		long nearestDistance = long.MaxValue;
		for (int i = 0; i < Main.maxItems; i++)
		{
			var item = Main.item[i];
			if (!item.active || item.type != ItemID.FallenStar || unreachable.Contains(i) || !Inventory.HasRoomFor(Avatar, item))
				continue;
			var tile = item.Center.ToTileCoordinates();
			if (Math.Abs(tile.X - origin.X) > WorldScan.ViewHalfWidth || Math.Abs(tile.Y - origin.Y) > WorldScan.ViewHalfHeight)
				continue;
			long distance = WorldScan.DistanceSq(origin, tile);
			if (distance < nearestDistance)
			{
				nearest = i;
				nearestDistance = distance;
			}
		}
		return nearest;
	}

	public override void Tick()
	{
		if (itemIndex < 0 || !Main.item[itemIndex].active)
		{
			IsFinished = true;
			return;
		}
		Bot.Motor.MoveTo(Main.item[itemIndex].Center, 8f);
		if (Bot.Motor.HasArrived)
			arrivedTicks++;
		else
			arrivedTicks = 0;
		if (!Bot.Motor.IsStuck && arrivedTicks < ArrivedGraceTicks)
			return;
		unreachable.Add(itemIndex);
		IsFinished = true;
	}

	const int ArrivedGraceTicks = 60;
	int arrivedTicks;

	public override void Start()
	{
		base.Start();
		arrivedTicks = 0;
	}
}
