using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using MineBuddies.Common.Bots;
using MineBuddies.Common.Bots.Tasks;
using MineBuddies.Common.Building;
using MineBuddies.Common.Planning;

namespace MineBuddies.Common.Systems;

// A functional bench, the behavioural counterpart to the NavigationBench. Where the nav
// bench drives one buddy around pathfinding courses, this one sets up a situation around
// the shared base (a full bag, a stuffed donation chest, a packed storage, a buddy that
// wants a Life Crystal, a squad job with or without the material in hand), lets the real
// buddy AI run, and checks the outcome. Each case clears buddy state and hands out just
// the items/equipment it needs, so the cases don't bleed into one another. Runs only on a
// headless server under AUTOTERRA_SCENARIO=func; prints "func bench done: X/Y passed".
public sealed class FunctionBench : ModSystem
{
	static bool Active => HeadlessTestMode.Scenario == "func";

	const int SettleTicks = 30;
	static readonly bool Trace = Environment.GetEnvironmentVariable("AUTOTERRA_FUNC_TRACE") == "1";

	readonly record struct Verdict(bool Pass, string Detail);

	sealed class Case
	{
		public string Name;
		public Action Setup;
		public Func<uint, Verdict?> Probe; // null = keep waiting until Timeout (then FAIL)
		public int TimeoutTicks = 30 * 60;
		// Crew sizes to run this case at (each is a separate run, named "Case[n]"). null = one run with
		// the whole spawned crew. Crew-sensitive cases set this so a bug that only shows with several
		// buddies (e.g. a squad job) is caught. Only the first n buddies are freed; the rest are parked.
		public int[] BotCounts;
	}

	// When set, Crew is capped to the first n alive buddies for the active case run; the rest stay held
	// (StillTask) so they don't take part. null = the whole alive crew.
	static int? activeCrewSize;

	readonly record struct Run(Case Bench, int? CrewSize)
	{
		public string Name => CrewSize is int n ? $"{Bench.Name}[{n}]" : Bench.Name;
	}

	Run[] runs;
	int caseIndex = -1;
	uint caseStartedAt;
	readonly List<string> results = new();

	static IEnumerable<Bot> Crew
	{
		get
		{
			var alive = BotWorldSystem.Bots.Where(bot => bot.IsAlive);
			return activeCrewSize is int n ? alive.Take(n) : alive;
		}
	}
	static Bot Worker => Crew.FirstOrDefault();

	public override void OnWorldUnload()
	{
		caseIndex = -1;
		runs = null;
		activeCrewSize = null;
		results.Clear();
	}

	static bool Selected(Case bench)
	{
		string filter = Environment.GetEnvironmentVariable("AUTOTERRA_FUNC_FILTER");
		return string.IsNullOrEmpty(filter) || filter.Split(',').Any(name => bench.Name.StartsWith(name));
	}

	public override void PostUpdateWorld()
	{
		if (!Active || !BotWorldSystem.IsRunning)
			return;
		if (Worker == null)
			return;
		runs ??= BuildRuns();
		if (caseIndex >= runs.Length)
			return;
		if (caseIndex < 0)
		{
			HoldEveryone();
			StartCase(0);
			return;
		}
		uint elapsed = Main.GameUpdateCount - caseStartedAt;
		if (elapsed < SettleTicks)
			return;
		var run = runs[caseIndex];
		var bench = run.Bench;
		Verdict? verdict = bench.Probe(elapsed - SettleTicks);
		if (verdict == null && elapsed - SettleTicks < (uint)bench.TimeoutTicks)
		{
			if (Trace && (elapsed - SettleTicks) % 120 == 0)
				foreach (var bot in BotWorldSystem.Bots.Where(b => b.Brain.Override == null))
					BotDiagnostics.LogWorld($"func trace {run.Name} t={elapsed - SettleTicks} {bot.Name}: task={bot.Brain.Current?.NameKey ?? "null"} detail='{bot.Brain.Current?.Detail}' at {bot.CenterTile} used={Inventory.UsedSlots(bot.Avatar)} {bot.Motor.Describe()}");
			return;
		}
		var decided = verdict ?? new Verdict(false, "timed out");
		results.Add($"{run.Name}: {(decided.Pass ? "PASS" : "FAIL")}");
		BotDiagnostics.LogWorld($"func bench {run.Name}: {(decided.Pass ? "PASS" : "FAIL")} - {decided.Detail}");
		if (caseIndex + 1 < runs.Length)
		{
			StartCase(caseIndex + 1);
			return;
		}
		caseIndex = runs.Length;
		ReleaseStandInOwner();
		HoldEveryone();
		BotDiagnostics.LogWorld($"func bench done: {results.Count(r => r.EndsWith("PASS"))}/{results.Count} passed ({string.Join(", ", results)})");
	}

	// Expand each selected case into one run per declared crew size (capped to the buddies actually
	// spawned), or a single whole-crew run when it declares none.
	Run[] BuildRuns()
	{
		int spawned = BotWorldSystem.Bots.Count(b => b.IsAlive);
		var list = new List<Run>();
		foreach (var bench in BuildCases().Where(Selected))
		{
			if (bench.BotCounts == null)
			{
				list.Add(new Run(bench, null));
				continue;
			}
			foreach (int n in bench.BotCounts.Where(n => n <= spawned).DefaultIfEmpty(spawned).Distinct())
				list.Add(new Run(bench, n));
		}
		return list.ToArray();
	}

	void StartCase(int index)
	{
		caseIndex = index;
		ReleaseStandInOwner();
		HoldEveryone();
		activeCrewSize = runs[index].CrewSize;
		ResetCrew();
		try
		{
			runs[index].Bench.Setup();
		}
		catch (Exception e)
		{
			BotDiagnostics.LogWorld($"func bench {runs[index].Name}: setup threw {e.GetType().Name}: {e.Message}");
		}
		caseStartedAt = Main.GameUpdateCount;
	}

