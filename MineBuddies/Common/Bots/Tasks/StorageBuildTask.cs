using System.Linq;
using MineBuddies.Common.Building;
using MineBuddies.Common.Planning;
using MineBuddies.Common.Systems;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

// Builds and expands the shared storage base. Only one buddy builds at a time
// (StorageBase.BuilderId), it only starts once a player is near spawn with a work
// bench available and at least six buddies on hand (R4/R6), and it mines stone
// when it runs out (R6). The pieces are laid one at a time with the buddy's hands.
public sealed class StorageBuildTask : BotTask
{
	public StorageBuildTask(Bot bot) : base(bot)
	{
	}

	public override string NameKey => "BuildStorage";

	uint lastTraceAt;

	const float Score = 34f;
	const int MinBuddiesToDispatch = 6;
	const int StationScanRadius = 90;

	// Players set their crafting stations near the world spawn, while the base
	// anchor sits ~30 tiles to one side, so look for stations around spawn (cached
	// per tile type). The base chain is: stone →(furnace) gray brick →(by hand)
	// stone platform / (work bench) gray brick wall.
	static readonly System.Collections.Generic.Dictionary<int, (Point? at, uint tick)> stationCache = new();

	static Point? FindStation(int tileType)
	{
		if (stationCache.TryGetValue(tileType, out var cached) && Main.GameUpdateCount - cached.tick < 300)
			return cached.at;
		Point? found = null;
		int cx = Main.spawnTileX, cy = Main.spawnTileY, best = int.MaxValue;
		for (int x = cx - StationScanRadius; x <= cx + StationScanRadius; x++)
			for (int y = cy - StationScanRadius; y <= cy + StationScanRadius; y++)
			{
				if (!WorldGen.InWorld(x, y, 10))
					continue;
				var tile = Main.tile[x, y];
				if (!tile.HasTile || tile.TileType != tileType)
					continue;
				int distance = (x - cx) * (x - cx) + (y - cy) * (y - cy);
				if (distance < best)
				{
					best = distance;
					found = new Point(x, y);
				}
			}
		stationCache[tileType] = (found, Main.GameUpdateCount);
		return found;
	}
	const int SpawnReachTiles = 90;
	const int StoneReserve = 80;

	public override float Evaluate()
	{
		if (Bot.Npc == null)
			return 0f;
		if (StorageBase.IsComplete() && !StorageBase.NeedsExpansion())
			return 0f;
		if (FindStation(TileID.Furnaces) == null)
			return Blocked($"no furnace within {StationScanRadius} tiles of world spawn — gray brick needs one");
		if (FindStation(TileID.WorkBenches) == null)
			return Blocked($"no work bench within {StationScanRadius} tiles of world spawn — gray brick walls need one");
		bool started = AnyStructurePlaced();
		// With the player near spawn, dispatch a builder no matter how few buddies
		// there are; while the player is away, only spare one once there are enough
		// (>= 6) that the rest still escort the player.
		if (!started && !PlayerNearSpawn() && FollowersOfMyPlayer() < MinBuddiesToDispatch)
			return Blocked($"player away from spawn and only {FollowersOfMyPlayer()} buddies (need {MinBuddiesToDispatch} to spare a builder)");
		if (StorageBase.BuilderId >= 0 && StorageBase.BuilderId != Bot.Id && BotWorldSystem.FindBot(StorageBase.BuilderId) is { IsAlive: true })
			return 0f;
		return Score;
	}

	static string lastBlockReason;
	static uint lastBlockLogAt;

	float Blocked(string reason)
	{
		if (BotDiagnostics.Enabled && (reason != lastBlockReason || Main.GameUpdateCount - lastBlockLogAt > 600))
		{
			lastBlockReason = reason;
			lastBlockLogAt = Main.GameUpdateCount;
			BotDiagnostics.LogWorld($"[StorageBuild] not starting: {reason}");
		}
		return 0f;
	}

	public override void Start()
	{
		base.Start();
		StorageBase.BuilderId = Bot.Id;
	}

	public override void Stop()
	{
		if (StorageBase.BuilderId == Bot.Id)
			StorageBase.BuilderId = -1;
		base.Stop();
	}

