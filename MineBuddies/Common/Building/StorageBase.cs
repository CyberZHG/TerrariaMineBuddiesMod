using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using Terraria.ModLoader.IO;

namespace MineBuddies.Common.Building;

public enum BuddyShelfCategory
{
	Weapons,
	Tools,
	Armor,
	Accessories,
	Ores,
	Critters,
	Furniture,
	Blocks,
	Potions,
	Ammo,
	Dyes,
	Bait,
	Materials,
	Misc
}

public enum BuildOpKind
{
	Block,
	Wall,
	Platform,
	Door,
	Chest,
	Sign,
	FreeChest,
	FreeSign
}

public readonly record struct BuildOp(BuildOpKind Kind, Point Tile, BuddyShelfCategory Category);

// The one storage base all buddies share. It sits on the surface to one side of
// the world spawn: a grey-brick shell with grey-brick-wall backing, divided by
// stone platform shelves into category rows of chests, a stone door on each side
// with five platforms outside, and a free-use chest + sign at one platform end.
// This module only describes the geometry and bookkeeping; StorageBuildTask lays
// the tiles one at a time using the buddy's hands.
public static class StorageBase
{
	public const int InteriorWidth = 22;
	public const int ShelfSpacing = 3;
	const int ExpansionShelves = 5;
	const int OutsidePlatforms = 5;
	const int SideGap = 4;

	public static int Shelves;
	public static int FreeChestSide = 1;

	// Build crew. When the player is at home, every free buddy may join building, so
	// the base is built by several at once. Each builder claims the op (tile) it is
	// about to lay so no two fight over the same piece; a claim must be refreshed each
	// tick it is held, and goes stale on its own if the builder wanders off or dies.
	static readonly HashSet<int> builders = new();
	static readonly Dictionary<Point, (int bot, uint at)> claims = new();
	const uint ClaimStaleTicks = 150;

	public static System.Collections.Generic.IReadOnlyCollection<int> Builders => builders;
	public static bool IsBuilder(int botId) => builders.Contains(botId);
	public static void JoinBuild(int botId) => builders.Add(botId);

	public static void ClaimOp(Point tile, int botId) => claims[tile] = (botId, Main.GameUpdateCount);

	public static void ReleaseOp(Point tile, int botId)
	{
		if (claims.TryGetValue(tile, out var c) && c.bot == botId)
			claims.Remove(tile);
	}

	public static bool ClaimedByOther(Point tile, int botId) =>
		claims.TryGetValue(tile, out var c) && c.bot != botId
		&& Main.GameUpdateCount - c.at <= ClaimStaleTicks
		&& BotWorldSystem.FindBot(c.bot) is { IsAlive: true };

	// Drop everything a buddy was holding when it stops building (or dies/leaves).
	public static void LeaveBuild(int botId)
	{
		builders.Remove(botId);
		foreach (var tile in claims.Where(kv => kv.Value.bot == botId).Select(kv => kv.Key).ToList())
			claims.Remove(tile);
	}

	// Storey 0 is the bottom shelf; the order runs most-used (lowest, easiest to reach for
	// a buddy and the categories it deposits/withdraws constantly) to least-used (highest).
	// Ores sit on the very bottom, crafting materials just above, then blocks and the
	// combat/fishing consumables, then the occasional gear, then decorative odds and ends.
	public static readonly BuddyShelfCategory[] RowCategories =
	{
		BuddyShelfCategory.Ores, BuddyShelfCategory.Materials, BuddyShelfCategory.Blocks, BuddyShelfCategory.Potions,
		BuddyShelfCategory.Ammo, BuddyShelfCategory.Bait, BuddyShelfCategory.Weapons, BuddyShelfCategory.Tools,
		BuddyShelfCategory.Armor, BuddyShelfCategory.Accessories, BuddyShelfCategory.Critters, BuddyShelfCategory.Dyes,
		BuddyShelfCategory.Furniture, BuddyShelfCategory.Misc
	};

	public static void Reset()
	{
		Shelves = RowCategories.Length;
		builders.Clear();
		claims.Clear();
	}

	// Add a `near-player` gate the build task shares: real players (not avatars) at
	// home, i.e. close to the world spawn or the storage base itself.
	public const int HomeReachTiles = 90;

