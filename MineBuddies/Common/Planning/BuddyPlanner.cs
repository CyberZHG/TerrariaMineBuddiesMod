using MineBuddies.Common.Bots;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Planning;

// The buddy upgrade planner. It reuses the reference mod's goal + acquisition
// logic, but only the parts that make sense for a companion: self-upgrades and
// restocking. It deliberately omits the settlement, housing and autonomous-boss
// goals (those assume a faction base), so it never touches bot.Faction.Settlement.
//
//   upgrade pickaxe/armor/weapon by crafting or pulling from the base,
//   reach the signature late-game kit (Terraspark, Ankh Shield, Cell Phone;
//       the Zenith falls out of the craftable-upgrade scan for melee buddies),
//   buy rope, potions and ammo from the right merchants,
//   keep waterproof torches, and basic torches to light the way.
public static class BuddyPlanner
{
	const int BasicTorchMinimum = 20;
	const int BasicTorchRestock = 60;

	static ProgressionGoal[] goals;

	static ProgressionGoal[] Goals() => goals ??= new ProgressionGoal[]
	{
		// While a squad build run is on, getting its planks/rope outranks routine upgrades.
		new SquadBuildMaterialGoal(),
		new CraftableUpgradeGoal(),
		new OwnGoal(ItemID.TerrasparkBoots),
		new OwnGoal(ItemID.AnkhShield),
		new OwnGoal(ItemID.CellPhone),
		new HealingPotionGoal(),
		new RopeGoal(),
		new AmmoGoal(),
		new WaterproofTorchGoal(),
		// At base, keep a reserve of non-wood platforms and rope ready for the next build job.
		new BuildReserveGoal()
	};

	public static void Reset() => goals = null;

	static CraftStep PickaxeUpgrade(Bot bot)
	{
		foreach (var recipe in CraftableUpgradeGoal.GearRecipes())
		{
			var made = recipe.createItem;
			if (made.pick > 0 && Crafting.HasIngredients(bot.Avatar, recipe)
				&& Equipment.PowerOf(made, GearKind.Pickaxe) > Equipment.BestPower(bot.Avatar, GearKind.Pickaxe))
				return new CraftStep(recipe);
		}
		return null;
	}

	public static PlanStep NextStep(Bot bot, out ProgressionGoal source)
	{
		source = null;
		// The pickaxe is upgraded before anything else.
		if (PickaxeUpgrade(bot) is CraftStep pickCraft)
			return pickCraft;
		foreach (var goal in Goals())
		{
			if (!goal.AppliesTo(bot) || goal.IsMet(bot))
				continue;
			var step = goal.Plan(bot);
			if (step is not (IdleStep or BlockedStep))
			{
				source = goal;
				return step;
			}
		}
		if (Inventory.Count(bot.Avatar, ItemID.Torch) < BasicTorchMinimum)
		{
			var torches = ProgressionPlanner.Obtain(bot, ItemID.Torch, BasicTorchRestock);
			if (torches is not (IdleStep or BlockedStep))
				return torches;
		}
		return PlanStep.Idle;
	}
}
