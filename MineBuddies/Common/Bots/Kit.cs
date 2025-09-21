using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using MineBuddies.Common.Building;
using MineBuddies.Common.Planning;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots;

public static class Kit
{
	public const int TorchReserve = 30;
	const int RopeReserve = 60;
	const int PlatformReserve = 20;

	public static List<Item> ItemsToStore(Bot bot)
	{
		var avatar = bot.Avatar;
		// One of every role the buddy must always carry: the better one of
		// each kind stays, lower-tier duplicates fall through to storage below.
		var essentials = new HashSet<Item>
		{
			bot.Hands.BestPickaxe,
			bot.Hands.BestHammer,
			bot.Hands.BestAxe,
			BestBugNet(bot),
			BestFishingPole(bot),
			bot.Hands.BestWeapon(),
			BackupMelee(bot),
			BestOfKind(bot, GearKind.RangedWeapon),
			BestOfKind(bot, GearKind.MagicWeapon),
			BestOfKind(bot, GearKind.SummonWeapon),
			Inventory.Items(avatar).FirstOrDefault(item => item.type == ItemID.Chest),
			Inventory.Items(avatar).FirstOrDefault(item => item.type == ItemID.Sign),
			Inventory.Items(avatar).Where(item => Equipment.PowerOf(item, GearKind.Hook) > 0).MaxBy(item => Equipment.PowerOf(item, GearKind.Hook))
		};
		var plannedTypes = bot.Brain.PlannedItemTypes;
		bool bridgeKit = BridgeKitGoal.Gathering(bot);
		int ammoType = Inventory.Items(avatar).Where(BotHands.IsRangedWeapon).Select(weapon => weapon.useAmmo).FirstOrDefault();
		var keptByReserve = new Dictionary<int, int>();
		int ammoKept = 0;
		var fixtures = Inventory.Items(avatar).Where(IsFixture).GroupBy(FixtureKind).Select(group => group.MaxBy(item => item.stack)).ToHashSet();
		bool roomy = Inventory.UsedSlots(avatar) <= Inventory.MainSlots - HobbyFreeSlots;
		bool summoner = BossGoal.IsSummoner(bot);
		// At the base, re-withdrawing is free, so a buddy keeps only its working kit and shelves
		// everything else: the "don't re-store what I just withdrew" grace (a 5-minute hold that
		// otherwise leaves a buddy standing by the shelves with a bag full of stuff it already took
		// out) is dropped here, so it travels lean instead of hoarding leftovers at home.
		bool atBase = NearBase(bot);
		var toStore = new List<Item>();
		foreach (var item in Inventory.Items(avatar).ToList())
		{
			bool keep = essentials.Contains(item)
				|| item.IsACoin
				|| (item.potion && item.healLife > 0)
				|| (StatBoosters.IsBooster(item.type) && StatBoosters.KeepsForSelf(bot, item.type))
				|| (ammoType > 0 && item.ammo == ammoType && WithinAmmoReserve(item, ref ammoKept))
				|| plannedTypes.Contains(item.type) // the ACTIVE craft's chain materials — keep so there's no store/withdraw churn
				|| item.type == ItemID.TeleportationPotion
				|| item.type == ItemID.TempleKey
				|| ItemID.Sets.OpenableBag[item.type] // keep boss/other bags so the buddy OPENS them at home, not shelve them unopened
				|| Tasks.BotTask.IsRecall(item)
				|| bridgeKit && BridgeKitGoal.IsKitItem(item) // an active bridge-kit gather
				|| WithinReserve(item, keptByReserve) // rope / platform / torch reserve
				// Everything below is kept only out in the FIELD; at the base it is all shelved so the
				// buddy travels lean (just the kit + whatever the active craft needs), and it is
				// re-fetched from the shelves when actually needed. This is what left bombs, doors,
				// summon materials and hobby loot sitting in bags next to the storage.
				|| !atBase && (
					Junk.IsBossSummon(item) && (summoner || item.questItem)
					|| summoner && BossPrep.IsSummonMaterial(bot, item.type)
					|| bot.RecentlyWithdrew(item.type)
					|| Explosives.IsExplosive(item)
					|| item.type == ItemID.Acorn
					|| fixtures.Contains(item)
					|| Tasks.DecorateTask.IsWantedDecor(bot, item)
					|| roomy && Tasks.NaturalistTask.StudiesCritters(bot) && item.makeNPC > 0
					|| roomy && Tasks.CollectorTask.CollectsArmor(bot) && (item.type == ItemID.Mannequin || !item.vanity && (item.headSlot >= 0 || item.bodySlot >= 0 || item.legSlot >= 0)));
			if (!keep || IsSurplusTreasure(bot, item))
				toStore.Add(item);
		}
		return toStore;
	}

	const int HotbarSlots = 10;
	const int HobbyFreeSlots = 12;

	const float NearBaseRange = 16f * 35f;

	static bool NearBase(Bot bot)
	{
		if (Vector2.Distance(bot.Center, bot.Faction.BaseCenter) < NearBaseRange)
			return true;
		foreach (var chest in BaseStorage.Chests(bot.Faction))
			if (Vector2.Distance(bot.Center, BaseStorage.TileOf(chest).ToWorldCoordinates()) < NearBaseRange)
				return true;
		return false;
	}

	static bool IsFixture(Item item) => Tasks.CraftTask.IsPortableStation(item) || Outpost.IsBed(item) || Outpost.IsDoor(item) || Outpost.IsHouseWall(item);

	static int FixtureKind(Item item) => item.createTile >= 0 ? item.createTile : -item.createWall;

	static Item BackupMelee(Bot bot) => BestOfKind(bot, GearKind.MeleeWeapon);