	// --- crew / world helpers -------------------------------------------------

	static void HoldEveryone()
	{
		foreach (var bot in BotWorldSystem.Bots)
			bot.Brain.Override = new StillTask(bot);
	}

	static void Free(Bot bot) => bot.Brain.Override = null;

	static void ResetCrew()
	{
		foreach (var bot in BotWorldSystem.Bots)
		{
			bot.Brain.Override = new StillTask(bot);
			ClearBag(bot);
			if (bot.IsAlive && bot.Npc != null)
			{
				bot.Avatar.statLife = bot.Avatar.statLifeMax2;
				PlaceAtBaseFloor(bot, 2 + bot.Id % 6);
			}
		}
		SquadDirectives.Cancel();
		BuddyOrders.SetMode(OrderMode.Normal);
	}

	static void ClearBag(Bot bot)
	{
		for (int i = 0; i < Inventory.MainSlotCount; i++)
			bot.Avatar.inventory[i].TurnToAir();
	}

	static void Add(Bot bot, int type, int stack)
	{
		var item = new Item();
		item.SetDefaults(type);
		item.stack = stack;
		Inventory.Add(bot.Avatar, item);
	}

	// Stand the buddy's feet on the given floor tile (teleport, no velocity).
	static void PlaceAt(Bot bot, int tileX, int floorTileY)
	{
		var body = bot.Npc;
		if (body == null)
			return;
		body.position = new Vector2(tileX * 16f + 8f - body.width / 2f, floorTileY * 16f - body.height);
		body.velocity = Vector2.Zero;
		bot.Vitals.Teleported(body);
		bot.Motor.Stop();
	}

	static void PlaceAtBaseFloor(Bot bot, int offsetFromLeft) =>
		PlaceAt(bot, StorageBase.InteriorLeft + offsetFromLeft, StorageBase.FloorRow);

	// Build a vanilla-correct copy of the whole base instantly, so the storage cases run
	// against a real (navigable, chest-filled) base instead of waiting minutes for the
	// crew to lay every tile. Mirrors StorageBase.Operations piece for piece.
	static void MaterializeBase()
	{
		StorageBase.Reset();
		BaseStorage.Reset();
		ClearBaseRegion();
		// Doors go in a second pass: a door needs a solid block above and below to stay, and
		// the block above it belongs to the next storey (laid later), so placing it inline
		// would let the framing drop it.
		foreach (var op in StorageBase.Operations())
			if (op.Kind != BuildOpKind.Door)
				PlaceOp(op);
		foreach (var op in StorageBase.Operations())
			if (op.Kind == BuildOpKind.Door)
				PlaceOp(op);
		BaseStorage.Reset();
	}

	static void ClearBaseRegion()
	{
		int left = Math.Max(5, StorageBase.InteriorLeft - 12);
		int right = Math.Min(Main.maxTilesX - 5, StorageBase.InteriorRight + 12);
		int bottom = Math.Min(Main.maxTilesY - 5, StorageBase.FloorRow + 3);
		int top = Math.Max(5, StorageBase.FloorRow - StorageBase.ShelfSpacing * 40);
		for (int index = 0; index < Main.maxChests; index++)
		{
			var chest = Main.chest[index];
			if (chest != null && chest.x >= left && chest.x <= right && chest.y >= top && chest.y <= bottom)
				Main.chest[index] = null;
		}
		for (int x = left; x <= right; x++)
			for (int y = top; y <= bottom; y++)
			{
				if (Main.tile[x, y].TileType == TileID.Signs && Main.tile[x, y].HasTile)
					Sign.KillSign(x, y);
				Main.tile[x, y].ClearEverything();
			}
		for (int x = left; x <= right; x++)
			for (int y = top; y <= bottom; y++)
				WorldGen.SquareTileFrame(x, y, false);
	}

	static void PlaceOp(BuildOp op)
	{
		var t = op.Tile;
		switch (op.Kind)
		{
			case BuildOpKind.Block:
				SetBlock(t.X, t.Y, TileID.GrayBrick);
				break;
			case BuildOpKind.Wall:
				Main.tile[t.X, t.Y].WallType = WallID.GrayBrick;
				WorldGen.SquareWallFrame(t.X, t.Y);
				break;
			case BuildOpKind.Platform:
				SetPlatform(t.X, t.Y);
				break;
			case BuildOpKind.Door:
				PlaceDoor(op);
				break;
			case BuildOpKind.Chest:
			case BuildOpKind.FreeChest:
				PlaceChest(op);
				break;
			case BuildOpKind.Sign:
			case BuildOpKind.FreeSign:
				PlaceSign(op);
				break;
		}
	}

	static void SetBlock(int x, int y, ushort type)
	{
		var tile = Main.tile[x, y];
		tile.ClearEverything();
		tile.HasTile = true;
		tile.TileType = type;
		tile.Slope = Terraria.ID.SlopeType.Solid;
		tile.IsHalfBlock = false;
		WorldGen.SquareTileFrame(x, y, true);
	}

	static void SetPlatform(int x, int y)
	{
		var tile = Main.tile[x, y];
		tile.ClearTile();
		tile.HasTile = true;
		tile.TileType = TileID.Platforms;
		WorldGen.SquareTileFrame(x, y, true);
	}

