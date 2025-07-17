using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using Terraria.ID;

namespace MineBuddies.Common.Building;

public readonly record struct BillLine(BuildAction Placement, int ItemType, int Amount);

public static class ConstructionBill
{
	const int ScaffoldPlatforms = 20;

	static readonly BuildAction[] GatherOrder =
	{
		BuildAction.PlaceWall,
		BuildAction.PlaceDoor,
		BuildAction.PlaceTorch,
		BuildAction.PlaceTable,
		BuildAction.PlaceChair,
		BuildAction.PlaceBed,
		BuildAction.PlaceBlock,
		BuildAction.PlacePlatform
	};

	public static List<BillLine> For(HouseBlueprint structure, HouseDesign materials, Bot builder = null)
	{
		var operations = structure.PendingOperations(materials).ToList();
		var counts = operations
			.Select(operation => HouseMaterials.ReplacementFor(operation.Action))
			.Where(HouseMaterials.IsNeeded)
			.GroupBy(placement => placement)
			.ToDictionary(group => group.Key, group => group.Count());
		var bill = GatherOrder
			.Where(counts.ContainsKey)
			.Select(placement => new BillLine(placement, ItemFor(placement, materials, builder), counts[placement]))
			.ToList();
		if (operations.Any(operation => HouseMaterials.IsNeeded(operation.Action) && structure.IsOutOfReachFromFloor(operation.Tile)))
			bill.Insert(0, new BillLine(BuildAction.RemoveScaffold, builder == null ? ItemID.WoodPlatform : HouseMaterials.PlatformToObtain(builder), ScaffoldPlatforms));
		return bill;
	}

	static int ItemFor(BuildAction placement, HouseDesign materials, Bot builder) => builder == null
		? HouseMaterials.DefaultItem(placement, materials)
		: placement switch
		{
			BuildAction.PlaceBlock => HouseMaterials.BlockToObtain(builder, materials),
			BuildAction.PlaceWall => HouseMaterials.WallToObtain(builder, materials),
			BuildAction.PlacePlatform => HouseMaterials.PlatformToObtain(builder),
			_ => HouseMaterials.DefaultItem(placement, materials)
		};

	public static BillLine? FirstShortfall(Bot bot, List<BillLine> bill, HouseDesign materials)
	{
		foreach (var line in bill)
		{
			int onHand = line.Placement == BuildAction.RemoveScaffold
				? HouseMaterials.CountAvailable(bot.Avatar, BuildAction.PlacePlatform, materials)
				: HouseMaterials.CountAvailable(bot.Avatar, line.Placement, materials);
			int stored = line.Placement switch
			{
				BuildAction.PlaceBlock => materials.BlockItems.Sum(type => BaseStorage.Count(bot.Faction, type)),
				BuildAction.PlaceWall => materials.WallItems.Sum(type => BaseStorage.Count(bot.Faction, type)),
				_ => BaseStorage.Count(bot.Faction, line.ItemType)
			};
			if (onHand + stored < line.Amount)
				return line with { Amount = line.Amount - stored };
		}
		return null;
	}
}