	static bool IsBugNet(Item item) => item.type is ItemID.BugNet or ItemID.GoldenBugNet;

	static Item BestBugNet(Bot bot) => Inventory.Items(bot.Avatar).Where(IsBugNet).MaxBy(item => item.type == ItemID.GoldenBugNet ? 1 : 0);

	static Item BestFishingPole(Bot bot) => Inventory.Items(bot.Avatar).Where(item => item.fishingPole > 0).MaxBy(item => item.fishingPole);

	static Item BestOfKind(Bot bot, GearKind kind) =>
		Inventory.Items(bot.Avatar).Where(item => Equipment.PowerOf(item, kind) > 0).MaxBy(item => Equipment.PowerOf(item, kind));

	public static void ArrangeHotbar(Bot bot)
	{
		var avatar = bot.Avatar;
		var bag = Inventory.Items(avatar);
		var wanted = new List<Item>
		{
			bot.Hands.BestPickaxe,
			bot.Hands.BestWeapon(),
			BackupMelee(bot),
			bot.Hands.BestAxe,
			bot.Hands.BestHammer,
			bag.FirstOrDefault(item => item.createTile >= 0 && TileID.Sets.Torch[item.createTile]),
			bag.FirstOrDefault(item => item.buffType > 0 && Main.lightPet[item.buffType]),
			bag.FirstOrDefault(item => item.buffType > 0 && Main.vanityPet[item.buffType]),
			bag.Where(item => item.potion && item.healLife > 0).MaxBy(item => item.healLife),
			bag.FirstOrDefault(item => item.type is ItemID.Rope or ItemID.WebRope)
		};
		int hotbar = 0;
		foreach (var item in wanted.Where(item => item != null && !item.IsAir).Distinct())
		{
			if (hotbar >= HotbarSlots)
				break;
			int slot = Inventory.FindSlot(avatar, item);
			if (slot < 0 || slot >= Inventory.MainSlotCount)
				continue;
			if (slot != hotbar)
				Utils.Swap(ref avatar.inventory[slot], ref avatar.inventory[hotbar]);
			hotbar++;
		}
	}

	public static bool IsSurplusTreasure(Bot bot, Item item)
	{
		if (bot.Brain.PlannedItemTypes.Contains(item.type))
			return false;
		if (Tasks.OpportunisticMineTask.GemDrops.ContainsValue(item.type))
			return Equipment.BestPower(bot.Avatar, GearKind.Hook) > 0;
		if (item.createTile < 0 || !Tasks.OpportunisticMineTask.OreTiers.TryGetValue(item.createTile, out int tier))
			return false;
		return tier < Tasks.OpportunisticMineTask.PickTier(bot.Hands.BestPickaxe?.pick ?? 0);
	}

	public static bool CarriesSurplusTreasure(Bot bot)
	{
		foreach (var item in Inventory.Items(bot.Avatar))
		{
			if (IsSurplusTreasure(bot, item))
				return true;
		}
		return false;
	}

	const int AmmoReserve = 400;

	static bool WithinAmmoReserve(Item item, ref int kept)
	{
		if (kept >= AmmoReserve)
			return false;
		kept += item.stack;
		return true;
	}

	static bool WithinReserve(Item item, Dictionary<int, int> keptByReserve)
	{
		int reserve = ReserveFor(item);
		if (reserve <= 0)
			return false;
		int category = item.createTile;
		keptByReserve.TryGetValue(category, out int kept);
		if (kept >= reserve)
			return false;
		keptByReserve[category] = kept + item.stack;
		return true;
	}

	static int ReserveFor(Item item)
	{
		if (item.createTile < 0)
			return 0;
		if (TileID.Sets.Torch[item.createTile])
			return TorchReserve;
		if (Main.tileRope[item.createTile])
			return RopeReserve;
		if (TileID.Sets.Platforms[item.createTile])
			return PlatformReserve;
		return 0;
	}

	public static HashSet<int> ComputePlannedItemTypes(Bot bot)
	{
		var types = new HashSet<int>(ProgressionPlanner.ChainItems);
		switch (bot.Brain.Plan)
		{
			case GatherStep gather:
				types.Add(gather.ItemType);
				break;
			case WithdrawStep withdraw:
				types.Add(withdraw.ItemType);
				break;
			case DeliverStep deliver:
				types.Add(deliver.ItemType);
				break;
			case PlaceStationStep place:
				types.Add(place.ItemType);
				break;
			case CraftStep craft:
				foreach (var required in craft.Recipe.requiredItem)
					types.UnionWith(RecipeIndex.AcceptedTypes(craft.Recipe, required));
				break;
		}
		if (bot.Faction.HouseDesign != null && HouseInspector.IsDesignatedBuilder(bot))
		{
			var materials = HouseInspector.MaterialsFor(bot.Faction);
			types.Add(materials.BlockItem);
			types.Add(materials.WallItem);
		}
		// A storage-base builder carries its own shell materials (stone it mines/withdraws, and the
		// gray brick / brick wall it crafts from it). Keep them so it doesn't re-shelve the stone the
		// instant it steps near the base — that churn (withdraw stone -> store stone -> walk to the
		// furnace empty -> can't craft -> repeat) left the base stuck with greyBrick=0 forever. Gate on
		// the bot ACTIVELY building right now (not the sticky builder flag), so a buddy re-filing a
		// misplaced stone block on a tidy run still shelves it instead of hoarding it.
		if (bot.Brain.Current is Tasks.StorageBuildTask)
		{
			types.Add(ItemID.StoneBlock);
			types.Add(ItemID.GrayBrick);
			types.Add(ItemID.GrayBrickWall);
			types.Add(ItemID.StonePlatform);
		}
		return types;
	}
}