	public static bool PlayerAtHome()
	{
		if (Systems.HeadlessTestMode.PretendPlayerHome)
			return true;
		var spawn = new Vector2(Main.spawnTileX * 16f, Main.spawnTileY * 16f);
		return World.PlayerView.AnyRealPlayerWithin(spawn, HomeReachTiles * 16f)
			|| World.PlayerView.AnyRealPlayerWithin(Center, HomeReachTiles * 16f);
	}

	// A generous home zone around the world spawn and the storage base. While the
	// player is inside it, buddies do not need to crowd around them (they potter about
	// the base instead of trailing), so it is wider than the build-crew's home reach.
	public const int HomeZoneTiles = 160;

	public static bool WithinHomeZone(Vector2 pos)
	{
		var spawn = new Vector2(Main.spawnTileX * 16f, Main.spawnTileY * 16f);
		return Vector2.Distance(pos, spawn) < HomeZoneTiles * 16f || Vector2.Distance(pos, Center) < HomeZoneTiles * 16f;
	}

	public static void Save(TagCompound tag)
	{
		tag["shelves"] = Shelves;
		tag["freeSide"] = FreeChestSide;
	}

	public static void Load(TagCompound tag)
	{
		if (tag.ContainsKey("shelves"))
			// Never below one shelf per category — an older save (or a base built before a
			// category was added) could hold fewer, leaving some item kinds no home. Clamp
			// up so the base grows to a shelf for every category.
			Shelves = System.Math.Max(tag.GetInt("shelves"), RowCategories.Length);
		if (tag.ContainsKey("freeSide"))
			FreeChestSide = tag.GetInt("freeSide");
	}

	static Point Anchor => BotWorldSystem.Group?.BaseTile ?? new Point(Main.spawnTileX, Main.spawnTileY);
	static int Side => BotWorldSystem.StorageSide == 0 ? 1 : BotWorldSystem.StorageSide;

	public static int FloorRow => Anchor.Y;
	public static int InteriorLeft => Side > 0 ? Anchor.X + SideGap : Anchor.X - SideGap - InteriorWidth + 1;
	public static int InteriorRight => InteriorLeft + InteriorWidth - 1;
	public static int CeilingRow => FloorRow - ShelfSpacing * Shelves;

	public static int ShelfFloorRow(int shelf) => FloorRow - ShelfSpacing * shelf;

	public static bool Contains(int x, int y) =>
		x >= InteriorLeft - 1 && x <= InteriorRight + 1 && y >= CeilingRow - 1 && y <= FloorRow + 1;

	public const int SpawnDigGuardRadius = 80;

	// The home around the world spawn is kept intact: buddies do not dig blocks
	// there on their own. The only exception is the storage base footprint, which
	// the builder is allowed to excavate and raise.
	public static bool IsSpawnProtected(int x, int y)
	{
		long dx = x - Main.spawnTileX, dy = y - Main.spawnTileY;
		return dx * dx + dy * dy <= (long)SpawnDigGuardRadius * SpawnDigGuardRadius && !Contains(x, y);
	}

	public static Rectangle Region => new(InteriorLeft - 1, CeilingRow - 1, InteriorWidth + 2, FloorRow - CeilingRow + 2);

	public static Vector2 Center => new((InteriorLeft + InteriorRight) / 2f * 16f, (CeilingRow + FloorRow) / 2f * 16f);

	public static bool WithinBuildReach(Vector2 from) => Vector2.Distance(from, Center) < 16f * 140f;