	// The door op's tile is the top of a 3-tall closed door. Write the three sections
	// directly (frame Y 0/18/36) so it reads as a real ClosedDoor the buddies can open.
	static void PlaceDoor(BuildOp op)
	{
		for (int k = 0; k < 3; k++)
		{
			var tile = Main.tile[op.Tile.X, op.Tile.Y + k];
			tile.ClearEverything();
			tile.HasTile = true;
			tile.TileType = TileID.ClosedDoor;
			tile.TileFrameX = 0;
			tile.TileFrameY = (short)(k * 18);
		}
		WorldGen.SquareTileFrame(op.Tile.X, op.Tile.Y, true);
	}

	static void PlaceChest(BuildOp op)
	{
		foreach (var (ox, oy) in new[] { (0, 0), (0, 1), (0, -1), (-1, 0) })
		{
			int index = WorldGen.PlaceChest(op.Tile.X + ox, op.Tile.Y + oy, TileID.Containers, false, 0);
			if (index >= 0 && StorageBase.IsSatisfied(op))
				return;
		}
	}

	static void PlaceSign(BuildOp op)
	{
		foreach (var (ox, oy) in new[] { (0, 0), (0, 1), (0, -1), (-1, 0) })
		{
			WorldGen.PlaceTile(op.Tile.X + ox, op.Tile.Y + oy, TileID.Signs, true, false, -1, 0);
			if (StorageBase.FindSign(op.Tile.X, op.Tile.Y) is int id && id >= 0)
			{
				string text = op.Kind == BuildOpKind.FreeSign ? StorageBase.FreeSignText() : StorageBase.SignText(op.Category);
				Sign.TextSign(id, text);
				if (StorageBase.IsSatisfied(op))
					return;
			}
		}
	}

	static bool PlaceStation(int tileType, int dx, int width)
	{
		int x = Main.spawnTileX + dx, y = Main.spawnTileY;
		while (y < Main.maxTilesY - 10 && !WorldGen.SolidTile(x, y + 1))
			y++;
		for (int i = -1; i <= width; i++)
		{
			SetBlock(x + i, y + 1, TileID.GrayBrick);
			for (int up = 0; up < 3; up++)
				Main.tile[x + i, y - up].ClearTile();
		}
		WorldGen.PlaceTile(x, y, (ushort)tileType, true, true);
		WorldGen.SquareTileFrame(x, y, true);
		bool placed = Enumerable.Range(0, width).Any(i => Main.tile[x + i, y].HasTile && Main.tile[x + i, y].TileType == tileType);
		if (!placed)
			BotDiagnostics.LogWorld($"func bench: could not place station {tileType} at {x},{y}");
		return placed;
	}

	// Fill every base chest to the brim so the storage reports no free slots.
	static int FillBaseChests()
	{
		int filled = 0;
		foreach (var chest in BaseStorage.Chests(BotWorldSystem.Group))
			for (int slot = 0; slot < chest.item.Length; slot++)
				if (chest.item[slot] == null || chest.item[slot].IsAir)
				{
					chest.item[slot] = new Item(ItemID.StoneBlock, 999);
					filled++;
				}
		return filled;
	}

	static int DonationChestIndex()
	{
		for (int index = 0; index < Main.maxChests; index++)
		{
			var chest = Main.chest[index];
			if (chest != null && StorageBase.IsDonationChest(chest.x, chest.y))
				return index;
		}
		return -1;
	}


	// --- the cases ------------------------------------------------------------

	Case[] BuildCases() => new[]
	{
		BaseLayoutCase(),
		ClassifyCase(),
		BagKeepStoreCase(),
		LifeCrystalCase(),
		HalfBlockOreCase(),
		ExpansionCase(),
		StoreSurplusCase(),
		DonationDrainCase(),
		TidyMisfiledCase(),
		LuminitePreferenceCase(),
		FollowWalksCase(),
		FollowBlockedNoTeleportCase(),
		SquadDigCase(),
		SquadPlatformCase(),
		SquadPlatformNoMaterialCase(),
		SquadRopeCase(),
	};

	// The materializer produces a vanilla-correct base (self-check for every storage case).
	Case BaseLayoutCase() => new()
	{
		Name = "BaseLayout",
		Setup = MaterializeBase,
		Probe = _ =>
		{
			var missing = StorageBase.NextMissing();
			if (missing == null)
				return new Verdict(true, $"base complete: {StorageBase.Shelves} shelves, {BaseStorage.Chests(BotWorldSystem.Group).Count()} chests, {BaseStorage.FreeSlots(BotWorldSystem.Group)} free slots");
			var op = missing.Value;
			return new Verdict(false, $"first unbuilt piece {op.Kind} at {op.Tile} ({op.Category})");
		},
	};

	Case ClassifyCase() => new()
	{
		Name = "Classify",
		Setup = () => { },
		Probe = _ =>
		{
			var expect = new (int type, BuddyShelfCategory cat)[]
			{
				(ItemID.CopperOre, BuddyShelfCategory.Ores),
				(ItemID.IronBar, BuddyShelfCategory.Ores),
				(ItemID.DirtBlock, BuddyShelfCategory.Blocks),
				(ItemID.LesserHealingPotion, BuddyShelfCategory.Potions),
				(ItemID.CopperPickaxe, BuddyShelfCategory.Tools),
				(ItemID.CopperShortsword, BuddyShelfCategory.Weapons),
				(ItemID.CobaltShield, BuddyShelfCategory.Accessories),
				(ItemID.MusketBall, BuddyShelfCategory.Ammo),
				(ItemID.Worm, BuddyShelfCategory.Bait),
				(ItemID.CopperHelmet, BuddyShelfCategory.Armor),
			};
			var wrong = new List<string>();
			foreach (var (type, cat) in expect)
			{
				var got = StorageBase.Classify(new Item(type));
				if (got != cat)
					wrong.Add($"{Lang.GetItemNameValue(type)}->{got} (want {cat})");
			}
			return wrong.Count == 0
				? new Verdict(true, $"{expect.Length} item kinds filed correctly")
				: new Verdict(false, string.Join(", ", wrong));
		},
	};

