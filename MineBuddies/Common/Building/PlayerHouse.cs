using System.Collections.Generic;
using MineBuddies.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Building;

// Keeps buddies out of the player's own houses. Vanilla already ships a house
// validator — WorldGen.StartRoomCheck(x, y) returns whether (x, y) sits in a sealed,
// wall-backed room and fills WorldGen.roomX1..roomY2 with that room's bounds — so when
// a tile is backed by house walls we run it (cached) and, if the room is not one the
// buddies themselves built, treat the whole room plus its one-tile shell as off-limits:
// buddies will not mine it and will not place anything inside it.
//
// The check is kept cheap for the common case: the vast majority of tiles (open world,
// underground rock) carry no house wall, so a 3x3 wall scan rejects them before any
// room check runs. Found rooms are cached as rectangles and non-room tiles are remembered
// as misses, so after warm-up repeated queries near a house are just rectangle tests.
public static class PlayerHouse
{
	const int CacheTicks = 600;
	const int MaxRooms = 48;
	const int ProbeRadius = 3;

	static readonly List<(uint tick, Rectangle rect)> rooms = new();
	static readonly Dictionary<Point, uint> misses = new();

	public static void Reset()
	{
		rooms.Clear();
		misses.Clear();
	}

	public static bool Protects(int x, int y)
	{
		Prune();
		// Cheap reject: a tile not behind/beside house walls cannot be inside a sealed
		// house, and the vast majority of tiles fall out here before any room work.
		if (!NearHouseWall(x, y))
			return false;
		// A tile that belongs to one of our own structures is never treated as a player's
		// — the builders must stay free to work it — even if a cached player-room rect
		// (inflated by its shell) happens to clip it where a house abuts the base.
		if (OursAt(x, y) || HouseInspector.IsProtected(x, y))
			return false;
		foreach (var (_, rect) in rooms)
			if (rect.Contains(x, y))
				return true;
		if (misses.TryGetValue(new Point(x, y), out uint at) && Main.GameUpdateCount - at < CacheTicks)
			return false;
		if (Probe(x, y) is Rectangle found)
		{
			if (rooms.Count >= MaxRooms)
				rooms.RemoveAt(0);
			rooms.Add((Main.GameUpdateCount, found));
			return found.Contains(x, y);
		}
		misses[new Point(x, y)] = Main.GameUpdateCount;
		return false;
	}

	static void Prune()
	{
		rooms.RemoveAll(entry => Main.GameUpdateCount - entry.tick > CacheTicks);
	}

	// Look for an open, house-walled tile within a small radius and run the vanilla room
	// check from it. On success, return the room's bounds grown by one tile so the shell
	// (the solid blocks and the door frames around the room) is protected too.
	static Rectangle? Probe(int x, int y)
	{
		for (int dy = -ProbeRadius; dy <= ProbeRadius; dy++)
			for (int dx = -ProbeRadius; dx <= ProbeRadius; dx++)
			{
				int px = x + dx, py = y + dy;
				if (!WorldGen.InWorld(px, py, 10))
					continue;
				var tile = Main.tile[px, py];
				if (tile.HasTile && Main.tileSolid[tile.TileType] && !Main.tileSolidTop[tile.TileType])
					continue;
				if (tile.WallType <= WallID.None || !Main.wallHouse[tile.WallType])
					continue;
				bool valid;
				using (Perf.Measure(PerfSection.HouseQueries))
					valid = WorldGen.StartRoomCheck(px, py);
				if (!valid)
					continue;
				int rx1 = WorldGen.roomX1, rx2 = WorldGen.roomX2, ry1 = WorldGen.roomY1, ry2 = WorldGen.roomY2;
				if (OursAt((rx1 + rx2) / 2, (ry1 + ry2) / 2))
					return null;
				return new Rectangle(rx1 - 1, ry1 - 1, rx2 - rx1 + 3, ry2 - ry1 + 3);
			}
		return null;
	}

	static bool NearHouseWall(int x, int y)
	{
		for (int dy = -1; dy <= 1; dy++)
			for (int dx = -1; dx <= 1; dx++)
			{
				if (!WorldGen.InWorld(x + dx, y + dy, 2))
					continue;
				var tile = Main.tile[x + dx, y + dy];
				if (tile.WallType > WallID.None && Main.wallHouse[tile.WallType])
					return true;
			}
		return false;
	}

	static bool OursAt(int x, int y)
	{
		if (StorageBase.Contains(x, y))
			return true;
		foreach (var faction in BotWorldSystem.Factions)
			if (faction.Settlement is { } settlement && settlement.Contains(x, y))
				return true;
		return false;
	}
}
