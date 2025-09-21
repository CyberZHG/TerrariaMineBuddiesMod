using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using MineBuddies.Common.Building;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

// Headless diagnostic for the "a buddy knocks a door down" bug and storage-base
// progress. Enabled with AUTOTERRA_SCENARIO=debug on a dedicated server. It watches
// every known door tile each tick (cheap) and, the moment one stops being a door,
// logs which buddies were next to it and what they were doing, then prints a periodic
// storage build summary. No gameplay changes.
public sealed class DebugWatch : ModSystem
{
	static bool Active => HeadlessTestMode.Scenario == "debug";

	const int RescanInterval = 60;
	const int WatchHalfWidth = 130;
	const int WatchHalfHeight = 90;
	const float NearDoorTiles = 25f;
	const int ProgressInterval = 300;

	readonly HashSet<Point> doors = new();
	readonly HashSet<Point> chests = new();
	int tick;
	int lastSatisfied = -1;

	public override void OnWorldLoad() { doors.Clear(); chests.Clear(); tick = 0; lastSatisfied = -1; }

	public override void PostUpdateWorld()
	{
		if (!Active || !BotWorldSystem.IsRunning)
			return;
		CheckKnownDoors();
		CheckKnownChests();
		if (tick % RescanInterval == 0)
			Reseed();
		if (tick % ProgressInterval == 0)
			ReportStorage();
		if (tick == 60 || tick == 600 || tick == 1800 || tick == 3600 || tick == 7200)
		{
			ReportEconomy();
			InspectStorageAndBags();
		}
		tick++;
	}

	// Why the storage economy may be jammed: is the base full, does it want to expand, and
	// can the builder even make brick (furnace + work bench must be within reach of WORLD
	// spawn, not the base). A full base that cannot expand is the "bags/donation never
	// clear" trap — nothing can be deposited, so no bag frees and the donation chest fills.
	void ReportEconomy()
	{
		var faction = BotWorldSystem.Group;
		int free = BaseStorage.FreeSlots(faction);
		int chestCount = BaseStorage.Chests(faction).Count();
		var furnace = NearestStation(Terraria.ID.TileID.Furnaces);
		var bench = NearestStation(Terraria.ID.TileID.WorkBenches);
		var baseTile = StorageBase.Center.ToTileCoordinates();
		BotDiagnostics.LogWorld($"ECONOMY spawn=({Main.spawnTileX},{Main.spawnTileY}) base=({baseTile.X},{baseTile.Y}) dist={System.Math.Abs(Main.spawnTileX - baseTile.X) + System.Math.Abs(Main.spawnTileY - baseTile.Y)}t "
			+ $"complete={StorageBase.IsComplete()} shelves={StorageBase.Shelves} chests={chestCount} freeSlots={free} hasRoom={BaseStorage.HasRoom(faction)} needsExpansion={StorageBase.NeedsExpansion()} "
			+ $"playerAtHome={StorageBase.PlayerAtHome()} furnaceNearSpawn={furnace?.ToString() ?? "NONE"} benchNearSpawn={bench?.ToString() ?? "NONE"} "
				+ $"storedStone={BaseStorage.Count(faction, Terraria.ID.ItemID.StoneBlock)} storedGrayBrick={BaseStorage.Count(faction, Terraria.ID.ItemID.GrayBrick)}");
		int donation = 0, donationChests = 0;
		foreach (var chest in Main.chest)
			if (chest != null && StorageBase.IsDonationChest(chest.x, chest.y))
			{
				donationChests++;
				donation += chest.item.Count(i => i != null && !i.IsAir);
			}
		BotDiagnostics.LogWorld($"DONATION chests={donationChests} filledSlots={donation}");
	}

	// Replicates StorageBuildTask.FindStation's scan (private there) so the diagnostic can report
	// whether the build/expansion gate (furnace + work bench near the spawn OR the base) is met.
	static Point? NearestStation(int tileType)
	{
		var baseCenter = StorageBase.Center.ToTileCoordinates();
		return ScanStation(tileType, Main.spawnTileX, Main.spawnTileY) ?? ScanStation(tileType, baseCenter.X, baseCenter.Y);
	}

	static readonly System.Collections.Generic.HashSet<int> FurnaceTiles = new()
	{
		Terraria.ID.TileID.Furnaces, Terraria.ID.TileID.Hellforge, Terraria.ID.TileID.AdamantiteForge, Terraria.ID.TileID.LihzahrdFurnace
	};

	static Point? ScanStation(int tileType, int cx, int cy)
	{
		const int radius = 90;
		int best = int.MaxValue;
		Point? found = null;
		for (int x = cx - radius; x <= cx + radius; x++)
			for (int y = cy - radius; y <= cy + radius; y++)
			{
				if (!WorldGen.InWorld(x, y, 10))
					continue;
				var tile = Main.tile[x, y];
				bool match = tileType == Terraria.ID.TileID.Furnaces ? FurnaceTiles.Contains(tile.TileType) : tile.TileType == tileType;
				if (!tile.HasTile || !match)
					continue;
				int d = (x - cx) * (x - cx) + (y - cy) * (y - cy);
				if (d < best)
					(best, found) = (d, new Point(x, y));
			}
		return found;
	}