	// The live complaint: near base, a bag of surplus must actually be offloadable, and
	// field-only keeps (bombs, doors, ores) must NOT be hoarded at home.
	Case BagKeepStoreCase() => new()
	{
		Name = "BagKeepStore",
		Setup = () =>
		{
			var bot = Worker;
			PlaceAt(bot, StorageBase.InteriorLeft + 3, StorageBase.FloorRow);
			Add(bot, ItemID.CopperPickaxe, 1);
			Add(bot, ItemID.CopperShortsword, 1);
			Add(bot, ItemID.LesserHealingPotion, 5);
			Add(bot, ItemID.CopperOre, 300);
			Add(bot, ItemID.Bomb, 20);
			Add(bot, ItemID.WoodenDoor, 3);
			Add(bot, ItemID.DirtBlock, 500);
		},
		Probe = _ =>
		{
			var bot = Worker;
			var store = Kit.ItemsToStore(bot).Select(item => item.type).ToHashSet();
			var shouldStore = new[] { ItemID.CopperOre, ItemID.Bomb, ItemID.WoodenDoor, ItemID.DirtBlock };
			var shouldKeep = new[] { ItemID.CopperPickaxe, ItemID.CopperShortsword, ItemID.LesserHealingPotion };
			var bad = new List<string>();
			foreach (int type in shouldStore)
				if (!store.Contains(type))
					bad.Add($"kept {Lang.GetItemNameValue(type)} at base (should shelve)");
			foreach (int type in shouldKeep)
				if (store.Contains(type))
					bad.Add($"shelving {Lang.GetItemNameValue(type)} (should keep)");
			return bad.Count == 0
				? new Verdict(true, $"{store.Count} surplus kinds queued for storage, kit kept")
				: new Verdict(false, string.Join(", ", bad));
		},
	};

	// A buddy whose max life is not full uses a Life Crystal it is carrying.
	Case LifeCrystalCase() => new()
	{
		Name = "LifeCrystal",
		TimeoutTicks = 20 * 60,
		Setup = () =>
		{
			var bot = Worker;
			bot.Avatar.ConsumedLifeCrystals = 0;
			crystalMaxBefore = bot.Avatar.statLifeMax;
			var o = LifeCrystalOrigin;
			// A sealed room with the buddy at one end and a real world 2x2 Life Crystal (TileID.Heart --
			// NOT the inventory ItemID.LifeCrystal, which shares its name) sitting on the floor a few
			// tiles away. The buddy must walk over, MINE the crystal, pick up the drop and use it.
			SealedRoom(o.X - 8, o.Y - 5, o.X + 6, o.Y);
			PlaceHeart(o.X + 3, o.Y - 1); // 2 tiles tall, bottom row resting on the solid floor (o.Y+1)
			PlaceAt(bot, o.X - 5, o.Y + 1);
			Add(bot, ItemID.CopperPickaxe, 1);
			Free(bot);
		},
		Probe = elapsed =>
		{
			var bot = Worker;
			var o = LifeCrystalOrigin;
			var ct = Main.tile[o.X + 3, o.Y - 1];
			if (Trace && elapsed % 120 == 0)
				BotDiagnostics.LogWorld($"LIFECRYSTAL t={elapsed} crystalHasTile={ct.HasTile} type={(ct.HasTile ? ct.TileType : -1)} botTask={bot.Brain.Current?.NameKey} botAt={bot.CenterTile} maxLife={bot.Avatar.statLifeMax} crystalItem={Inventory.Count(bot.Avatar, ItemID.LifeCrystal)}");
			bool crystalGone = !(ct.HasTile && ct.TileType == TileID.Heart);
			if (crystalGone && bot.Avatar.statLifeMax > crystalMaxBefore)
				return new Verdict(true, $"mined the world Life Crystal and used it: max life {crystalMaxBefore} -> {bot.Avatar.statLifeMax}");
			return null;
		},
	};

	// A single copper ore tile hammered into a HALF-BLOCK on the floor a few tiles from the buddy. The
	// buddy wants copper (empty bag) and can reach it, so it should walk over and mine it -- half-block
	// form must not make it skip the ore.
	Case HalfBlockOreCase() => new()
	{
		Name = "HalfBlockOre",
		TimeoutTicks = 20 * 60,
		Setup = () =>
		{
			var bot = Worker;
			var o = HalfBlockOreOrigin;
			SealedRoom(o.X - 8, o.Y - 5, o.X + 6, o.Y);
			int ox = o.X + 3, oy = o.Y; // bottom interior row, resting on the solid floor (o.Y+1)
			SetBlock(ox, oy, TileID.Copper);
			WorldGen.PoundTile(ox, oy); // hammer the full ore block into a half-block
			WorldGen.SquareTileFrame(ox, oy, true);
			PlaceAt(bot, o.X - 5, o.Y + 1);
			Add(bot, ItemID.CopperPickaxe, 1);
			Free(bot);
		},
		Probe = elapsed =>
		{
			var bot = Worker;
			var o = HalfBlockOreOrigin;
			var ore = Main.tile[o.X + 3, o.Y];
			if (Trace && elapsed % 120 == 0)
				BotDiagnostics.LogWorld($"HALFORE t={elapsed} oreHasTile={ore.HasTile} type={(ore.HasTile ? ore.TileType : -1)} half={ore.IsHalfBlock} botTask={bot.Brain.Current?.NameKey} botAt={bot.CenterTile} copper={Inventory.Count(bot.Avatar, ItemID.CopperOre)}");
			bool oreGone = !(ore.HasTile && ore.TileType == TileID.Copper);
			if (oreGone)
				return new Verdict(true, $"mined the half-block copper ore (held {Inventory.Count(bot.Avatar, ItemID.CopperOre)} ore)");
			return null;
		},
	};