	public override void Tick()
	{
		// The builder is the sanctioned exception around spawn: it may dig (clearing
		// the footprint, sinking a stone shaft). It builds storey by storey standing
		// on what it has placed, so it never needs — and never leaves — scaffolding.
		Bot.Motor.DiggingAllowed = true;
		Bot.Motor.ExemptFromSpawnGuard = true;
		StorageBase.BuilderId = Bot.Id;
		if (StorageBase.NeedsExpansion())
			StorageBase.Expand();
		var op = FirstBuildable();
		if (BotDiagnostics.Enabled && Main.GameUpdateCount - lastTraceAt > 120)
		{
			lastTraceAt = Main.GameUpdateCount;
			var next = StorageBase.NextMissing();
			BotDiagnostics.Log(Bot, op != null
				? $"building {op.Value.Kind} at {op.Value.Tile}; bot={Bot.CenterTile} reach={ReachOp(op.Value)} occupiedType={(Main.tile[op.Value.Tile.X, op.Value.Tile.Y].HasTile ? Main.tile[op.Value.Tile.X, op.Value.Tile.Y].TileType : -1)}"
				: $"no buildable op; next missing {next?.Kind.ToString() ?? "none"} at {next?.Tile}. stone={Inventory.Count(Avatar, ItemID.StoneBlock)} greyBrick={Inventory.Count(Avatar, ItemID.GrayBrick)} greyWall={Inventory.Count(Avatar, ItemID.GrayBrickWall)} platforms={(Bot.Hands.HasPlatform ? "yes" : "no")} furnace={FindStation(TileID.Furnaces)} bench={FindStation(TileID.WorkBenches)} atFurnace={Avatar.adjTile[TileID.Furnaces]} atBench={Avatar.adjTile[TileID.WorkBenches]}");
		}
		if (op == null)
		{
			// Fetching stone must not litter the camp with rope/platform footholds.
			Bot.Motor.PlacementForbidden = true;
			GatherStone();
			return;
		}
		Build(op.Value);
	}

	const int MaxPlaceFailures = 90;
	static readonly System.Collections.Generic.Dictionary<Point, int> placeFailures = new();

	static bool GivenUp(BuildOp op) => placeFailures.TryGetValue(op.Tile, out int n) && n >= MaxPlaceFailures;

	BuildOp? FirstBuildable()
	{
		foreach (var op in StorageBase.Operations())
		{
			if (!StorageBase.IsSatisfied(op) && HasMaterialFor(op.Kind) && !GivenUp(op))
				return op;
		}
		return null;
	}

	bool HasMaterialFor(BuildOpKind kind) => kind switch
	{
		BuildOpKind.Block => BlockItem() != null,
		BuildOpKind.Wall => WallItem() != null,
		BuildOpKind.Platform => Bot.Hands.HasPlatform,
		BuildOpKind.Door => DoorItem() != null,
		BuildOpKind.Chest or BuildOpKind.FreeChest => ChestItem() != null,
		BuildOpKind.Sign or BuildOpKind.FreeSign => SignItem() != null,
		_ => false
	};

	Item BlockItem() => Carried(ItemID.GrayBrick) ?? Carried(ItemID.StoneBlock);
	Item WallItem() => Carried(ItemID.GrayBrickWall) ?? Carried(ItemID.StoneWall);
	Item ChestItem() => Carried(ItemID.Chest);
	Item SignItem() => Carried(ItemID.Sign);

	Item DoorItem() => Inventory.Items(Avatar)
		.Where(item => item.createTile == TileID.ClosedDoor)
		.OrderBy(item => RecipeIndexWood(item) ? 1 : 0)
		.FirstOrDefault();

	static bool RecipeIndexWood(Item item) => item.type is ItemID.WoodenDoor;

	Item Carried(int type) => Inventory.Items(Avatar).FirstOrDefault(item => item.type == type && item.stack > 0);

	// Dumps the 2-wide, 4-tall area from the op tile downward (furniture footprint +
	// the support row beneath) as tile types, '.' for empty, so a blocked placement
	// shows what is squatting there (e.g. leftover tiles from an earlier layout).
	static string Footprint(Point t)
	{
		var sb = new System.Text.StringBuilder();
		for (int dy = 0; dy <= 3; dy++)
		{
			for (int dx = 0; dx <= 1; dx++)
			{
				var tile = Main.tile[t.X + dx, t.Y + dy];
				sb.Append(tile.HasTile ? tile.TileType.ToString() : ".").Append(dx == 0 ? '/' : ' ');
			}
		}
		return sb.ToString();
	}

	bool ReachOp(BuildOp op) => op.Kind == BuildOpKind.Platform
		? Bot.Hands.CanReachPlatform(op.Tile)
		: ToolFor(op) is { } tool && Bot.Hands.CanReach(tool, op.Tile);

	Item ToolFor(BuildOp op) => op.Kind switch
	{
		BuildOpKind.Block => BlockItem(),
		BuildOpKind.Wall => WallItem(),
		BuildOpKind.Door => DoorItem(),
		BuildOpKind.Chest or BuildOpKind.FreeChest => ChestItem(),
		BuildOpKind.Sign or BuildOpKind.FreeSign => SignItem(),
		_ => null
	};

