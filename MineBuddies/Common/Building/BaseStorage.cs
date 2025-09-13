using System;
using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using MineBuddies.Common.Factions;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Building;

public enum StorageCategory
{
	OresAndBars,
	Blocks,
	WoodAndPlants,
	Materials,
	Equipment,
	Consumables,
	Misc
}

public static class BaseStorage
{
	public static bool IsStorageItem(Item item) => item.createTile >= 0 && TileID.Sets.BasicChest[item.createTile];

	const int CacheTicks = 60;

	static readonly Dictionary<int, (uint tick, List<int> indices)> chestCache = new();

	// A per-faction snapshot of what the base holds (item type -> total stack), rebuilt
	// at most once per CacheTicks. Walking every chest's item array is the costly part
	// of a storage query, and many buddies ask "is a better X in the base?" every time
	// they re-plan — so they share one scan instead of each redoing it. Invalidated the
	// moment a deposit or withdrawal changes the contents.
	static readonly Dictionary<int, (uint tick, Dictionary<int, int> counts)> contentCache = new();

	public static void Reset()
	{
		chestCache.Clear();
		contentCache.Clear();
	}

	static Dictionary<int, int> Contents(Faction faction)
	{
		if (contentCache.TryGetValue(faction.Id, out var cached) && Main.GameUpdateCount - cached.tick < CacheTicks)
			return cached.counts;
		var counts = new Dictionary<int, int>();
		foreach (var chest in Chests(faction))
			foreach (var item in chest.item)
				if (item != null && !item.IsAir)
					counts[item.type] = counts.GetValueOrDefault(item.type) + item.stack;
		contentCache[faction.Id] = (Main.GameUpdateCount, counts);
		return counts;
	}

	public static IReadOnlyList<int> ChestIndices(Faction faction)
	{
		if (chestCache.TryGetValue(faction.Id, out var cached) && Main.GameUpdateCount - cached.tick < CacheTicks)
			return cached.indices.Where(index => Main.chest[index] != null).ToList();
		var indices = FindChestsInHouse(faction).ToList();
		chestCache[faction.Id] = (Main.GameUpdateCount, indices);
		return indices;
	}

	static IEnumerable<int> FindChestsInHouse(Faction faction)
	{
		for (int index = 0; index < Main.maxChests; index++)
		{
			var chest = Main.chest[index];
			if (chest == null || Chest.IsLocked(chest.x, chest.y))
				continue;
			if (StorageBase.Contains(chest.x, chest.y))
				yield return index;
		}
	}

	public static BuddyShelfCategory CategoryOfChest(Faction faction, Chest chest) => StorageBase.CategoryOfChest(chest);

	public static BuddyShelfCategory CategoryOf(Item item) => StorageBase.Classify(item);

	public static IEnumerable<Chest> Chests(Faction faction) => ChestIndices(faction).Select(index => Main.chest[index]);

	public static int Count(Faction faction, int itemType) => Contents(faction).GetValueOrDefault(itemType);

	public static bool HasRoom(Faction faction) => Chests(faction).Any(chest => chest.item.Any(item => item == null || item.IsAir));

	public static int FreeSlots(Faction faction) => Chests(faction).Sum(chest => chest.item.Count(item => item == null || item.IsAir));

	public static int FullChestCount(Faction faction) => Chests(faction).Count(chest => chest.item.All(item => item != null && !item.IsAir));

	public static Chest ChestWith(Faction faction, int itemType, Vector2 near) => Chests(faction)
		.Where(chest => chest.item.Any(item => item != null && item.type == itemType))
		.OrderBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
		.FirstOrDefault();

	public static Chest ChestWithRoom(Faction faction, Vector2 near) => Chests(faction)
		.Where(chest => chest.item.Any(item => item == null || item.IsAir))
		.OrderBy(FillKey)
		.ThenBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
		.FirstOrDefault();

	// Fill each shelf row from the entrance (anchor) side first, so a row packs neatly instead of
	// filling at whichever chest a buddy happens to be nearest. The base is built to one side of the
	// anchor, so the chest nearest the anchor is on the far side of the row: a base built to the LEFT
	// of spawn fills its RIGHTMOST chest first, one built to the right fills its leftmost first.
	// (Lower key sorts first; chests in a row share a y and differ only in x.)
	public static int FillKey(Chest chest) => Systems.BotWorldSystem.StorageSide < 0 ? -chest.x : chest.x;