	Point HalfBlockOreOrigin => new(Main.spawnTileX - 130, Main.spawnTileY + 30);

	Point LifeCrystalOrigin => new(Main.spawnTileX - 90, Main.spawnTileY + 30);

	// Place a world 2x2 Life Crystal (TileID.Heart) with its top-left at (x,y); the four tiles carry
	// the heart's frames so it reads as a real, mineable crystal that drops a Life Crystal when broken.
	static void PlaceHeart(int x, int y)
	{
		for (int dx = 0; dx < 2; dx++)
			for (int dy = 0; dy < 2; dy++)
			{
				var t = Main.tile[x + dx, y + dy];
				t.ClearTile();
				t.HasTile = true;
				t.TileType = TileID.Heart;
				t.TileFrameX = (short)(dx * 18);
				t.TileFrameY = (short)(dy * 18);
			}
	}

	// The deadlock fix: a complete, packed-full base must expand when the build task is
	// evaluated (the expansion used to live only in Tick, which never ran).
	Case ExpansionCase() => new()
	{
		Name = "Expansion",
		TimeoutTicks = 8 * 60,
		Setup = () =>
		{
			MaterializeBase();
			PlaceStation(TileID.Furnaces, -8, 3);
			PlaceStation(TileID.WorkBenches, 6, 2);
			BaseStorage.Reset();
			FillBaseChests();
			expandBefore = StorageBase.Shelves;
		},
		Probe = _ =>
		{
			var bot = Worker;
			if (!StorageBase.IsComplete())
				return new Verdict(false, $"materialized base is not complete: {StorageBase.NextMissing()?.Kind}");
			if (!StorageBase.NeedsExpansion())
				return new Verdict(false, $"packed base does not report NeedsExpansion (free slots {BaseStorage.FreeSlots(BotWorldSystem.Group)})");
			new StorageBuildTask(bot).Evaluate();
			return StorageBase.Shelves > expandBefore
				? new Verdict(true, $"shelves grew {expandBefore} -> {StorageBase.Shelves} when evaluated")
				: new Verdict(false, $"shelves stuck at {StorageBase.Shelves}");
		},
	};

	int expandBefore;
	int crystalMaxBefore;
	int surplusUsedBefore;

	// A buddy near the base with a surplus bag actually offloads it (bag frees up, ore lands
	// on a shelf) — the end-to-end version of the "bag stays full" complaint.
	Case StoreSurplusCase() => new()
	{
		Name = "StoreSurplus",
		TimeoutTicks = 40 * 60,
		Setup = () =>
		{
			MaterializeBase();
			var bot = Worker;
			PlaceAt(bot, StorageBase.InteriorLeft + 3, StorageBase.FloorRow);
			// A genuinely full bag: the urgent "offload a full bag" store dominates (a full bag
			// can't loot or do much else), so the case measures exactly the offload, not which
			// chore the buddy happens to pick.
			FillBag(bot, ItemID.CopperOre, Inventory.MainSlotCount - 2);
			Add(bot, ItemID.CopperPickaxe, 1);
			surplusUsedBefore = Inventory.UsedSlots(bot.Avatar);
			Free(bot);
		},
		Probe = _ =>
		{
			var bot = Worker;
			int oreStored = BaseStorage.Count(BotWorldSystem.Group, ItemID.CopperOre);
			int used = Inventory.UsedSlots(bot.Avatar);
			if (used < surplusUsedBefore && oreStored > 0)
				return new Verdict(true, $"bag {surplusUsedBefore} -> {used} used slots, {oreStored} ore shelved");
			return null;
		},
	};

	// The shared donation chest gets drained: items the player dropped in are carried off and
	// shelved, the chest left standing and empty ("nobody is clearing the donation chest").
	Case DonationDrainCase() => new()
	{
		Name = "DonationDrain",
		TimeoutTicks = 45 * 60,
		Setup = () =>
		{
			MaterializeBase();
			int index = DonationChestIndex();
			if (index < 0)
			{
				BotDiagnostics.LogWorld("func bench DonationDrain: no donation chest found");
				return;
			}
			var chest = Main.chest[index];
			foreach (int type in new[] { ItemID.CopperOre, ItemID.DirtBlock, ItemID.Torch, ItemID.Gel })
				chest.item[Array.FindIndex(chest.item, slot => slot == null || slot.IsAir)] = new Item(type, 120);
			foreach (var bot in Crew)
				Free(bot);
		},
		Probe = _ =>
		{
			int index = DonationChestIndex();
			if (index < 0)
				return new Verdict(false, "donation chest vanished");
			var chest = Main.chest[index];
			if (chest.item.All(item => item == null || item.IsAir))
				return new Verdict(true, "donation chest drained to empty");
			return null;
		},
	};

