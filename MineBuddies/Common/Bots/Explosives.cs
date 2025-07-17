using System.Linq;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Bots;

public sealed class Explosives
{
	const int MaxExplodablePick = 65;
	public const float SafeDistance = 16f * 7f;

	static readonly (int item, int radius)[] Charges =
	{
		(ItemID.Bomb, 4), (ItemID.StickyBomb, 4), (ItemID.BouncyBomb, 4),
		(ItemID.Dynamite, 7), (ItemID.StickyDynamite, 7), (ItemID.BouncyDynamite, 7)
	};

	readonly Bot bot;
	int projectileIndex = -1;
	int projectileIdentity;
	Point target;

	public Explosives(Bot bot) => this.bot = bot;

	public static bool IsExplosive(Item item) => Charges.Any(charge => charge.item == item.type);

	public bool Carries => Inventory.Items(bot.Avatar).Any(IsExplosive);

	Projectile Fused => projectileIndex >= 0 && Main.projectile[projectileIndex] is { active: true } projectile && projectile.identity == projectileIdentity ? projectile : null;

	public bool IsFused => Fused != null;

	public Vector2? BlastCenter => Fused?.Center;

	public static bool CanBlast(int x, int y)
	{
		if (!TileQuery.IsSolid(x, y) || TileQuery.InOcean(x, y))
			return false;
		int type = Main.tile[x, y].TileType;
		return !Main.tileFrameImportant[type] && !Main.tileDungeon[type] && TileLoader.CanExplode(x, y)
			&& Navigation.PickRequirement.MinimumPick(type, x, y) <= MaxExplodablePick
			&& (Main.hardMode || type != TileID.Hellstone)
			&& !Building.HouseInspector.IsProtected(x, y);
	}

	static bool SpareProtected(Point center, int radius)
	{
		for (int x = center.X - radius; x <= center.X + radius; x++)
		{
			for (int y = center.Y - radius; y <= center.Y + radius; y++)
			{
				if (WorldGen.InWorld(x, y, 2) && Main.tile[x, y].HasTile && Building.HouseInspector.IsProtected(x, y))
					return false;
			}
		}
		return true;
	}

	// Buddies never set off explosives. They are companions around the player's home
	// and a single misplaced blast can level a house, so they route around or give up
	// on tiles their pickaxe cannot break instead of blasting them. The whole throwing
	// path is intentionally gone; CanBlast/IsFused remain for the callers that gate on
	// them and simply always see "no blast".
	public bool Light(Point tile, bool spareProtected = true) => false;

	public void Tick()
	{
		if (projectileIndex >= 0 && Fused == null)
		{
			projectileIndex = -1;
			BotDiagnostics.Log(bot, $"bomb at {target} went off; the tile there is now {TileQuery.TypeAt(target)}");
			bot.Watchdog.RecordProgress();
		}
	}
}