	// One-shot snapshot of the shelves (category vs what's actually on them) and each buddy's bag,
	// to diagnose misfiled top shelves and buddies hoarding a full bag at base.
	void InspectStorageAndBags()
	{
		var faction = BotWorldSystem.Group;
		foreach (var chest in BaseStorage.Chests(faction).OrderBy(c => c.y).ThenBy(c => c.x))
		{
			var shelf = BaseStorage.CategoryOfChest(faction, chest);
			int filled = chest.item.Count(i => i != null && !i.IsAir);
			var wrong = chest.item.Where(i => i != null && !i.IsAir && BaseStorage.CategoryOf(i) != shelf)
				.Select(i => $"{i.Name}->{BaseStorage.CategoryOf(i)}").Distinct().ToList();
			BotDiagnostics.LogWorld($"SHELF ({chest.x},{chest.y}) {shelf} {filled}/40 misfiled=[{string.Join(", ", wrong)}]");
		}
		foreach (var bot in BotWorldSystem.Bots)
		{
			var store = Kit.ItemsToStore(bot);
			var keptMats = Inventory.Items(bot.Avatar)
				.Where(item => !item.IsAir && item.material && !store.Contains(item))
				.Select(item => item.Name).Distinct().ToList();
			BotDiagnostics.LogWorld($"BAG {bot.Name} used={Inventory.UsedSlots(bot.Avatar)}/{Inventory.MainSlotCount} toStore={store.Count} nearBase={Vector2.Distance(bot.Center, bot.Faction.BaseCenter) / 16f:0}t task={bot.Brain.Current?.NameKey ?? "none"} keptMats=[{string.Join(", ", keptMats)}]");
		}
	}

	void CheckKnownDoors()
	{
		foreach (var cell in doors.ToList())
		{
			if (TileQuery.IsDoor(cell.X, cell.Y))
				continue;
			doors.Remove(cell);
			LogLost("DOOR", cell);
		}
	}

	void CheckKnownChests()
	{
		foreach (var cell in chests.ToList())
		{
			if (Chest.FindChest(cell.X, cell.Y) >= 0)
				continue;
			chests.Remove(cell);
			LogLost("CHEST", cell);
		}
	}

	void LogLost(string what, Point cell)
	{
		int tileType = TileQuery.TypeAt(cell);
		string became = tileType < 0 ? "air" : $"tile {tileType}";
		var nearby = BotWorldSystem.Bots
			.Where(bot => bot.IsAlive && bot.Npc != null && Vector2.Distance(bot.Center, cell.ToWorldCoordinates()) <= NearDoorTiles * 16f)
			.OrderBy(bot => Vector2.Distance(bot.Center, cell.ToWorldCoordinates()))
			.Select(bot => $"{bot.Name}[task={bot.Brain.Current?.NameKey}:{bot.Brain.Current?.Detail}; goal={bot.Brain.GoalName}; at={bot.CenterTile}; digTarget={bot.Motor.TileToDig?.ToString() ?? "-"}; motor={bot.Motor.Describe()}]")
			.ToList();
		BotDiagnostics.LogWorld($"{what} LOST at {cell} (now {became}); {nearby.Count} buddy(s) within {NearDoorTiles}t: {(nearby.Count == 0 ? "NONE nearby" : string.Join(" | ", nearby))}{World.TerrainDump.Around(cell, 16, 8)}");
	}

	void Reseed()
	{
		var center = StorageBase.Center.ToTileCoordinates();
		int sx = Main.spawnTileX, sy = Main.spawnTileY;
		AddDoorsIn(sx - WatchHalfWidth, sy - WatchHalfHeight, sx + WatchHalfWidth, sy + WatchHalfHeight);
		AddDoorsIn(center.X - WatchHalfWidth, center.Y - WatchHalfHeight, center.X + WatchHalfWidth, center.Y + WatchHalfHeight);
		AddChestsNear(center);
	}

	void AddChestsNear(Point center)
	{
		foreach (var chest in Main.chest)
		{
			if (chest == null)
				continue;
			if (System.Math.Abs(chest.x - center.X) <= WatchHalfWidth && System.Math.Abs(chest.y - center.Y) <= WatchHalfHeight)
				chests.Add(new Point(chest.x, chest.y));
		}
	}

	void AddDoorsIn(int left, int top, int right, int bottom)
	{
		for (int x = left; x <= right; x++)
			for (int y = top; y <= bottom; y++)
				if (TileQuery.IsDoor(x, y))
					doors.Add(new Point(x, y));
	}

	void ReportStorage()
	{
		var ops = StorageBase.Operations().ToList();
		int satisfied = ops.Count(StorageBase.IsSatisfied);
		var next = StorageBase.NextMissing();
		if (satisfied == lastSatisfied && !StorageBase.IsComplete())
			return;
		lastSatisfied = satisfied;
		string nextText = next is { } op ? $"{op.Kind} at {op.Tile}" : "none";
		BotDiagnostics.LogWorld($"STORAGE base: {satisfied}/{ops.Count} ops done, complete={StorageBase.IsComplete()}, shelves={StorageBase.Shelves}, builders=[{string.Join(",", StorageBase.Builders)}], next missing={nextText}, tracking {doors.Count} door tiles");
	}
}
