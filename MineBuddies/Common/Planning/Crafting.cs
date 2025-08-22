using System.Linq;
using MineBuddies.Common.Bots;
using Terraria;

namespace MineBuddies.Common.Planning;

public static class Crafting
{
	public static bool HasIngredients(Player avatar, Recipe recipe) =>
		recipe.requiredItem.All(required => Inventory.CountAny(avatar, RecipeIndex.AcceptedTypes(recipe, required)) >= required.stack);

	public static bool HasStations(Player avatar, Recipe recipe) => recipe.requiredTile.All(tile => avatar.adjTile[tile]);

	public static bool TryCraft(Player avatar, Recipe recipe)
	{
		if (!HasIngredients(avatar, recipe) || !HasStations(avatar, recipe))
			return false;
		var crafted = recipe.createItem.Clone();
		crafted.Prefix(-1);
		// Only craft when the result actually fits in the buddy's own inventory. Dropping the
		// overflow on the ground would leave the buddy's crafted item lying at its feet for the
		// player to scoop up; a full buddy just waits until it has deposited and cleared room.
		if (!Inventory.HasRoomFor(avatar, crafted))
			return false;
		foreach (var required in recipe.requiredItem)
			Inventory.Consume(avatar, RecipeIndex.AcceptedTypes(recipe, required), required.stack);
		Inventory.Add(avatar, crafted);
		return true;
	}
}
