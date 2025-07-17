using Terraria.ModLoader.IO;

namespace MineBuddies.Common.Config;

public sealed record WorldBuddySettings(int BuddiesPerPlayer, int BuddiesOnMap)
{
	public const int MaxBuddiesPerSide = 54;
	public const int MaxBuddiesTotal = MaxBuddiesPerSide * 2;

	// Each world keeps its own counts; a fresh world starts empty rather than
	// inheriting whatever the (game-global) config was last set to.
	public static WorldBuddySettings Default => new(0, 0);

	public TagCompound Save() => new()
	{
		["perPlayer"] = BuddiesPerPlayer,
		["onMap"] = BuddiesOnMap
	};

	public static WorldBuddySettings Load(TagCompound tag) =>
		new(tag.GetInt("perPlayer"), tag.GetInt("onMap"));
}