	// A tree (or stray dirt/stone) growing on the build site stops the piece going
	// down. Clear it first — chop trees near the base, dig loose natural tiles out.
	// Never dig furniture (chests, signs, doors...): those may hold items, so a spot
	// blocked by one is left for the give-up logic instead of being destroyed.
	bool ClearSpot(BuildOp op)
	{
		var tile = Main.tile[op.Tile.X, op.Tile.Y];
		if (!tile.HasTile || StorageBase.IsSatisfied(op))
			return false;
		if (TileQuery.IsChoppableTree(tile.TileType))
		{
			Bot.Hands.Chop(op.Tile);
			return true;
		}
		if (Main.tileFrameImportant[tile.TileType])
			return false;
		Bot.Hands.Dig(op.Tile);
		return true;
	}

	// Furniture needs the cells it actually occupies clear, so dig any natural tile
	// sharing them. Crucially this stays within the object's own footprint and never
	// touches the solid support row beneath it — digging that destroys the anchor
	// and loops forever (place floor → furniture clears the floor → replace floor …).
	bool ClearFootprint(BuildOp op)
	{
		int height = op.Kind switch
		{
			BuildOpKind.Door => 3,
			BuildOpKind.Chest or BuildOpKind.FreeChest or BuildOpKind.Sign or BuildOpKind.FreeSign => 2,
			_ => 0
		};
		if (height == 0)
			return false;
		int width = op.Kind == BuildOpKind.Door ? 1 : 2;
		for (int dx = 0; dx < width; dx++)
			for (int dy = 0; dy < height; dy++)
			{
				var cell = new Point(op.Tile.X + dx, op.Tile.Y + dy);
				var tile = Main.tile[cell.X, cell.Y];
				if (!tile.HasTile || Main.tileFrameImportant[tile.TileType])
					continue;
				if (TileQuery.IsChoppableTree(tile.TileType))
					Bot.Hands.Chop(cell);
				else
					Bot.Hands.Dig(cell);
				return true;
			}
		return false;
	}

	void Build(BuildOp op)
	{
		var world = op.Tile.ToWorldCoordinates(8f, 8f);
		Detail = $"building {op.Kind} at {op.Tile}";
		Item tool = ToolFor(op);
		if (op.Kind != BuildOpKind.Platform && (tool == null || !Bot.Hands.CanReach(tool, op.Tile))
			|| op.Kind == BuildOpKind.Platform && !Bot.Hands.CanReachPlatform(op.Tile))
		{
			Bot.Motor.MoveTo(world, 24f);
			// The base may sit across terrain the builder cannot simply walk to.
			if (Bot.Motor.HasNoRoute || Bot.Motor.IsStuck)
				Bot.Motor.TunnelTo(world, 24f);
			return;
		}
		if (!Bot.Hands.Ready)
			return;
		if (ClearSpot(op) || ClearFootprint(op))
			return;
		bool placed = op.Kind switch
		{
			BuildOpKind.Block => Bot.Hands.Place(tool, op.Tile),
			BuildOpKind.Wall => Bot.Hands.PlaceWall(tool, op.Tile),
			BuildOpKind.Platform => Bot.Hands.PlacePlatform(op.Tile),
			BuildOpKind.Door => Bot.Hands.Place(tool, op.Tile),
			BuildOpKind.Chest or BuildOpKind.FreeChest => Bot.Hands.Place(tool, op.Tile),
			BuildOpKind.Sign or BuildOpKind.FreeSign => Bot.Hands.Place(tool, op.Tile),
			_ => false
		};
		if (!placed)
		{
			// A piece that refuses to go down (an odd spot we cannot resolve) is
			// retried a while, then given up on so the rest of the base still builds.
			placeFailures[op.Tile] = (placeFailures.TryGetValue(op.Tile, out int fails) ? fails : 0) + 1;
			if (GivenUp(op))
				BotDiagnostics.Log(Bot, $"giving up on {op.Kind} at {op.Tile}; footprint 2x4 = {Footprint(op.Tile)}");
			return;
		}
		placeFailures.Remove(op.Tile);
		Sync(op.Tile);
		if (op.Kind is BuildOpKind.Sign or BuildOpKind.FreeSign)
			WriteSign(op);
	}

	void WriteSign(BuildOp op)
	{
		int id = StorageBase.FindSign(op.Tile.X, op.Tile.Y);
		if (id < 0)
			return;
		string text = op.Kind == BuildOpKind.FreeSign ? StorageBase.FreeSignText() : StorageBase.SignText(op.Category);
		Sign.TextSign(id, text);
		if (Main.netMode == NetmodeID.Server)
			NetMessage.SendData(MessageID.ReadSign, number: id, number2: 1f);
	}

	static void Sync(Point tile)
	{
		if (Main.netMode == NetmodeID.Server)
			NetMessage.SendTileSquare(-1, tile.X - 1, tile.Y - 1, 4);
	}

	// Out of materials: top up gray brick / walls / platforms by crafting from
	// stone when a station is in reach, otherwise go mine the nearest stone.
	const int GrayBrickReserve = 90;