	// Every tile the finished base needs, laid out one storey at a time from the
	// ground up: a buddy standing on the storey below can reach the next storey's
	// frame, walls, shelf platform, signs and chests without ever climbing far —
	// so the base rises layer by layer and never needs scaffolding.
	public static IEnumerable<BuildOp> Operations()
	{
		int left = InteriorLeft, right = InteriorRight, floor = FloorRow, ceiling = CeilingRow;
		// The solid bottom floor.
		for (int x = left - 1; x <= right + 1; x++)
			yield return new BuildOp(BuildOpKind.Block, new Point(x, floor), BuddyShelfCategory.Misc);
		for (int storey = 0; storey < Shelves; storey++)
		{
			int below = ShelfFloorRow(storey);      // this storey stands on here
			int above = ShelfFloorRow(storey + 1);  // ...and is capped here (smaller Y)
			var category = RowCategories[System.Math.Min(storey, RowCategories.Length - 1)];
			// Side frame + background wall for this storey's rows, emitted bottom-to-top so
			// each wall is laid only once the row beneath it exists to back it (a wall is
			// never hung in mid-air, mirroring the vanilla placement rule).
			for (int y = below - 1; y >= above; y--)
			{
				bool doorway = y >= floor - 3 && y <= floor - 1;
				if (!doorway)
				{
					yield return new BuildOp(BuildOpKind.Block, new Point(left - 1, y), BuddyShelfCategory.Misc);
					yield return new BuildOp(BuildOpKind.Block, new Point(right + 1, y), BuddyShelfCategory.Misc);
				}
				for (int x = left; x <= right; x++)
					yield return new BuildOp(BuildOpKind.Wall, new Point(x, y), BuddyShelfCategory.Misc);
			}
			// The shelf platform that caps this storey (the top storey is capped by
			// the ceiling blocks below instead), stood on to build the next storey.
			// The ground storey's cap doubles as the top of the two doors, so its two
			// end tiles (directly above each door) are left out — otherwise the door
			// has no empty tile to swing into and can never open inward.
			if (storey < Shelves - 1)
				for (int x = left; x <= right; x++)
				{
					if (storey == 0 && (x == left || x == right))
						continue;
					yield return new BuildOp(BuildOpKind.Platform, new Point(x, above), BuddyShelfCategory.Misc);
				}
			// The ground storey's door + outside walkway + the shared "free" donation
			// chest are emitted before the interior shelving so the very first chest the
			// player supplies becomes the donation box rather than a storage shelf.
			if (storey == 0)
			{
				// The door sits in the bottom storey's wall gap (3 tiles tall; its top is
				// three rows above the floor it stands on).
				yield return new BuildOp(BuildOpKind.Door, new Point(left - 1, floor - 3), BuddyShelfCategory.Misc);
				yield return new BuildOp(BuildOpKind.Door, new Point(right + 1, floor - 3), BuddyShelfCategory.Misc);
				// The outside walkway is level with the interior floor so buddies step
				// straight out of the doorway onto it.
				foreach (var (side, originX) in new[] { (-1, left - 2), (1, right + 2) })
					for (int i = 0; i < OutsidePlatforms; i++)
						yield return new BuildOp(BuildOpKind.Platform, new Point(originX + side * i, floor), BuddyShelfCategory.Misc);
				// The free chest + sign stand on the outside walkway (at floor level). The
				// sign sits two tiles toward the base from the 2-wide chest so the two never
				// overlap (they used to share a column, so whichever placed first blocked the
				// other and the donation chest was never built).
				int freeOriginX = FreeChestSide > 0 ? right + OutsidePlatforms : left - 1 - OutsidePlatforms;
				yield return new BuildOp(BuildOpKind.FreeChest, new Point(freeOriginX, floor - 2), BuddyShelfCategory.Misc);
				yield return new BuildOp(BuildOpKind.FreeSign, new Point(freeOriginX - 2 * FreeChestSide, floor - 2), BuddyShelfCategory.Misc);
			}
			// This storey's category signs and chests. They are 2 tiles tall and rest
			// on the floor below, so their top-left tile is two rows above it. The two
			// lowest storeys hold their furniture one tile in from each side: the ground
			// storey so the doors swing inward without knocking it off, and the second
			// storey because that storey's floor (the cap above) is missing its two end
			// tiles for the doors, so nothing may rest on those columns.
			int fLeft = storey <= 1 ? left + 1 : left;
			int fRight = storey <= 1 ? right - 1 : right;
			yield return new BuildOp(BuildOpKind.Sign, new Point(fLeft, below - 2), category);
			yield return new BuildOp(BuildOpKind.Sign, new Point(fRight - 1, below - 2), category);
			for (int x = fLeft + 2; x <= fRight - 3; x += 2)
				yield return new BuildOp(BuildOpKind.Chest, new Point(x, below - 2), category);
		}
		// The solid top cap.
		for (int x = left - 1; x <= right + 1; x++)
			yield return new BuildOp(BuildOpKind.Block, new Point(x, ceiling - 1), BuddyShelfCategory.Misc);
	}

