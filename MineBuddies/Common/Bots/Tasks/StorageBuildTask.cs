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

// Builds and expands the shared storage base. When the player is at home (near the
// world spawn or the base), every free buddy may join the crew — each claims a
// different piece (StorageBase claims) so they build in parallel without colliding.
// While the player is away it falls back to a single builder, and only once there
// are enough buddies (>= 6) that the rest still escort the player. A furnace and work
// bench must be within reach; the crew mines stone when it runs out. The pieces are
// laid one at a time with the buddy's hands.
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
	// Beyond this (base centre → station) a station counts as a long trip, so the builder mines a
	// batch of stone before each furnace run instead of shuttling per brick. The batch is modest
	// (not the full StoneReserve) so a mine→craft→build cycle still completes promptly and the base
	// visibly grows, rather than every builder spending minutes mining before laying anything.
	const int FarStationTiles = 40;
	const int FarFurnaceStoneBatch = 24;

	// Players set their crafting stations near the world spawn, OR near the base anchor — which
	// can sit a long way from spawn (seen 95 tiles out). Scanning only around spawn missed a
	// furnace the player kept by the base, so the base could never make gray brick and never
	// built. Scan around both the spawn and the base centre and take whichever station is nearest
	// (cached per tile type). The base chain is: stone →(furnace) gray brick →(by hand) stone
	// platform / (work bench) gray brick wall.
	static readonly System.Collections.Generic.Dictionary<int, (Point? at, uint tick)> stationCache = new();

	static Point? FindStation(int tileType)
	{
		if (stationCache.TryGetValue(tileType, out var cached) && Main.GameUpdateCount - cached.tick < 120)
			return cached.at;
		// Prefer the station NEAREST THE BASE (that's where the builder works), scanning around the
		// base first and only falling back to spawn if there is none by the base — so a furnace the
		// player keeps right by the base wins over a farther one near spawn, and it re-scans often
		// enough (every 120 ticks) to follow a furnace the player moves.
		var baseCenter = StorageBase.Center.ToTileCoordinates();
		Point? found = ScanForStation(tileType, baseCenter.X, baseCenter.Y)
			?? ScanForStation(tileType, Main.spawnTileX, Main.spawnTileY);
		stationCache[tileType] = (found, Main.GameUpdateCount);
		return found;
	}

	// A plain Furnace and all its upgrades craft the same furnace recipes (gray brick from
	// stone), so any of them counts when looking for "the furnace". A world past the early game
	// usually has a Hellforge or an Adamantite/Titanium Forge instead of a basic Furnace, and
	// matching only TileID.Furnaces left the base unable to find a furnace and never building.
	static readonly System.Collections.Generic.HashSet<int> FurnaceTiles = new()
	{
		TileID.Furnaces, TileID.Hellforge, TileID.AdamantiteForge, TileID.LihzahrdFurnace
	};

	static bool Matches(int tileType, ushort found) =>
		tileType == TileID.Furnaces ? FurnaceTiles.Contains(found) : found == tileType;

	static Point? ScanForStation(int tileType, int cx, int cy)
	{
		Point? found = null;
		int best = int.MaxValue;
		for (int x = cx - StationScanRadius; x <= cx + StationScanRadius; x++)
			for (int y = cy - StationScanRadius; y <= cy + StationScanRadius; y++)
			{
				if (!WorldGen.InWorld(x, y, 10))
					continue;
				var tile = Main.tile[x, y];
				if (!tile.HasTile || !Matches(tileType, tile.TileType))
					continue;
				int distance = (x - cx) * (x - cx) + (y - cy) * (y - cy);
				if (distance < best)
				{
					best = distance;
					found = new Point(x, y);
				}
			}
		return found;
	}
	const int StoneReserve = 80;
	const uint BuilderStallTicks = 60 * 60; // no craft/placement for ~60s → the builder is stuck, yield
	const uint BuilderYieldTicks = 45 * 60; // ~45s doing other things before retrying as a builder
	static readonly System.Collections.Generic.Dictionary<int, uint> buildYieldUntil = new();
	static readonly System.Collections.Generic.Dictionary<int, uint> lastProducedAt = new();

	// Record a genuinely productive build action (crafted material or placed a piece). Mining stone
	// alone is NOT productive — a builder that only ever mines but can never craft (because it can't
	// reach the furnace) is exactly the stuck case we want to catch.
	void RecordBuildProgress() => lastProducedAt[Bot.Id] = Main.GameUpdateCount;

	// The builder has crafted/placed nothing for a long time → it can't advance (e.g. it can't
	// reach the furnace/bench to craft), so yield instead of standing frozen on the job.
	bool BuilderIsStuck() =>
		Main.GameUpdateCount - lastProducedAt.GetValueOrDefault(Bot.Id, Main.GameUpdateCount) > BuilderStallTicks;

	public override float Evaluate()
	{
		if (Bot.Npc == null)
			return 0f;
		StorageDebug();
		if (StorageBase.IsComplete() && !StorageBase.NeedsExpansion())
			return 0f;
		if (FindStation(TileID.Furnaces) == null)
			return Blocked($"no furnace (or forge) within {StationScanRadius} tiles of spawn or base — gray brick needs one");
		if (FindStation(TileID.WorkBenches) == null)
			return Blocked($"no work bench within {StationScanRadius} tiles of spawn or base — gray brick walls need one");
		// Don't let the crew stand frozen on a build it can't advance. If this builder makes no
		// headway for a while — e.g. it can't actually reach the furnace/bench to craft (a station
		// walled off or far across terrain), so it just shuttles with stone it can never turn into
		// brick — it yields for a cooldown so the bots go do other useful things, then retries. If
		// any builder IS placing pieces, the shared op count keeps rising, so productive crews never
		// yield. (A furnace + work bench reachable by the base is the real fix for such a layout.)
		if (Main.GameUpdateCount < buildYieldUntil.GetValueOrDefault(Bot.Id))
			return 0f;
		if (BuilderIsStuck())
		{
			buildYieldUntil[Bot.Id] = Main.GameUpdateCount + BuilderYieldTicks;
			lastProducedAt[Bot.Id] = Main.GameUpdateCount; // reset the clock for the next attempt
			return Blocked("builder made no headway (cannot reach a station to craft?) — yielding so the crew isn't frozen");
		}
		// Grow the shelves here, not only in Tick: when the base is complete but packed full there is
		// no claimable work, so Evaluate would score 0, the Tick would never run, and Expand() would
		// never fire — the base could never grow and chests stayed jammed. Adding the new shelves up
		// front creates the work that lets a builder engage.
		if (StorageBase.NeedsExpansion() && !HasClaimableWork())
			StorageBase.Expand();
		// When the player is at home (near spawn or the base), every free buddy may
		// join the build crew — they claim different pieces so they never collide.
		// While the player is away, keep it to a single builder, and only spare one
		// once there are enough buddies (>= 6) that the rest still escort the player.
		if (!StorageBase.PlayerAtHome())
		{
			if (!AnyStructurePlaced() && FollowersOfMyPlayer() < MinBuddiesToDispatch)
				return Blocked($"player away from home and only {FollowersOfMyPlayer()} buddies (need {MinBuddiesToDispatch} to spare a builder)");
			if (StorageBase.Builders.Any(id => id != Bot.Id && BotWorldSystem.FindBot(id) is { IsAlive: true }))
				return 0f;
		}
		// Only dispatch a builder if there is still a piece this bot could claim — this
		// caps the crew at the amount of available work (idle bots do other things).
		if (!HasClaimableWork())
			return 0f;
		return Score;
	}

	uint lastStorageLog;
	uint lastStationTrace;

	// Periodic per-buddy snapshot (only when DebugLogging is on) of why the base is / isn't building:
	// every gate Evaluate checks, so a base that "won't build at all" is explained in the log. Turn on
	// Mine Buddies > DebugLogging and read tModLoader's client.log (single-player) / server.log.
	void StorageDebug()
	{
		if (!BotDiagnostics.Enabled || Main.GameUpdateCount - lastStorageLog < 120)
			return;
		lastStorageLog = Main.GameUpdateCount;
		var next = StorageBase.Operations().FirstOrDefault(op => !StorageBase.IsSatisfied(op) && !GivenUp(op));
		// Tally the still-unbuilt SHELL pieces (block/wall/platform) and WHY each is skipped, so we can
		// see whether the shell is truly finished or has pieces being passed over (e.g. an outer-wall
		// block that can't be supported yet, or one we gave up on) — that decides if brick is needed.
		int shellLeft = 0, givenUp = 0, deferred = 0, noMat = 0, claimedOther = 0, buildableNow = 0;
		Point firstShell = default;
		foreach (var op in StorageBase.Operations())
		{
			if (op.Kind is not (BuildOpKind.Block or BuildOpKind.Wall or BuildOpKind.Platform) || StorageBase.IsSatisfied(op))
				continue;
			shellLeft++;
			if (shellLeft == 1) firstShell = op.Tile;
			if (GivenUp(op)) givenUp++;
			else if (WallDeferred(op)) deferred++;
			else if (StorageBase.ClaimedByOther(op.Tile, Bot.Id)) claimedOther++;
			else if (!HasMaterialFor(op.Kind)) noMat++;
			else buildableNow++;
		}
		BotDiagnostics.Log(Bot, $"BUILD-SHELL unbuiltShell={shellLeft} firstShell={firstShell} givenUp={givenUp} deferred={deferred} claimedByOther={claimedOther} lackMaterial={noMat} buildableNow={buildableNow} firstShellKind={FirstShellKind()}");
		string builders = string.Join(",", StorageBase.Builders);
		BotDiagnostics.Log(Bot, $"BUILD complete={StorageBase.IsComplete()} needExpand={StorageBase.NeedsExpansion()} " +
			$"furnace={FindStation(TileID.Furnaces)} bench={FindStation(TileID.WorkBenches)} playerHome={StorageBase.PlayerAtHome()} " +
			$"squadActive={Systems.SquadDirectives.Active} yieldUntil={buildYieldUntil.GetValueOrDefault(Bot.Id)} now={Main.GameUpdateCount} " +
			$"stuck={BuilderIsStuck()} claimable={HasClaimableWork()} builders=[{builders}] nextMissing={next.Kind}@{next.Tile} " +
			$"stone={Inventory.Count(Avatar, ItemID.StoneBlock)} brick={Inventory.Count(Avatar, ItemID.GrayBrick)} wall={Inventory.Count(Avatar, ItemID.GrayBrickWall)} running={Bot.Brain.Current?.NameKey} at={Bot.CenterTile}");
	}

	// A piece still open to this bot: unbuilt, not given up, not claimed by another
	// builder, and either craftable from stone or already in hand (so doors the player
	// must supply, and spots we've abandoned, don't keep a builder on the roster).
	bool HasClaimableWork()
	{
		foreach (var op in StorageBase.Operations())
		{
			if (StorageBase.IsSatisfied(op) || GivenUp(op) || WallDeferred(op) || StorageBase.ClaimedByOther(op.Tile, Bot.Id))
				continue;
			if (BotCanCraft(op.Kind) || HasMaterialFor(op.Kind))
				return true;
		}
		return false;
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

	Point? heldClaim;

	public override void Start()
	{
		base.Start();
		StorageBase.JoinBuild(Bot.Id);
		// Grace: give this builder the full stall window to produce its first piece (mine a batch,
		// reach the station, craft) before the stuck-check can fire.
		lastProducedAt[Bot.Id] = Main.GameUpdateCount;
	}

	public override void Stop()
	{
		heldClaim = null;
		StorageBase.LeaveBuild(Bot.Id);
		base.Stop();
	}

	// Hold a claim on exactly the piece this bot is working, releasing any earlier one,
	// so peers skip it; dropped when the bot is off fetching material instead.
	void HoldClaim(Point tile)
	{
		if (heldClaim is { } prev && prev != tile)
			StorageBase.ReleaseOp(prev, Bot.Id);
		StorageBase.ClaimOp(tile, Bot.Id);
		heldClaim = tile;
	}

	void DropClaim()
	{
		if (heldClaim is { } tile)
			StorageBase.ReleaseOp(tile, Bot.Id);
		heldClaim = null;
	}

	public override void Tick()
	{
		// The builder is the sanctioned exception around spawn: it may dig (clearing the footprint,
		// sinking a stone shaft) and scaffold. Scaffolding on the surface matters for reaching a
		// furnace/bench the player left out in the field across a dip or step — without it the builder
		// walked to the edge of the dip and bounced there forever, never crafting, so the base stalled.
		// (Placement is still separately forbidden while fetching stone, so it won't litter the camp.)
		Bot.Motor.DiggingAllowed = true;
		Bot.Motor.ScaffoldingAllowed = true;
		Bot.Motor.ExemptFromSpawnGuard = true;
		StorageBase.JoinBuild(Bot.Id);
		if (StorageBase.NeedsExpansion())
			StorageBase.Expand();
		var op = FirstBuildable();
		// The shell (blocks/walls/platforms — all craftable from stone) must rise in
		// strict order so the builder always stands on what it placed. If the first
		// still-missing shell piece only lacks material, do NOT skip ahead to a higher
		// piece we happen to carry material for: that builds the roof before the
		// ground-floor walls and strands the builder out of reach. Divert to crafting
		// its material instead (GatherStone makes brick/wall/platform).
		if (op != null && ShellMaterialShort())
			op = null;
		// Claim the exact piece we will lay so other builders skip it; let it go while
		// we are off fetching material instead.
		if (op is { } claimed)
			HoldClaim(claimed.Tile);
		else
			DropClaim();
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

	// A wall whose cell is still empty and has nothing adjacent to back it is deferred,
	// not attempted: it becomes buildable once the row below (or a neighbour) is up, so
	// the shell's walls fill in bottom-to-top and none is ever placed in mid-air. A cell
	// that already holds a wall (to be converted in place) is always actionable.
	static bool WallDeferred(BuildOp op) =>
		op.Kind == BuildOpKind.Wall
		&& Main.tile[op.Tile.X, op.Tile.Y].WallType == WallID.None
		&& !BotHands.WallSupported(op.Tile);

	BuildOp? FirstBuildable()
	{
		foreach (var op in StorageBase.Operations())
		{
			if (!StorageBase.IsSatisfied(op) && HasMaterialFor(op.Kind) && !GivenUp(op) && !WallDeferred(op) && !StorageBase.ClaimedByOther(op.Tile, Bot.Id))
				return op;
		}
		return null;
	}

	// Blocks, walls and platforms are all smelted/crafted from stone, so the builder
	// can always make more; chests, signs and doors are wood furniture the player must
	// supply (buddies never craft with wood).
	static bool BotCanCraft(BuildOpKind kind) =>
		kind is BuildOpKind.Block or BuildOpKind.Wall or BuildOpKind.Platform;

	// True when the first still-needed shell piece (in plan order, skipping only
	// unbuildable furniture the bot can't craft) is one we lack material for — meaning
	// we should go craft/fetch rather than skip ahead and build higher out of order.
	bool ShellMaterialShort()
	{
		foreach (var op in StorageBase.Operations())
		{
			if (StorageBase.IsSatisfied(op) || GivenUp(op) || WallDeferred(op) || StorageBase.ClaimedByOther(op.Tile, Bot.Id))
				continue;
			if (!BotCanCraft(op.Kind))
				continue; // furniture: fill it opportunistically, don't let it gate the shell
			return !HasMaterialFor(op.Kind);
		}
		return false;
	}

	bool HasMaterialFor(BuildOpKind kind) => kind switch
	{
		BuildOpKind.Block => BlockItem() != null,
		BuildOpKind.Wall => WallItem() != null,
		BuildOpKind.Platform => Bot.Hands.HasPlatform,
		// Buddies do not craft doors, but they will hang one the player has supplied (drop
		// doors in the donation chest and a buddy carrying one fits it into the doorway).
		// They still never close or mine a door — only place it (see door-handling).
		BuildOpKind.Door => DoorItem() != null,
		BuildOpKind.Chest or BuildOpKind.FreeChest => ChestItem() != null,
		BuildOpKind.Sign or BuildOpKind.FreeSign => SignItem() != null,
		_ => false
	};

	// The base is built from gray brick and gray brick wall only — no stone fallback,
	// so the shell is never left as stone (the builder crafts brick from stone instead).
	Item BlockItem() => Carried(ItemID.GrayBrick);
	Item WallItem() => Carried(ItemID.GrayBrickWall);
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
		// A torch, a loose platform, or a decorative plant (a Sunflower or the like growing on the
		// base's grass) squatting a block/platform spot keeps the piece from going down — dig that
		// clutter out. Plants hold no items, so they are safe to clear; other framed tiles
		// (containers, the frame itself) are left for the give-up logic, never destroyed.
		bool clutter = tile.TileType is TileID.Torches or TileID.Platforms || IsClearablePlant(tile.TileType);
		if (Main.tileFrameImportant[tile.TileType] && !clutter)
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
				if (!tile.HasTile)
					continue;
				// Clutter standing in a chest/sign/door's own cells keeps it from going
				// down: besides natural blocks, clear a torch, a platform, or a sign that
				// the lighting or an earlier (mispositioned) layout left there — e.g. the
				// legacy free sign sitting in the donation chest's column, which blocked the
				// chest from ever going down. Interior chests never overlap a category sign,
				// so this only clears a stray one; containers and the frame are left alone.
				bool clutter = tile.TileType is TileID.Torches or TileID.Platforms or TileID.Signs || IsClearablePlant(tile.TileType);
				if (Main.tileFrameImportant[tile.TileType] && !clutter)
					continue;
				if (TileQuery.IsChoppableTree(tile.TileType))
					Bot.Hands.Chop(cell);
				else
					Bot.Hands.Dig(cell);
				return true;
			}
		return false;
	}

	// Decorative plants that grow on the base's grass — a Sunflower, flowers, herbs, mushrooms —
	// block a build spot but hold no items, so the builder digs them out instead of giving up on
	// the piece. (A Sunflower on the floor row had stalled the build.)
	static bool IsClearablePlant(int type) => type is
		TileID.Sunflower or TileID.Plants or TileID.Plants2 or TileID.JunglePlants or TileID.JunglePlants2
		or TileID.MushroomPlants or TileID.Seaweed or TileID.ImmatureHerbs or TileID.MatureHerbs or TileID.BloomingHerbs;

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
		// A frame tile that is already a solid block of the wrong kind (stone, dirt, a
		// leftover) is converted in place rather than dug out — the tile stays solid the
		// whole time, so a door or chest resting on it is never dropped. First level any
		// half block or slope (so furniture can sit flat on it), then swap the type to
		// gray brick with the block-swap tool.
		if (op.Kind == BuildOpKind.Block)
		{
			var here = Main.tile[op.Tile.X, op.Tile.Y];
			if (here.HasTile && Main.tileSolid[here.TileType] && !Main.tileSolidTop[here.TileType])
			{
				if (here.IsHalfBlock || here.Slope != Terraria.ID.SlopeType.Solid)
				{
					here.IsHalfBlock = false;
					here.Slope = Terraria.ID.SlopeType.Solid;
					WorldGen.SquareTileFrame(op.Tile.X, op.Tile.Y);
					Sync(op.Tile);
					return;
				}
				if (here.TileType != TileID.GrayBrick)
				{
					// The swap also swings the pickaxe, whose reach can fall short of the
					// block's placement reach that let us start building here. If the
					// pickaxe cannot reach yet, step right up to the tile (no failure
					// counted) so the swing lands instead of freezing just out of range.
					var pickaxe = Bot.Hands.BestPickaxe;
					if (pickaxe != null && !Bot.Hands.CanReach(pickaxe, op.Tile))
					{
						Bot.Motor.MoveTo(world, 8f);
						return;
					}
					var swap = Bot.Hands.ReplaceBlock(tool, op.Tile);
					if (swap == ToolResult.Working)
					{
						if (StorageBase.IsSatisfied(op))
						{
							placeFailures.Remove(op.Tile);
							RecordBuildProgress();
							Sync(op.Tile);
						}
						return;
					}
					if (swap == ToolResult.OutOfReach)
						{
							Bot.Motor.MoveTo(world, 8f);
							return;
						}
						// The swap tool refuses this tile (rare). Never dig it out — something
					// may rest on it — just give it up after a while so the base completes.
					placeFailures[op.Tile] = (placeFailures.TryGetValue(op.Tile, out int fails) ? fails : 0) + 1;
					return;
				}
			}
		}
		if (ClearSpot(op) || ClearFootprint(op))
			return;
		// The base shell takes priority over the keep-ropes-clear rule, so its pieces may
		// go next to a rope.
		BotHands.AllowRopeAdjacent = true;
		bool placed;
		try
		{
			placed = op.Kind switch
			{
				BuildOpKind.Block => Bot.Hands.Place(tool, op.Tile),
				BuildOpKind.Wall => ConvertOrPlaceWall(tool, op.Tile),
				BuildOpKind.Platform => Bot.Hands.PlacePlatform(op.Tile),
				BuildOpKind.Door => Bot.Hands.Place(tool, PlacementTile(op)),
				BuildOpKind.Chest or BuildOpKind.FreeChest => Bot.Hands.Place(tool, PlacementTile(op)),
				BuildOpKind.Sign or BuildOpKind.FreeSign => Bot.Hands.Place(tool, PlacementTile(op)),
				_ => false
			};
		}
		finally
		{
			BotHands.AllowRopeAdjacent = false;
		}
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
		RecordBuildProgress();
		Sync(op.Tile);
		if (op.Kind is BuildOpKind.Sign or BuildOpKind.FreeSign)
			WriteSign(op);
	}

	// A multi-tile object (chest, sign, door) is placed at its TileObjectData origin,
	// not its visual top-left. Chests anchor on their bottom row, so a chest whose
	// top-left the plan records at (x, y) must be placed at (x, y+1); signs anchor
	// differently. Shifting by the object's own Origin lands every piece exactly where
	// the plan intends — without it, TileObject.CanPlace rejects the spot (off by a row).
	Point PlacementTile(BuildOp op)
	{
		var tool = ToolFor(op);
		var data = tool is { createTile: >= 0 } ? Terraria.ObjectData.TileObjectData.GetTileData(tool.createTile, tool.placeStyle) : null;
		return data == null ? op.Tile : new Point(op.Tile.X + data.Origin.X, op.Tile.Y + data.Origin.Y);
	}

	// A wall cell that already holds a wall of the wrong kind (the base's old stone
	// wall) is swapped in place; an empty cell just gets the wall placed. Plain
	// PlaceWall never overwrites an existing wall, so without this the shell stays
	// stone-walled forever.
	bool ConvertOrPlaceWall(Item wall, Point tile)
	{
		if (wall == null)
			return false;
		var here = Main.tile[tile.X, tile.Y];
		if (here.WallType != WallID.None && here.WallType != wall.createWall)
			return Bot.Hands.ReplaceWall(wall, tile);
		return Bot.Hands.PlaceWall(wall, tile);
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

	// Out of placeable material for the next shell piece: make what that piece needs,
	// in bulk, at the right station. The chain (all from mined stone):
	//   2 Stone Block →(furnace) 1 Gray Brick;  1 Gray Brick →(bench) 4 Gray Brick Wall;
	//   1 Gray Brick → 1 Stone Platform (by hand).
	// Blocks use raw Stone Block directly, so only walls/platforms need brick.
	const int GrayBrickReserve = 120;
	const int WallReserve = 80;
	const int PlatformReserve = 40;

	// Pull a finished building item straight from the base's shelves when it holds some. Returns true
	// when it handled the fetch (withdrew, or is travelling to the chest), so the caller stops here
	// instead of falling through to mining stone / a furnace trip.
	bool WithdrawStored(int itemType, int amount)
	{
		if (amount <= 0 || BaseStorage.ChestWith(Bot.Faction, itemType, Bot.Center) is not Terraria.Chest chest)
			return false;
		Detail = "fetching stored material";
		var chestTile = BaseStorage.TileOf(chest);
		if (Bot.Hands.CanReach(null, chestTile))
			BaseStorage.Withdraw(Avatar, chest, itemType, amount);
		else
		{
			Bot.Motor.PlacementForbidden = false;
			TravelOrTunnel(chestTile.ToWorldCoordinates(16f, 16f), 24f);
		}
		return true;
	}

	void GatherStone()
	{
		Detail = "fetching materials for the base";
		// Refresh station adjacency first — crafting checks avatar.adjTile, which is
		// only populated by this call (otherwise the builder can never craft).
		Avatar.AdjTiles();
		bool atFurnace = Avatar.adjTile[TileID.Furnaces];
		bool atBench = Avatar.adjTile[TileID.WorkBenches];
		int stone = Inventory.Count(Avatar, ItemID.StoneBlock);
		int brick = Inventory.Count(Avatar, ItemID.GrayBrick);
		// What is the first shell piece we still owe? That decides what to craft.
		var shell = FirstShellKind();
		bool needsBrick = shell is BuildOpKind.Block or BuildOpKind.Wall or BuildOpKind.Platform;

		// Finish the piece's own material first if we are standing at the station for
		// it (bulk, so a single furnace/bench visit stocks many at once).
		if (shell == BuildOpKind.Wall && atBench && brick > 0 && CraftRepeat(ItemID.GrayBrickWall, WallReserve))
			return;
		if (shell == BuildOpKind.Platform && brick > 0 && CraftRepeat(ItemID.StonePlatform, PlatformReserve))
			return;
		// Keep gray brick stocked for walls/platforms while at the furnace.
		if (needsBrick && brick < GrayBrickReserve && stone >= 2 && atFurnace && CraftRepeat(ItemID.GrayBrick, GrayBrickReserve))
			return;
		// Use the base's OWN stored building material first. The base often already holds thousands of
		// finished gray brick / brick wall (the player stocks it, or earlier crafting banked it) --
		// withdrawing that is instant and needs no stone, no furnace, no bench. Without this the builder
		// only knew how to mine stone and smelt new brick, so a base sitting on 7000+ stored bricks
		// stalled with the builder forever hunting for stone it did not need. Gray brick covers blocks
		// (placed directly), platforms (crafted from brick, no station) and walls (crafted at the bench);
		// withdraw the finished brick wall too so walls need no bench trip.
		int wall = Inventory.Count(Avatar, ItemID.GrayBrickWall);
		if (needsBrick && brick < GrayBrickReserve && WithdrawStored(ItemID.GrayBrick, GrayBrickReserve - brick))
			return;
		if (shell == BuildOpKind.Wall && wall < WallReserve && WithdrawStored(ItemID.GrayBrickWall, WallReserve - wall))
			return;

		// Not at the station the next step needs: walk to it. Brick (furnace) comes
		// before walls (bench), so a wall with no brick yet heads to the furnace.
		// When the furnace sits a long way from the base (the player keeps it by spawn while the
		// base is far off), don't make the round trip for just 2 stone / 1 brick — that had the
		// whole build crew shuttling ~70 tiles per brick and looking frozen. Mine a full batch
		// first so one trip bulk-crafts many bricks; a nearby furnace still goes at the first 2.
		if (needsBrick && brick < GrayBrickReserve && !atFurnace && FindStation(TileID.Furnaces) is Point furnace)
		{
			int tripStone = Vector2.Distance(furnace.ToWorldCoordinates(), StorageBase.Center) > FarStationTiles * 16f ? FarFurnaceStoneBatch : 2;
			if (stone >= tripStone)
			{
				Detail = "heading to the furnace";
				if (BotDiagnostics.Enabled && Main.GameUpdateCount - lastStationTrace > 120)
				{
					lastStationTrace = Main.GameUpdateCount;
					BotDiagnostics.Log(Bot, $"FURNACE-REACH heading to furnace={furnace} atFurnace={atFurnace} stone={stone} brick={brick} motor={Bot.Motor.Describe()}{TerrainDump.Around(Bot.CenterTile, 16, 7)}");
				}
				// Tunnel AND scaffold, not just walk: once the base has walls up but no door yet
				// (buddies never hang doors — the player supplies them), a builder can be fenced off
				// from the furnace and then never crafts brick, so the base stalls at the first storey.
				// The builder is the sanctioned digger around the base, so it carves/bridges its way out
				// to the station — placement is re-allowed here (overriding the stone-fetch ban) so the
				// tunnel can climb and cross gaps instead of dead-ending at a wall it can't scale.
				Bot.Motor.PlacementForbidden = false;
				TravelOrTunnel(furnace.ToWorldCoordinates(8f, 8f), 24f);
				return;
			}
		}
		if (shell == BuildOpKind.Wall && brick > 0 && !atBench && FindStation(TileID.WorkBenches) is Point bench)
		{
			Detail = "heading to the work bench";
			Bot.Motor.PlacementForbidden = false;
			TravelOrTunnel(bench.ToWorldCoordinates(8f, 8f), 24f);
			return;
		}

		// Enough stone already (and brick, if this step needs it): nothing more to fetch.
		if (stone >= StoneReserve && (!needsBrick || brick >= GrayBrickReserve))
			return;
		// Use donated / stored stone first. The player may have stocked plenty of stone in the base
		// (they often donate it for exactly this), and the base chests are reachable from inside the
		// base — so withdrawing beats sinking a deep shaft to the rock layer, which the builder cannot
		// climb back out of (that trapped it underground and stalled the base at the first storey).
		if (BaseStorage.ChestWith(Bot.Faction, ItemID.StoneBlock, Bot.Center) is Terraria.Chest stoneChest)
		{
			var chestTile = BaseStorage.TileOf(stoneChest);
			if (Bot.Hands.CanReach(null, chestTile))
				BaseStorage.Withdraw(Avatar, stoneChest, ItemID.StoneBlock, StoneReserve - stone);
			else
				TravelOrTunnel(chestTile.ToWorldCoordinates(16f, 16f), 24f);
			return;
		}
		var excluded = new System.Collections.Generic.HashSet<Point>();
		var ore = BotWorldSystem.KnowledgeOf(Bot.Faction).NearestKnown(Bot.CenterTile, StoneTiles, excluded, 4000);
		// Only sink the under-base stone shaft to BOOTSTRAP a brand-new base with no stored stone and no
		// known ore anywhere. Once the base has any structure, never head down a deep shaft: the builder
		// can't climb back out and ends up stranded far underground (seen 78 tiles down with 9000 stone
		// sitting in the chests). Better to make no headway and let the stall-yield hand it other work.
		var target = ore ?? (AnyStructurePlaced() ? (Point?)null : StoneBelowBase());
		if (target is not Point dig)
			return;
		var pick = Bot.Hands.BestPickaxe;
		if (pick != null && Bot.Hands.CanReach(pick, dig))
			Bot.Hands.Dig(dig);
		else if (dig.Y <= StorageBase.FloorRow + 8)
			// Walk toward nearby surface stone, but never toward a deep target (that drops the builder
			// into an inescapable shaft). A deep-only option falls through to no movement, so the
			// stall-yield frees the builder instead of stranding it underground.
			Bot.Motor.MoveTo(dig.ToWorldCoordinates(8f, 8f), 24f);
	}

	// Kind of the first shell piece (Block/Wall/Platform) still missing, skipping
	// satisfied ops, given-up ops and furniture the bot cannot craft.
	BuildOpKind? FirstShellKind()
	{
		foreach (var op in StorageBase.Operations())
		{
			if (StorageBase.IsSatisfied(op) || GivenUp(op) || WallDeferred(op) || !BotCanCraft(op.Kind) || StorageBase.ClaimedByOther(op.Tile, Bot.Id))
				continue;
			return op.Kind;
		}
		return null;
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

	// Craft the result up to `reserve` in one visit (bulk), stopping as soon as a
	// craft can no longer run (out of ingredients, or station adjacency lost). Returns
	// true if at least one was crafted, so the caller spends the tick here.
	bool CraftRepeat(int resultType, int reserve)
	{
		bool any = false;
		for (int i = 0; i < reserve && Inventory.Count(Avatar, resultType) < reserve; i++)
		{
			if (!TryCraftOnce(resultType))
				break;
			any = true;
		}
		if (any)
		{
			Detail = $"crafting {resultType switch { ItemID.GrayBrick => "gray brick", ItemID.GrayBrickWall => "wall", ItemID.StonePlatform => "platform", _ => "materials" }}";
			RecordBuildProgress();
		}
		return any;
	}

	bool TryCraftOnce(int resultType)
	{
		foreach (var recipe in Main.recipe)
		{
			if (recipe?.createItem == null || recipe.createItem.type != resultType)
				continue;
			// Don't cannibalise finished pieces back into raw stock (e.g. gray brick has
			// a recipe from stone platforms and from brick walls — only make it from
			// stone blocks, so stocking brick never undoes a wall or platform).
			if (resultType == ItemID.GrayBrick && !recipe.requiredItem.Any(i => i.type == ItemID.StoneBlock))
				continue;
			if (Crafting.HasIngredients(Avatar, recipe) && Crafting.HasStations(Avatar, recipe))
				return Crafting.TryCraft(Avatar, recipe);
		}
		return false;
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
