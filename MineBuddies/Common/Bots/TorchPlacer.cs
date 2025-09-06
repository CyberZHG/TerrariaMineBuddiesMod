using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots;

public static class TorchPlacer
{
	const int SearchHalfWidth = 18;
	const int SearchHalfHeight = 12;

	static readonly Point[] CandidateOffsets =
	{
		new(0, 1), new(-1, 1), new(1, 1), new(0, -1), new(0, 0), new(-1, -1), new(1, -1), new(-1, 0), new(1, 0), new(0, -2)
	};

	public static void LightUpIfDark(Bot bot)
	{
		var center = bot.CenterTile;
		int keep = TorchesToKeep(bot, center);
		if (keep < 0 || HasLightNearby(center))
			return;
		bool underwater = bot.Npc?.wet == true;
		var torches = Inventory.Items(bot.Avatar)
			.Where(item => item.createTile >= 0 && TileID.Sets.Torch[item.createTile] && (!underwater || Planning.WaterproofTorchGoal.Torches.Contains(item.type)))
			.ToList();
		var torch = torches
			.OrderBy(item => Planning.WaterproofTorchGoal.Torches.Contains(item.type) != underwater)
			.ThenByDescending(item => item.stack)
			.FirstOrDefault();
		if (torch == null || torches.Sum(item => item.stack) <= keep)
			return;
		foreach (var offset in CandidateOffsets)
		{
			var spot = new Point(center.X + offset.X, center.Y + offset.Y);
			// Never light a tile a storage piece (platform, block, or furniture) is planned
			// to occupy — a torch there blocks the piece from going down (and gets dug up
			// again later).
			if (Building.StorageBase.IsReservedSpot(spot.X, spot.Y))
				continue;
			if (!Main.tile[spot.X, spot.Y].HasTile && bot.Hands.Place(torch, spot))
			{
				BotDiagnostics.Log(bot, $"placed torch at {spot}");
				return;
			}
		}
	}

	const int BulbRingReach = 12;

	// A Plantera's Bulb the buddy passes close to gets ringed with torches so the player
	// spots it (and so it is lit for the fight). One torch per call, filling the ring over
	// a few passes; places only where a torch can actually attach.
	public static void MarkBulbNearby(Bot bot)
	{
		if (!bot.Hands.Ready)
			return;
		var torch = Inventory.Items(bot.Avatar).FirstOrDefault(item => item.createTile >= 0 && TileID.Sets.Torch[item.createTile]);
		if (torch == null)
			return;
		var center = bot.CenterTile;
		for (int dy = -BulbRingReach; dy <= BulbRingReach; dy++)
			for (int dx = -BulbRingReach; dx <= BulbRingReach; dx++)
			{
				int x = center.X + dx, y = center.Y + dy;
				if (WorldGen.InWorld(x, y, 5) && Main.tile[x, y].HasTile && Main.tile[x, y].TileType == TileID.PlanteraBulb
					&& RingBulbWithTorch(bot, torch, x, y))
					return;
			}
	}

	static bool RingBulbWithTorch(Bot bot, Item torch, int bx, int by)
	{
		for (int x = bx - 1; x <= bx + 2; x++)
			for (int y = by - 1; y <= by + 2; y++)
			{
				bool onBulb = x >= bx && x <= bx + 1 && y >= by && y <= by + 1;
				var spot = new Point(x, y);
				if (!onBulb && !Main.tile[x, y].HasTile && bot.Hands.CanPlaceAt(torch, spot) && bot.Hands.Place(torch, spot))
				{
					BotDiagnostics.Log(bot, $"ringed a Plantera's Bulb at {bx},{by} with a torch");
					return true;
				}
			}
		return false;
	}

	const int BelowGroundTiles = 3;
	const int BaseLightMargin = 40;
	const int CaveTorchesKept = 0;
	const int AmbientTorchesKept = 10;

	static int TorchesToKeep(Bot bot, Point center)
	{
		if (center.Y >= Main.worldSurface)
			return CaveTorchesKept;
		if (center.Y > World.TileQuery.SurfaceY(center.X) + BelowGroundTiles)
			return AmbientTorchesKept;
		var settlement = bot.Faction.Settlement;
		bool nearBaseAtNight = !Main.dayTime && settlement != null && center.X >= settlement.Left - BaseLightMargin && center.X <= settlement.Right + BaseLightMargin;
		return nearBaseAtNight ? AmbientTorchesKept : -1;
	}

	static readonly HashSet<int> LightFixtures = new()
	{
		TileID.Campfire, TileID.Candles, TileID.Chandeliers, TileID.HangingLanterns, TileID.Lamps, TileID.Candelabras, TileID.PlatinumCandle, TileID.PlatinumCandelabra
	};

	static bool IsLightSource(int tileType) => TileID.Sets.Torch[tileType] || LightFixtures.Contains(tileType);

	static bool HasLightNearby(Point center)
	{
		for (int x = center.X - SearchHalfWidth; x <= center.X + SearchHalfWidth; x++)
		{
			for (int y = center.Y - SearchHalfHeight; y <= center.Y + SearchHalfHeight; y++)
			{
				if (!WorldGen.InWorld(x, y, 2))
					continue;
				var tile = Main.tile[x, y];
				if (tile.HasTile && IsLightSource(tile.TileType))
					return true;
			}
		}
		return false;
	}
}
