using System.Collections.Generic;
using MineBuddies.Common.Planning;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Chat;
using Terraria.ID;
using Terraria.Localization;

namespace MineBuddies.Common.Bots;

// Watches each buddy's working gear and, whenever it genuinely improves one of its
// own pieces (pickaxe, weapon, tools, armour, accessories, hook), announces the swap
// in the bottom-left message log as "<name> upgraded <slot>: <old> → <new>". Priority
// mirrors the planner: the pickaxe and weapon are the upgrades buddies chase first.
public static class GearWatch
{
	enum Slot { Pickaxe, Weapon, Axe, Hammer, Helmet, Chestplate, Leggings, Hook, Accessory1, Accessory2, Accessory3, Accessory4, Accessory5, Accessory6, Accessory7 }

	static readonly Slot[] All = (Slot[])System.Enum.GetValues(typeof(Slot));

	// Per-bot remembered (item type, power) for each slot. A missing entry means the
	// bot has not been reviewed yet, so its first review seeds the baseline silently.
	static readonly Dictionary<int, (int type, int power)[]> remembered = new();

	// Gear types already announced for a slot, so a given weapon/piece is announced at most once —
	// no flap back to a weapon the buddy already owns can ever re-announce it.
	static readonly Dictionary<int, HashSet<long>> announcedTypes = new();

	static bool FirstAnnounce(int botId, Slot slot, int type)
	{
		if (!announcedTypes.TryGetValue(botId, out var set))
			announcedTypes[botId] = set = new HashSet<long>();
		return set.Add(((long)slot << 32) | (uint)type);
	}

	public static void Forget(int botId)
	{
		remembered.Remove(botId);
		announcedTypes.Remove(botId);
	}

	public static void Reset()
	{
		remembered.Clear();
		announcedTypes.Clear();
	}

	public static void Review(Bot bot)
	{
		if (bot?.Avatar == null)
			return;
		bool seeded = remembered.TryGetValue(bot.Id, out var prev);
		if (!seeded)
			prev = new (int, int)[All.Length];
		var now = new (int type, int power)[All.Length];
		foreach (var slot in All)
		{
			var cur = Current(bot, slot);
			// The remembered power is a high-water mark. Announce only when the current piece beats
			// it — a genuine upgrade — not a mana/ammo-driven flap back up to a weapon the buddy
			// already owns (e.g. a magic buddy swapping to its stronger staff every time mana
			// regenerates), which kept re-announcing the same "upgrade".
			int best = seeded ? prev[(int)slot].power : cur.power;
			if (seeded && cur.power > best && cur.type != prev[(int)slot].type && FirstAnnounce(bot.Id, slot, cur.type))
				Announce(bot, slot, prev[(int)slot].type, cur.type);
			now[(int)slot] = (cur.type, System.Math.Max(best, cur.power));
		}
		remembered[bot.Id] = now;
	}

	static (int type, int power) Current(Bot bot, Slot slot)
	{
		var avatar = bot.Avatar;
		switch (slot)
		{
			case Slot.Pickaxe: return Of(bot.Hands.BestPickaxe, item => item.pick);
			case Slot.Weapon: return Of(bot.Hands.BestWeapon(), item => item.damage);
			case Slot.Axe: return Of(bot.Hands.BestAxe, item => item.axe);
			case Slot.Hammer: return Of(bot.Hands.BestHammer, item => item.hammer);
			case Slot.Helmet: return Of(avatar.armor[0], item => item.headSlot >= 0 ? item.defense + 1 : 0);
			case Slot.Chestplate: return Of(avatar.armor[1], item => item.bodySlot >= 0 ? item.defense + 1 : 0);
			case Slot.Leggings: return Of(avatar.armor[2], item => item.legSlot >= 0 ? item.defense + 1 : 0);
			case Slot.Hook: return Of(avatar.miscEquips[Equipment.HookSlot], item => (int)BotGrapple.RangeOf(item.shoot));
			default:
				int index = Equipment.FirstAccessorySlot + (slot - Slot.Accessory1);
				return Of(avatar.armor[index], Equipment.AccessoryScore);
		}
	}

	static (int, int) Of(Item item, System.Func<Item, int> power) =>
		item == null || item.IsAir ? (0, 0) : (item.type, System.Math.Max(1, power(item)));

	static void Announce(Bot bot, Slot slot, int oldType, int newType)
	{
		string slotName = Language.GetTextValue($"Mods.MineBuddies.Upgrade.{SlotKey(slot)}");
		string oldName = oldType <= 0 ? Language.GetTextValue("Mods.MineBuddies.Upgrade.None") : Lang.GetItemNameValue(oldType);
		string newName = Lang.GetItemNameValue(newType);
		var text = NetworkText.FromKey("Mods.MineBuddies.Upgrade.Line", bot.Name, slotName, oldName, newName);
		var color = bot.Faction.Color;
		if (Main.netMode == NetmodeID.Server)
			ChatHelper.BroadcastChatMessage(text, color);
		else if (Main.netMode == NetmodeID.SinglePlayer)
			Main.NewText(text.ToString(), color);
	}

	static string SlotKey(Slot slot) => slot switch
	{
		Slot.Accessory1 or Slot.Accessory2 or Slot.Accessory3 or Slot.Accessory4 or Slot.Accessory5 or Slot.Accessory6 or Slot.Accessory7 => "Accessory",
		_ => slot.ToString()
	};
}
