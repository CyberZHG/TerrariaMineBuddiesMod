using MineBuddies.Common.Input;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Content.Items;

// The player's handle on whole-squad engineering jobs: a swing opens the command panel,
// where they pick a job (dig to a cavity or the edge, run a platform, drop a rope) and a
// direction, or flip the standing Work/Hold and no-dig/no-place orders. Crafted from a
// single wood at a work bench.
public sealed class CommandersBaton : ModItem
{
	public override void SetDefaults()
	{
		Item.useStyle = ItemUseStyleID.Swing;
		Item.useTime = 18;
		Item.useAnimation = 18;
		Item.autoReuse = false;
		Item.UseSound = SoundID.Item1;
		Item.width = 24;
		Item.height = 28;
		Item.rare = ItemRarityID.Green;
		Item.value = Item.buyPrice(silver: 50);
		Item.useTurn = true;
	}

	public override bool? UseItem(Player player)
	{
		if (player.whoAmI == Main.myPlayer && !Main.dedServ)
			SquadCommandUI.Toggle(player);
		return true;
	}

	public override void AddRecipes()
	{
		CreateRecipe()
			.AddIngredient(ItemID.Wood, 1)
			.AddTile(TileID.WorkBenches)
			.Register();
	}
}