	// The chest with room whose shelf category is one the bot is carrying, picked by the row fill
	// order (entrance side first) so a store trip heads to the right row and packs it from the end.
	public static Chest ChestWithRoomFor(Faction faction, ISet<BuddyShelfCategory> categories, Vector2 near) => Chests(faction)
		.Where(chest => chest.item.Any(item => item == null || item.IsAir) && categories.Contains(CategoryOfChest(faction, chest)))
		.OrderBy(FillKey)
		.ThenBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
		.FirstOrDefault();

	// The player may drop items straight into the base's shelves, landing in the wrong
	// category chest. A chest holds a "misplaced" item when it is a category shelf (not
	// the Misc catch-all) and an item in it does not belong to that shelf's category.
	public static bool HasMisplaced(Faction faction) => Chests(faction).Any(IsMisfiled(faction));

	public static Chest ChestWithMisplaced(Faction faction, Vector2 near) => Chests(faction)
		.Where(IsMisfiled(faction))
		.OrderBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
		.FirstOrDefault();

	static Func<Chest, bool> IsMisfiled(Faction faction) => chest =>
		CategoryOfChest(faction, chest) is var shelf && shelf != BuddyShelfCategory.Misc
		&& chest.item.Any(item => item != null && !item.IsAir && CategoryOf(item) != shelf);

	// The shelf categories that currently have at least one empty slot.
	public static HashSet<BuddyShelfCategory> CategoriesWithRoom(Faction faction)
	{
		var set = new HashSet<BuddyShelfCategory>();
		foreach (var chest in Chests(faction))
			if (chest.item.Any(item => item == null || item.IsAir))
				set.Add(CategoryOfChest(faction, chest));
		return set;
	}

	// A misfile is only worth lifting when its proper shelf (or the Misc overflow) has room — else
	// re-filing it just bounces it straight back, which had buddies churning the same stacks forever.
	public static bool CanRehome(HashSet<BuddyShelfCategory> room, Item item) =>
		room.Contains(CategoryOf(item)) || room.Contains(BuddyShelfCategory.Misc);

	public static bool HasFixableMisplaced(Faction faction) => ChestWithFixableMisplaced(faction, Vector2.Zero) != null;

	public static Chest ChestWithFixableMisplaced(Faction faction, Vector2 near)
	{
		var room = CategoriesWithRoom(faction);
		return Chests(faction)
			.Where(chest => CategoryOfChest(faction, chest) is var shelf && shelf != BuddyShelfCategory.Misc
				&& chest.item.Any(item => item != null && !item.IsAir && CategoryOf(item) != shelf && CanRehome(room, item)))
			.OrderBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
			.FirstOrDefault();
	}

	public static Point TileOf(Chest chest) => new(chest.x, chest.y);

	public static Item Deposit(Chest chest, Item incoming)
	{
		contentCache.Clear();
		foreach (var held in chest.item.Where(held => held != null && !held.IsAir && held.type == incoming.type && held.stack < held.maxStack))
		{
			if (!ItemLoader.CanStack(held, incoming))
				continue;
			int moved = Math.Min(held.maxStack - held.stack, incoming.stack);
			held.stack += moved;
			incoming.stack -= moved;
			if (incoming.stack <= 0)
				return new Item();
		}
		for (int slot = 0; slot < chest.item.Length; slot++)
		{
			if (chest.item[slot] != null && !chest.item[slot].IsAir)
				continue;
			chest.item[slot] = incoming.Clone();
			return new Item();
		}
		return incoming;
	}

	public static int Withdraw(Player avatar, Chest chest, int itemType, int amount)
	{
		contentCache.Clear();
		int taken = 0;
		for (int slot = 0; slot < chest.item.Length && taken < amount; slot++)
		{
			var held = chest.item[slot];
			if (held == null || held.IsAir || held.type != itemType)
				continue;
			int portion = Math.Min(held.stack, amount - taken);
			var moving = held.Clone();
			moving.stack = portion;
			var leftover = Inventory.Add(avatar, moving);
			int moved = portion - (leftover.IsAir ? 0 : leftover.stack);
			held.stack -= moved;
			taken += moved;
			if (held.stack <= 0)
				chest.item[slot] = new Item();
			if (!leftover.IsAir)
				break;
		}
		return taken;
	}
}
