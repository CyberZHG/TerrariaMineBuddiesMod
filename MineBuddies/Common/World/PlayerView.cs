using System;
using MineBuddies.Common.Systems;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.World;

// Where real players can see. Used to keep a buddy's catch-up warp invisible: the
// buddy only warps while off every screen, and only onto a spot that is also off
// every screen. The half-extents are deliberately generous (well past a 4K screen)
// so nothing pops into view on a large monitor.
public static class PlayerView
{
	public const float HalfWidthPx = 1920f;  // ~120 tiles
	public const float HalfHeightPx = 1200f; // ~75 tiles

	// Bot avatars are Players parked in the high Main.player slots; only the real
	// connected players below that have a screen.
	static bool IsRealPlayer(Player player) =>
		player is { active: true } && player.whoAmI < BotWorldSystem.FirstAvatarSlot;

	public static bool Sees(Player player, Vector2 world) =>
		Math.Abs(world.X - player.Center.X) <= HalfWidthPx && Math.Abs(world.Y - player.Center.Y) <= HalfHeightPx;

	public static bool AnyoneSees(Vector2 world)
	{
		foreach (var player in Main.player)
		{
			if (IsRealPlayer(player) && Sees(player, world))
				return true;
		}
		return false;
	}

	// Is any real (connected) player within `pixels` of a world point? Avatars parked
	// in the high player slots don't count — they are the buddies themselves.
	public static bool AnyRealPlayerWithin(Vector2 world, float pixels)
	{
		float sq = pixels * pixels;
		foreach (var player in Main.player)
		{
			if (IsRealPlayer(player) && Vector2.DistanceSquared(player.Center, world) <= sq)
				return true;
		}
		return false;
	}
}