	// A misfiled item sitting in a category chest is moved out to where it belongs.
	Case TidyMisfiledCase() => new()
	{
		Name = "TidyMisfiled",
		TimeoutTicks = 40 * 60,
		Setup = () =>
		{
			MaterializeBase();
			var ore = BaseStorage.Chests(BotWorldSystem.Group).FirstOrDefault(c => BaseStorage.CategoryOfChest(BotWorldSystem.Group, c) == BuddyShelfCategory.Ores);
			if (ore == null)
			{
				BotDiagnostics.LogWorld("func bench TidyMisfiled: no ore chest");
				return;
			}
			// A plain block (Blocks category) misfiled on the ore shelf: unlike a lone weapon it is
			// not adopted as the buddy's kit, so it is actually carried off and re-shelved.
			ore.item[0] = new Item(ItemID.StoneBlock, 50);
			foreach (var bot in Crew)
				Free(bot);
		},
		Probe = _ =>
		{
			var ore = BaseStorage.Chests(BotWorldSystem.Group).FirstOrDefault(c => BaseStorage.CategoryOfChest(BotWorldSystem.Group, c) == BuddyShelfCategory.Ores);
			if (ore == null)
				return new Verdict(false, "ore chest vanished");
			bool stillThere = ore.item.Any(item => item != null && item.type == ItemID.StoneBlock);
			bool refiled = BaseStorage.Count(BotWorldSystem.Group, ItemID.StoneBlock) > 0;
			if (!stillThere && refiled)
				return new Verdict(true, "stone block rehomed off the ore shelf");
			return null;
		},
	};

	// Each buddy upgrades to the Luminite (lunar) gear of its OWN combat style and leaves the
	// other three classes' sets alone — melee -> Solar Flare, ranged -> Vortex, magic -> Nebula,
	// summon -> Stardust. Checks both the preference mapping (its own class armour counts as an
	// upgrade, the others never do) and that, handed Luminite bars + all four fragments, the
	// planned craft for each style is its own class, never an off-class set.
	Case LuminitePreferenceCase() => new()
	{
		Name = "LuminitePreference",
		TimeoutTicks = 5 * 60,
		Setup = () => { },
		Probe = _ =>
		{
			var bot = Worker;
			var helmetOf = new (CombatStyle style, int helmet)[]
			{
				(CombatStyle.Melee, ItemID.SolarFlareHelmet),
				(CombatStyle.Ranged, ItemID.VortexHelmet),
				(CombatStyle.Magic, ItemID.NebulaHelmet),
				(CombatStyle.Summon, ItemID.StardustHelmet),
			};
			var bad = new List<string>();
			var savedStyle = bot.Personality.Style;
			foreach (var (style, _) in helmetOf)
			{
				bot.Personality.Style = style;
				// Preference mapping: own-class helmet is an upgrade, every other class's is not.
				foreach (var (s, helmet) in helmetOf)
				{
					bool improves = CraftableUpgradeGoal.Improves(bot, new Item(helmet));
					if (s == style && !improves)
						bad.Add($"{style} ignores its own {Lang.GetItemNameValue(helmet)}");
					if (s != style && improves)
						bad.Add($"{style} would take off-class {Lang.GetItemNameValue(helmet)}");
				}
				// Planned craft, given full Luminite stock: can make something, never off-class armour.
				ClearBag(bot);
				Add(bot, ItemID.LunarBar, 200);
				Add(bot, ItemID.FragmentSolar, 200);
				Add(bot, ItemID.FragmentVortex, 200);
				Add(bot, ItemID.FragmentNebula, 200);
				Add(bot, ItemID.FragmentStardust, 200);
				Add(bot, ItemID.CopperPickaxe, 1);
				var plan = CraftableUpgradeGoal.CraftedUpgrade(bot);
				if (plan == null)
					bad.Add($"{style} plans no Luminite craft at all");
				else if (plan is CraftStep craft && Equipment.ArmorClass(craft.Recipe.createItem.type) is CombatStyle cls && cls != style)
					bad.Add($"{style} plans off-class {craft.Recipe.createItem.Name}");
				ClearBag(bot);
			}
			bot.Personality.Style = savedStyle;
			return bad.Count == 0
				? new Verdict(true, "all 4 styles craft only their own Luminite set")
				: new Verdict(false, string.Join("; ", bad));
		},
	};

	// --- follow (interface test with a stand-in owner) -----------------------

	// A stand-in "player" the buddy can follow. On a headless server the real client slots are
	// inactive, so we borrow slot 0: activate it at a position, point a buddy's FollowPlayer at it,
	// and drive the actual FollowTask. Released before the next case.
	Player standInOwner;
	Bot followBot;
	Vector2 lastFollowPos;
	float maxFollowJump;
	const float TeleportJumpTiles = 18f; // one-tick move beyond this is a teleport, not a walk

	Player ActivateStandInOwner(int tileX, int floorTileY)
	{
		var owner = Main.player[0];
		owner.active = true;
		owner.dead = false;
		owner.team = 0;
		owner.statLife = owner.statLifeMax = 400;
		owner.position = new Vector2(tileX * 16f + 8f - owner.width / 2f, floorTileY * 16f - owner.height);
		owner.velocity = Vector2.Zero;
		owner.SpawnX = owner.SpawnY = -1; // no bed → RespawnFeet falls back to world spawn, not here
		standInOwner = owner;
		return owner;
	}

	void ReleaseStandInOwner()
	{
		if (standInOwner == null)
			return;
		standInOwner.active = false;
		standInOwner = null;
		if (followBot != null)
			followBot.FollowPlayer = -1;
		followBot = null;
	}

