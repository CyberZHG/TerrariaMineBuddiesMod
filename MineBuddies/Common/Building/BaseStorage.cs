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

	public static void Reset() => chestCache.Clear();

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

	public static int Count(Faction faction, int itemType) =>
		Chests(faction).SelectMany(chest => chest.item).Where(item => item != null && item.type == itemType).Sum(item => item.stack);

	public static bool HasRoom(Faction faction) => Chests(faction).Any(chest => chest.item.Any(item => item == null || item.IsAir));

	public static int FreeSlots(Faction faction) => Chests(faction).Sum(chest => chest.item.Count(item => item == null || item.IsAir));

	public static int FullChestCount(Faction faction) => Chests(faction).Count(chest => chest.item.All(item => item != null && !item.IsAir));

	public static Chest ChestWith(Faction faction, int itemType, Vector2 near) => Chests(faction)
		.Where(chest => chest.item.Any(item => item != null && item.type == itemType))
		.OrderBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
		.FirstOrDefault();

	public static Chest ChestWithRoom(Faction faction, Vector2 near) => Chests(faction)
		.Where(chest => chest.item.Any(item => item == null || item.IsAir))
		.OrderBy(chest => Vector2.DistanceSquared(near, TileOf(chest).ToWorldCoordinates()))
		.FirstOrDefault();

	public static Point TileOf(Chest chest) => new(chest.x, chest.y);

	public static Item Deposit(Chest chest, Item incoming)
	{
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