	void GatherStone()
	{
		Detail = "fetching materials for the base";
		// Refresh station adjacency first — crafting checks avatar.adjTile, which is
		// only populated by this call (otherwise the builder can never craft).
		Avatar.AdjTiles();
		// Stone platforms are hand-crafted from gray brick; brick/walls need the
		// furnace/bench we may be standing at. Do whatever is possible right here.
		TryCraftAnyPlatform();
		if (TryCraftItem(ItemID.GrayBrick) || TryCraftItem(ItemID.GrayBrickWall))
			return;
		int stone = Inventory.Count(Avatar, ItemID.StoneBlock);
		int brick = Inventory.Count(Avatar, ItemID.GrayBrick);
		var next = StorageBase.NextMissing();
		// Everything is made of gray brick, which is smelted from stone at a furnace:
		// if we are short on brick but have stone, go stand at the furnace.
		if (brick < GrayBrickReserve && stone >= 2 && !Avatar.adjTile[TileID.Furnaces] && FindStation(TileID.Furnaces) is Point furnace)
		{
			Detail = "heading to the furnace";
			Bot.Motor.MoveTo(furnace.ToWorldCoordinates(8f, 8f), 24f);
			return;
		}
		// Walls need a work bench and we have the brick for them: go to the bench.
		if (next is { Kind: BuildOpKind.Wall } && brick > 0 && !Avatar.adjTile[TileID.WorkBenches] && FindStation(TileID.WorkBenches) is Point bench)
		{
			Detail = "heading to the work bench";
			Bot.Motor.MoveTo(bench.ToWorldCoordinates(8f, 8f), 24f);
			return;
		}
		if (stone >= StoneReserve)
			return;
		var excluded = new System.Collections.Generic.HashSet<Point>();
		var ore = BotWorldSystem.KnowledgeOf(Bot.Faction).NearestKnown(Bot.CenterTile, StoneTiles, excluded, 4000);
		var target = ore ?? StoneBelowBase();
		var pick = Bot.Hands.BestPickaxe;
		if (pick != null && Bot.Hands.CanReach(pick, target))
			Bot.Hands.Dig(target);
		else
			Bot.Motor.MoveTo(target.ToWorldCoordinates(8f, 8f), 24f);
	}

	// No stone is known yet: sink a shaft from under the base to the first stone in
	// the rock layer (the base build is the one dig allowed around the spawn camp).
	Point StoneBelowBase()
	{
		int x = StorageBase.InteriorLeft + StorageBase.InteriorWidth / 2;
		for (int y = StorageBase.FloorRow + 1; y < Main.maxTilesY - 10; y++)
		{
			if (Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.Stone)
				return new Point(x, y);
		}
		return new Point(x, System.Math.Min(Main.maxTilesY - 10, (int)Main.rockLayer + 2));
	}

	static readonly System.Collections.Generic.HashSet<int> StoneTiles = new() { TileID.Stone };

	bool TryCraftItem(int resultType)
	{
		if (Inventory.Count(Avatar, resultType) >= StoneReserve)
			return false;
		foreach (var recipe in Main.recipe)
		{
			if (recipe?.createItem == null || recipe.createItem.type != resultType)
				continue;
			if (Crafting.HasIngredients(Avatar, recipe) && Crafting.HasStations(Avatar, recipe))
				return Crafting.TryCraft(Avatar, recipe);
		}
		return false;
	}

	bool TryCraftAnyPlatform()
	{
		if (Bot.Hands.HasPlatform)
			return false;
		foreach (var recipe in Main.recipe)
		{
			var result = recipe?.createItem;
			if (result == null || result.createTile < 0 || !Main.tileSolidTop[result.createTile] || IsWoodRecipe(recipe))
				continue;
			if (Crafting.HasIngredients(Avatar, recipe) && Crafting.HasStations(Avatar, recipe))
				return Crafting.TryCraft(Avatar, recipe);
		}
		return false;
	}

	static bool IsWoodRecipe(Recipe recipe) =>
		recipe.requiredItem.Any(item => item.type == ItemID.Wood);

	bool PlayerNearSpawn()
	{
		var spawn = new Vector2(Main.spawnTileX * 16f, Main.spawnTileY * 16f);
		return Main.player.Any(player => player.active && Vector2.Distance(player.Center, spawn) < SpawnReachTiles * 16f);
	}

	bool AnyStructurePlaced()
	{
		foreach (var op in StorageBase.Operations())
		{
			if (op.Kind is BuildOpKind.Block or BuildOpKind.Wall && StorageBase.IsSatisfied(op))
				return true;
		}
		return false;
	}

	int FollowersOfMyPlayer() => BotWorldSystem.Bots.Count(other => other.FollowPlayer == Bot.FollowPlayer && other.FollowPlayer >= 0);
}