	// A flat, cleared corridor out in the field (away from the home zone, where follow is active),
	// with the owner at one end and the buddy ~36 tiles away at the other. The buddy must WALK to the
	// owner's side and must never teleport to get there.
	Case FollowWalksCase() => new()
	{
		Name = "FollowWalks",
		TimeoutTicks = 25 * 60,
		Setup = () =>
		{
			int fx = Main.spawnTileX + 240, fy = Main.spawnTileY;
			ClearBox(fx - 6, fy - 6, fx + 44, fy);
			FillSolid(fx - 6, fy + 1, fx + 44, fy + 1, TileID.GrayBrick);
			var owner = ActivateStandInOwner(fx + 38, fy + 1);
			followBot = Worker;
			ClearBag(followBot);
			followBot.FollowPlayer = 0;
			PlaceAt(followBot, fx, fy + 1);
			lastFollowPos = followBot.Center;
			maxFollowJump = 0f;
			Free(followBot);
		},
		Probe = _ =>
		{
			var bot = followBot;
			if (bot == null || standInOwner == null)
				return new Verdict(false, "no follow setup");
			bot.FollowPlayer = 0;          // keep it pointed at the stand-in each tick
			standInOwner.active = true;    // keep the owner alive
			float jump = Vector2.Distance(bot.Center, lastFollowPos) / 16f;
			maxFollowJump = Math.Max(maxFollowJump, jump);
			lastFollowPos = bot.Center;
			if (maxFollowJump > TeleportJumpTiles)
				return new Verdict(false, $"teleported ({maxFollowJump:0} tiles in one tick) instead of walking");
			float gap = Vector2.Distance(bot.Center, standInOwner.Center) / 16f;
			if (gap <= 16f)
				return new Verdict(true, $"walked to the owner (gap {gap:0}t, max step {maxFollowJump:0.0}t, no teleport)");
			return null;
		},
	};

	// The owner is close by but walled off (no route). The buddy must NOT teleport to reposition —
	// it may try to path/dig, but it must never blink across the gap.
	Case FollowBlockedNoTeleportCase() => new()
	{
		Name = "FollowBlockedNoTeleport",
		TimeoutTicks = 12 * 60,
		Setup = () =>
		{
			int fx = Main.spawnTileX + 240, fy = Main.spawnTileY;
			// Two small sealed pockets side by side with a solid wall between them: owner in one,
			// buddy in the other, close together but with no path from one to the other.
			SealedRoom(fx - 3, fy - 4, fx - 1, fy);
			SealedRoom(fx + 1, fy - 4, fx + 3, fy);
			var owner = ActivateStandInOwner(fx + 2, fy);
			followBot = Worker;
			ClearBag(followBot);
			followBot.FollowPlayer = 0;
			PlaceAt(followBot, fx - 2, fy);
			lastFollowPos = followBot.Center;
			maxFollowJump = 0f;
			Free(followBot);
		},
		Probe = elapsed =>
		{
			var bot = followBot;
			if (bot == null || standInOwner == null)
				return new Verdict(false, "no follow setup");
			bot.FollowPlayer = 0;
			standInOwner.active = true;
			float jump = Vector2.Distance(bot.Center, lastFollowPos) / 16f;
			maxFollowJump = Math.Max(maxFollowJump, jump);
			lastFollowPos = bot.Center;
			if (maxFollowJump > TeleportJumpTiles)
				return new Verdict(false, $"teleported ({maxFollowJump:0} tiles) to the walled-off owner instead of staying put");
			if (elapsed >= 11 * 60)
				return new Verdict(true, $"stayed put / didn't teleport to the unreachable owner (max step {maxFollowJump:0.0}t)");
			return null;
		},
	};

	// --- squad engineering jobs ----------------------------------------------

	Point DigOrigin => new(Main.spawnTileX + 100, Main.spawnTileY + 40);
	Point PlatformOrigin => new(Main.spawnTileX + 100, Main.spawnTileY + 62);
	Point RopeOrigin => new(Main.spawnTileX + 100, Main.spawnTileY + 90);

	// A dig run tunnels through solid ground to the side.
	Case SquadDigCase() => new()
	{
		Name = "SquadDig",
		TimeoutTicks = 55 * 60,
		BotCounts = new[] { 1, 3, 6 },
		Setup = () =>
		{
			var o = DigOrigin;
			// A sealed room so the one freed buddy can't wander off looting — its only reachable
			// work is the dig face, and the dig lane is a dirt wall to the right of its start.
			SealedRoom(o.X - 10, o.Y - 3, o.X + 60, o.Y);
			FillSolid(o.X + 1, o.Y - 2, o.X + 59, o.Y, TileID.Dirt);
			int slot = 0;
			foreach (var crewBot in Crew)
			{
				PlaceAt(crewBot, o.X - slot % 8, o.Y + 1);
				Add(crewBot, ItemID.CopperPickaxe, 1);
				Free(crewBot);
				slot++;
			}
			SquadDirectives.Request(SquadKind.DigToEdge, SquadDir.Right, o.X, o.Y);
		},
		Probe = _ =>
		{
			var o = DigOrigin;
			if (Trace)
			{
				int faceX = o.X + SquadDirectives.Frontier;
				foreach (var crewBot in Crew)
					BotDiagnostics.Log(crewBot, $"SQUADDIG frontier={SquadDirectives.Frontier} task={crewBot.Brain.Current?.NameKey} at={crewBot.CenterTile} dxFace={System.Math.Abs(crewBot.CenterTile.X - faceX)}t");
			}
			int cleared = Enumerable.Range(1, 10).Count(k => !Solid(o.X + k, o.Y));
			return cleared >= 3 ? new Verdict(true, $"tunnelled {cleared}/10 columns (frontier {SquadDirectives.Frontier})") : (Verdict?)null;
		},
	};

	// A platform run lays a plank walkway across open air (buddy carries planks).
	Case SquadPlatformCase() => new()
	{
		Name = "SquadPlatform",
		TimeoutTicks = 55 * 60,
		Setup = () =>
		{
			var o = PlatformOrigin;
			SealedRoom(o.X - 4, o.Y - 4, o.X + 16, o.Y + 4);        // sealed open-air room
			FillSolid(o.X - 4, o.Y + 1, o.X, o.Y + 1, TileID.Dirt); // a starting ledge at feet level
			var bot = Worker;
			PlaceAt(bot, o.X, o.Y + 1); // feet at the origin row
			Add(bot, ItemID.WoodPlatform, 200);
			Add(bot, ItemID.CopperPickaxe, 1);
			Free(bot);
			SquadDirectives.Request(SquadKind.PlatformRun, SquadDir.Right, o.X, o.Y);
		},
		Probe = _ =>
		{
			var o = PlatformOrigin;
			int planks = Enumerable.Range(1, 10).Count(k => IsPlatformTile(o.X + k, o.Y + 1));
			return planks >= 3 ? new Verdict(true, $"laid {planks}/10 planks (frontier {SquadDirectives.Frontier})") : (Verdict?)null;
		},
	};