	public static bool IsSatisfied(BuildOp op)
	{
		var tile = Main.tile[op.Tile.X, op.Tile.Y];
		return op.Kind switch
		{
			// The shell is gray brick and gray brick wall (not stone), so a stone or
			// natural block/wall left over counts as unbuilt and gets converted — except
			// right beside an existing door: rebuilding the block below or above a door (or
			// the wall behind it) makes vanilla drop the door, so a solid tile touching a
			// door is left as-is (a small stone border round each doorway, doors kept).
			BuildOpKind.Block => tile.HasTile && (tile.TileType == TileID.GrayBrick || DoorNear(op.Tile)),
			BuildOpKind.Wall => tile.WallType != WallID.None && (tile.WallType == WallID.GrayBrick || DoorNear(op.Tile)),
			BuildOpKind.Platform => tile.HasTile && Main.tileSolidTop[tile.TileType],
			BuildOpKind.Door => DoorNear(op.Tile),
			BuildOpKind.Chest or BuildOpKind.FreeChest => ChestNear(op.Tile),
			// A category sign must also read the right label, so if the shelf order changes
			// the signs are re-written to match (not just "a sign exists").
			BuildOpKind.Sign => SignReads(op.Tile, SignText(op.Category)),
			BuildOpKind.FreeSign => SignReads(op.Tile, FreeSignText()),
			_ => true
		};
	}

	static bool DoorNear(Point tile)
	{
		for (int y = tile.Y - 1; y <= tile.Y + 1; y++)
		{
			for (int x = tile.X - 1; x <= tile.X + 1; x++)
			{
				var t = Main.tile[x, y];
				if (t.HasTile && t.TileType is TileID.ClosedDoor or TileID.OpenDoor)
					return true;
			}
		}
		return false;
	}

	static bool ChestNear(Point tile) => FindChest(tile) != null;
	static bool SignNear(Point tile) => FindSign(tile.X, tile.Y) >= 0;

	static bool SignReads(Point tile, string expected)
	{
		int id = FindSign(tile.X, tile.Y);
		return id >= 0 && Main.sign[id] is { } sign && sign.text == expected;
	}

	public static Chest FindChest(Point tile)
	{
		for (int dx = 0; dx <= 1; dx++)
		{
			for (int dy = -1; dy <= 0; dy++)
			{
				int index = Chest.FindChest(tile.X + dx, tile.Y + dy);
				if (index >= 0)
					return Main.chest[index];
			}
		}
		return null;
	}

	public static int FindSign(int x, int y)
	{
		for (int dx = 0; dx <= 1; dx++)
		{
			for (int dy = -1; dy <= 0; dy++)
			{
				int index = Sign.ReadSign(x + dx, y + dy, true);
				if (index >= 0)
					return index;
			}
		}
		return -1;
	}

	public static BuildOp? NextMissing()
	{
		foreach (var op in Operations())
		{
			if (!IsSatisfied(op))
				return op;
		}
		return null;
	}

	public static bool IsComplete() => NextMissing() == null;

	// The free/donation chest sits on the outside walkway, deliberately outside the
	// interior `Contains` region so it is never treated as storage (never stored into or
	// tidied). But that also left it unprotected from the chest-looter, which emptied it
	// and carried the container home on a loop — so it never stayed placed. This marks its
	// 2x2 footprint so the looter leaves the container standing (it may still take the
	// items the player donated into it).
	public static bool IsDonationChest(int x, int y)
	{
		int freeOriginX = FreeChestSide > 0 ? InteriorRight + OutsidePlatforms : InteriorLeft - 1 - OutsidePlatforms;
		return x >= freeOriginX && x <= freeOriginX + 1 && y >= FloorRow - 2 && y <= FloorRow - 1;
	}

