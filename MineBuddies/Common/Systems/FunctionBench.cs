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

	readonly record struct Verdict(bool Pass, string Detail);

	sealed class Case
	{
		public string Name;
		public Action Setup;
		public Func<uint, Verdict?> Probe; // null = keep waiting until Timeout (then FAIL)
		public int TimeoutTicks = 30 * 60;
	}

	Case[] cases;
	int caseIndex = -1;
	uint caseStartedAt;
	readonly List<string> results = new();

	static IEnumerable<Bot> Crew => BotWorldSystem.Bots.Where(bot => bot.IsAlive);
	static Bot Worker => Crew.FirstOrDefault();

	public override void OnWorldUnload()
	{
		caseIndex = -1;
		cases = null;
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
		cases ??= BuildCases().Where(Selected).ToArray();
		if (caseIndex >= cases.Length)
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
		var bench = cases[caseIndex];
		Verdict? verdict = bench.Probe(elapsed - SettleTicks);
		if (verdict == null && elapsed - SettleTicks < (uint)bench.TimeoutTicks)
			return;
		var decided = verdict ?? new Verdict(false, "timed out");
		results.Add($"{bench.Name}: {(decided.Pass ? "PASS" : "FAIL")}");
		BotDiagnostics.LogWorld($"func bench {bench.Name}: {(decided.Pass ? "PASS" : "FAIL")} - {decided.Detail}");
		if (caseIndex + 1 < cases.Length)
		{
			StartCase(caseIndex + 1);
			return;
		}
		caseIndex = cases.Length;
		HoldEveryone();
		BotDiagnostics.LogWorld($"func bench done: {results.Count(r => r.EndsWith("PASS"))}/{results.Count} passed ({string.Join(", ", results)})");
	}

	void StartCase(int index)
	{
		caseIndex = index;
		HoldEveryone();
		ResetCrew();
		try
		{
			cases[index].Setup();
		}
		catch (Exception e)
		{
			BotDiagnostics.LogWorld($"func bench {cases[index].Name}: setup threw {e.GetType().Name}: {e.Message}");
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
		ExpansionCase(),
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
		TimeoutTicks = 10 * 60,
		Setup = () =>
		{
			var bot = Worker;
			bot.Avatar.ConsumedLifeCrystals = 0;
			crystalMaxBefore = bot.Avatar.statLifeMax;
			Add(bot, ItemID.CopperShortsword, 1);
			Add(bot, ItemID.LifeCrystal, 1);
			Free(bot);
		},
		Probe = _ =>
		{
			var bot = Worker;
			if (bot.Avatar.ConsumedLifeCrystals >= 1 && Inventory.Count(bot.Avatar, ItemID.LifeCrystal) == 0)
				return new Verdict(true, $"used a Life Crystal: max life {crystalMaxBefore} -> {bot.Avatar.statLifeMax}, consumed count {bot.Avatar.ConsumedLifeCrystals}");
			return null;
		},
	};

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

	sealed class StillTask : BotTask
	{
		public StillTask(Bot bot) : base(bot) { }
		public override string NameKey => "Idle";
		public override float Evaluate() => 0f;
		public override void Tick() => Bot.Motor.Stop();
	}
}
