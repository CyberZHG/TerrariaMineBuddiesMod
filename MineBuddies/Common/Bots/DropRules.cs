using System.Collections.Generic;
using MineBuddies.Common.Bosses;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots;

// Keeps buddies out of the player's loot. Anything a player is still
// standing next to — a monster they just killed, a block they just knocked off,
// a vein they are mining — is left alone. Boss drops are held back further: the
// nearest player must leave a wide radius and stay gone for a while first.
public static class DropRules
{
	const float PlayerClaimRange = 16f * 18f;
	// A player whose inventory is full cannot pick the item up anyway, so their claim
	// shrinks to this and buddies may scoop loot much closer to them.
	const float FullPlayerClaimRange = 16f * 4f;
	const float BossClaimRange = 16f * 120f;
	const uint BossGraceTicks = 30 * 60;

	static readonly Dictionary<int, uint> bossDropFarSince = new();

	public static bool MayGrab(Bot bot, Item item, int itemIndex)
	{
		if (IsBossDrop(item))
			return BossDropReady(itemIndex, NearestPlayerDistance(item.Center));
		bossDropFarSince.Remove(itemIndex);
		return !ReservedForPlayer(item.Center, item);
	}

	// Ordinary loot is left for any player standing near it, so they get first pick —
	// except a player with a full inventory (reach shrinks to FullPlayerClaimRange), or a
	// permanent-boost item a maxed player can no longer use (then they do not claim it).
	static bool ReservedForPlayer(Vector2 where, Item item)
	{
		foreach (var player in Main.player)
		{
			if (!player.active || player.dead || !PlayerWantsItem(player, item))
				continue;
			float claim = InventoryFull(player) ? FullPlayerClaimRange : PlayerClaimRange;
			if (Vector2.Distance(player.Center, where) <= claim)
				return true;
		}
		return false;
	}

	const int LifeCrystalCap = 400;
	const int LifeFruitCap = 500;

	// A Life Crystal is useless once a player is at the 400 cap, a Life Fruit once at 500,
	// so a maxed player no longer reserves them and buddies may grab/mine them freely.
	static bool PlayerWantsItem(Player player, Item item) => item.type switch
	{
		ItemID.LifeCrystal => player.statLifeMax2 < LifeCrystalCap,
		ItemID.LifeFruit => player.statLifeMax2 < LifeFruitCap,
		_ => true
	};

	static bool InventoryFull(Player player)
	{
		for (int slot = 0; slot < 50; slot++)
			if (player.inventory[slot] == null || player.inventory[slot].IsAir)
				return false;
		return true;
	}

	static bool BossDropReady(int itemIndex, float nearestPlayer)
	{
		if (nearestPlayer <= BossClaimRange)
		{
			bossDropFarSince.Remove(itemIndex);
			return false;
		}
		if (!bossDropFarSince.TryGetValue(itemIndex, out uint since))
		{
			bossDropFarSince[itemIndex] = Main.GameUpdateCount;
			return false;
		}
		return Main.GameUpdateCount - since > BossGraceTicks;
	}

	static bool IsBossDrop(Item item) => ItemID.Sets.BossBag[item.type] || BossDrops.SourceOf(item.type) != null;

	static float NearestPlayerDistance(Vector2 where)
	{
		float nearest = float.MaxValue;
		foreach (var player in Main.player)
		{
			if (!player.active || player.dead)
				continue;
			float distance = Vector2.Distance(player.Center, where);
			if (distance < nearest)
				nearest = distance;
		}
		return nearest;
	}
}