	// A tile a planned foreground piece occupies — a platform, block, or a chest/sign/
	// door footprint (background walls excluded, a torch does not block those). Transient
	// placers, the torch lighter especially, check this so they never squat a build spot
	// and keep a platform or furniture from going down there. A spot that is already built
	// holds a tile, so the torch lighter's own "empty tile only" test skips it anyway —
	// this guards the still-empty reserved spots.
	public static bool IsReservedSpot(int x, int y)
	{
		foreach (var op in Operations())
		{
			if (op.Kind == BuildOpKind.Wall)
				continue;
			int width = op.Kind == BuildOpKind.Door ? 1 : op.Kind is BuildOpKind.Chest or BuildOpKind.FreeChest or BuildOpKind.Sign or BuildOpKind.FreeSign ? 2 : 1;
			int height = op.Kind == BuildOpKind.Door ? 3 : op.Kind is BuildOpKind.Chest or BuildOpKind.FreeChest or BuildOpKind.Sign or BuildOpKind.FreeSign ? 2 : 1;
			if (x >= op.Tile.X && x < op.Tile.X + width && y >= op.Tile.Y && y < op.Tile.Y + height)
				return true;
		}
		return false;
	}

	public static BuddyShelfCategory CategoryOfChest(Chest chest)
	{
		int shelf = (FloorRow - chest.y) / ShelfSpacing;
		return shelf >= 0 && shelf < RowCategories.Length ? RowCategories[shelf] : BuddyShelfCategory.Misc;
	}

	// When every chest is full and there is nothing left to stack, lift the roof
	// and add another block of shelves (strip the roof, raise 5 rows, then re-cap).
	// Grow the shelves before they are packed solid (not only at zero free slots), so there is
	// always somewhere for buddies to offload — a base jammed completely full left buddies hauling
	// surplus around with nowhere to put it.
	const int ExpandBelowFreeSlots = 12;
	public static bool NeedsExpansion() => IsComplete() && BaseStorage.FreeSlots(BotWorldSystem.Group) < ExpandBelowFreeSlots;

	public static void Expand() => Shelves += ExpansionShelves;

	public static string SignText(BuddyShelfCategory category) =>
		Language.GetTextValue($"Mods.MineBuddies.Storage.{CategoryKey(category)}");

	public static string FreeSignText() => Language.GetTextValue("Mods.MineBuddies.Storage.FreeChestSign");

	static string CategoryKey(BuddyShelfCategory category) => category.ToString();

	// Sort by the fields vanilla already exposes on an item. The categories above
	// are a superset of the user's examples; adjust freely as new fields matter.
	public static BuddyShelfCategory Classify(Item item)
	{
		if (item.dye > 0 || item.hairDye > 0)
			return BuddyShelfCategory.Dyes;
		if (item.bait > 0)
			return BuddyShelfCategory.Bait;
		if (item.accessory)
			return BuddyShelfCategory.Accessories;
		if (item.pick > 0 || item.axe > 0 || item.hammer > 0 || item.fishingPole > 0 || item.tileWand > 0)
			return BuddyShelfCategory.Tools;
		if (item.headSlot >= 0 || item.bodySlot >= 0 || item.legSlot >= 0)
			return BuddyShelfCategory.Armor;
		if (item.ammo > AmmoID.None && item.damage > 0)
			return BuddyShelfCategory.Ammo;
		if (item.damage > 0 && item.useStyle != ItemUseStyleID.None)
			return BuddyShelfCategory.Weapons;
		if (item.createTile == TileID.MetalBars || (item.createTile >= 0 && (TileID.Sets.Ore[item.createTile] || item.createTile == TileID.ExposedGems)))
			return BuddyShelfCategory.Ores;
		if (item.makeNPC > 0 || (item.createTile >= 0 && (TileID.Sets.TreeSapling[item.createTile] || Main.tileCut[item.createTile])))
			return BuddyShelfCategory.Critters;
		if (item.createTile >= 0 && (TileID.Sets.RoomNeeds.CountsAsDoor.Contains(item.createTile) || TileID.Sets.RoomNeeds.CountsAsChair.Contains(item.createTile)
			|| TileID.Sets.RoomNeeds.CountsAsTorch.Contains(item.createTile) || item.paint > 0 || Main.tileFrameImportant[item.createTile]))
			return BuddyShelfCategory.Furniture;
		if (item.createTile >= 0 && Main.tileSolid[item.createTile] && !Main.tileSolidTop[item.createTile])
			return BuddyShelfCategory.Blocks;
		if (item.potion || item.healLife > 0 || item.healMana > 0 || item.buffType > 0)
			return BuddyShelfCategory.Potions;
		if (item.material)
			return BuddyShelfCategory.Materials;
		return BuddyShelfCategory.Misc;
	}
}