	// With no planks in hand and no way to make any out in the field, the run must NOT
	// fabricate a walkway — the buddy heads home to restock instead of laying nothing.
	Case SquadPlatformNoMaterialCase() => new()
	{
		Name = "SquadPlatformNoMaterial",
		TimeoutTicks = 8 * 60,
		Setup = () =>
		{
			var o = PlatformOrigin;
			SealedRoom(o.X - 4, o.Y - 4, o.X + 16, o.Y + 4);
			FillSolid(o.X - 4, o.Y + 1, o.X, o.Y + 1, TileID.Dirt);
			var bot = Worker;
			PlaceAt(bot, o.X, o.Y + 1); // feet at the origin row
			Add(bot, ItemID.CopperPickaxe, 1); // pickaxe only, no planks
			Free(bot);
			SquadDirectives.Request(SquadKind.PlatformRun, SquadDir.Right, o.X, o.Y);
		},
		Probe = elapsed =>
		{
			var o = PlatformOrigin;
			int planks = Enumerable.Range(1, 10).Count(k => IsPlatformTile(o.X + k, o.Y + 1));
			if (planks > 0)
				return new Verdict(false, $"laid {planks} planks with none in hand");
			if (elapsed >= 7 * 60)
				return new Verdict(true, "laid nothing without planks, as it should");
			return null;
		},
	};

	// A rope run strings a rope column down an open shaft.
	Case SquadRopeCase() => new()
	{
		Name = "SquadRope",
		TimeoutTicks = 55 * 60,
		Setup = () =>
		{
			var o = RopeOrigin;
			SealedRoom(o.X - 4, o.Y - 2, o.X + 2, o.Y + 14); // sealed shaft with room to one side
			SetBlock(o.X, o.Y - 1, TileID.Dirt);             // the anchor the top rope hangs from
			// A standing ledge two tiles to the left of the shaft — outside the dig columns
			// (o.X +/- 1), so the buddy keeps its footing while it drops the rope into the pit,
			// just as a player stands at a pit edge.
			FillSolid(o.X - 4, o.Y + 1, o.X - 2, o.Y + 1, TileID.Dirt);
			var bot = Worker;
			PlaceAt(bot, o.X - 3, o.Y + 1); // feet at the origin row on the side ledge
			Add(bot, ItemID.Rope, 200);
			Add(bot, ItemID.CopperPickaxe, 1);
			Free(bot);
			SquadDirectives.Request(SquadKind.RopeRun, SquadDir.Down, o.X, o.Y);
		},
		Probe = _ =>
		{
			var o = RopeOrigin;
			int ropes = Enumerable.Range(0, 12).Count(k => IsRopeTile(o.X, o.Y + k));
			return ropes >= 2 ? new Verdict(true, $"strung {ropes}/12 rope tiles (frontier {SquadDirectives.Frontier})") : (Verdict?)null;
		},
	};

	// --- tile helpers ---------------------------------------------------------

	static bool Solid(int x, int y) => WorldGen.InWorld(x, y, 1) && Main.tile[x, y].HasTile && Main.tileSolid[Main.tile[x, y].TileType] && !Main.tileSolidTop[Main.tile[x, y].TileType];
	static bool IsPlatformTile(int x, int y) => WorldGen.InWorld(x, y, 1) && Main.tile[x, y].HasTile && TileID.Sets.Platforms[Main.tile[x, y].TileType];
	static bool IsRopeTile(int x, int y) => WorldGen.InWorld(x, y, 1) && Main.tile[x, y].HasTile && Main.tileRope[Main.tile[x, y].TileType];

	// A solid-walled room: a one-tile dirt shell with the interior hollowed out, so a freed
	// buddy placed inside can only work the job set up for it (no chest to loot, nowhere to
	// wander off to) and the result is deterministic.
	static void SealedRoom(int x1, int y1, int x2, int y2)
	{
		FillSolid(x1 - 1, y1 - 1, x2 + 1, y2 + 1, TileID.Dirt);
		ClearBox(x1, y1, x2, y2);
	}

	static void FillBag(Bot bot, int type, int slots)
	{
		int max = Math.Max(1, new Item(type).maxStack);
		for (int i = 0; i < slots && i < Inventory.MainSlotCount; i++)
			bot.Avatar.inventory[i] = new Item(type, max);
	}

	static void FillSolid(int x1, int y1, int x2, int y2, ushort type)
	{
		for (int x = x1; x <= x2; x++)
			for (int y = y1; y <= y2; y++)
				SetBlock(x, y, type);
	}

	static void ClearBox(int x1, int y1, int x2, int y2)
	{
		for (int x = x1; x <= x2; x++)
			for (int y = y1; y <= y2; y++)
				Main.tile[x, y].ClearTile();
		for (int x = x1; x <= x2; x++)
			for (int y = y1; y <= y2; y++)
				WorldGen.SquareTileFrame(x, y, true);
	}

	sealed class StillTask : BotTask
	{
		public StillTask(Bot bot) : base(bot) { }
		public override string NameKey => "Idle";
		public override float Evaluate() => 0f;
		public override void Tick() => Bot.Motor.Stop();
	}
}
