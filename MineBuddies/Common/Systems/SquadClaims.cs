using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Systems;

// A light reservation table so two buddies on the same squad job never fight over one tile.
// A claim goes stale on its own, so a buddy that dies or wanders off never locks a tile for
// good. Host-only (buddies run on the host).
public static class SquadClaims
{
	const uint StaleTicks = 180;

	static readonly Dictionary<int, (int botId, uint at)> claims = new();

	static int Key(Point tile) => tile.Y * Main.maxTilesX + tile.X;

	public static bool TakenByOther(Point tile, int botId)
	{
		int key = Key(tile);
		if (!claims.TryGetValue(key, out var held))
			return false;
		if (Main.GameUpdateCount - held.at > StaleTicks)
		{
			claims.Remove(key);
			return false;
		}
		return held.botId != botId;
	}

	public static void Claim(Point tile, int botId) => claims[Key(tile)] = (botId, Main.GameUpdateCount);

	public static void Release(Point tile) => claims.Remove(Key(tile));

	public static void Clear() => claims.Clear();
}
