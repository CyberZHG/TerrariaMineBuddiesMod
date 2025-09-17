using MineBuddies.Common.Systems;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Bots;

public static class Bags
{
	// Set while a buddy is opening a bag, so BagLootToInventory can send the loot straight into its
	// bag instead of letting it drop on the ground for it to then scoop up.
	public static Bot OpeningFor { get; private set; }

	public static void OpenOneAtHome(Bot bot)
	{
		var tile = bot.CenterTile;
		// Open bags once the buddy is home: inside a finished base room, OR just within the storage
		// base / home zone. The looser home check matters while the base is still being built (no
		// enclosed room yet) — otherwise boss bags the buddy earned pile up unopened in its bag and
		// help jam it. Being home at all is enough; it doesn't need a completed interior.
		bool home = bot.Faction.Settlement?.StructureWithInterior(tile.X, tile.Y) != null
			|| Building.StorageBase.Contains(tile.X, tile.Y)
			|| Building.StorageBase.WithinHomeZone(bot.Center);
		if (!home)
			return;
		var avatar = bot.Avatar;
		foreach (var item in Inventory.Items(avatar))
		{
			if (!ItemID.Sets.OpenableBag[item.type] || !CanOpen(avatar, item))
				continue;
			string name = item.Name;
			OpeningFor = bot;
			try { Open(avatar, item); }
			finally { OpeningFor = null; }
			BotDiagnostics.Log(bot, $"opened {name}");
			return;
		}
	}

	static bool CanOpen(Player avatar, Item item) => item.type switch
	{
		ItemID.LockBox => Inventory.Count(avatar, ItemID.GoldenKey) > 0,
		ItemID.ObsidianLockbox => Inventory.Count(avatar, ItemID.ShadowKey) > 0,
		_ => true
	};

	static void Open(Player avatar, Item item)
	{
		int type = item.type;
		using (AvatarPresence.Enter())
		{
			if (ItemID.Sets.BossBag[type])
				avatar.OpenBossBag(type);
			else if (ItemID.Sets.IsFishingCrate[type])
				avatar.OpenFishingCrate(type);
			else if (type == ItemID.HerbBag)
				avatar.OpenHerbBag(type);
			else if (type == ItemID.CanOfWorms)
				avatar.OpenCanofWorms(type);
			else if (type == ItemID.Oyster)
				avatar.OpenOyster(type);
			else if (type == ItemID.GoodieBag)
				avatar.OpenGoodieBag(type);
			else if (type == ItemID.Present)
				avatar.OpenPresent(type);
			else if (type == ItemID.LockBox)
			{
				Inventory.Consume(avatar, new int[] { ItemID.GoldenKey }, 1);
				avatar.OpenLockBox(type);
			}
			else if (type == ItemID.ObsidianLockbox)
				avatar.OpenShadowLockbox(type);
			else
				avatar.DropFromItem(type);
		}
		if (ItemLoader.ConsumeItem(item, avatar))
			Inventory.ConsumeOne(avatar, item);
		SoundEngine.PlaySound(SoundID.Grab, avatar.Center);
	}
}

// While a buddy opens a bag, its loot spawns in the world; route it straight into the buddy's bag so
// it isn't flung on the ground first (and then maybe lost/scattered). Anything that doesn't fit is
// left on the ground as a normal drop.
public sealed class BagLootToInventory : GlobalItem
{
	public override void OnSpawn(Item item, Terraria.DataStructures.IEntitySource source)
	{
		var bot = Bags.OpeningFor;
		if (bot?.Avatar == null || item.IsAir)
			return;
		var leftover = Inventory.Add(bot.Avatar, item.Clone());
		if (leftover.IsAir)
			item.TurnToAir();      // fully taken into the bag → remove the ground drop
		else
			item.stack = leftover.stack; // bag full for this type → leave the remainder on the ground
	}
}
