using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MineBuddies.Common.Systems;

// Player-bound buddies are saved in the player's own file so they travel between
// worlds. Map-bound buddies live in the world file (BotWorldSystem) instead.
public sealed class BuddyPlayer : ModPlayer
{
	// Keyed by player name: buddy data restored from a player file, waiting for
	// the world roster to adopt it instead of rolling brand-new buddies.
	static readonly Dictionary<string, List<Bot>> pending = new();

	public static List<Bot> TakePending(string playerName)
	{
		if (pending.TryGetValue(playerName, out var list))
		{
			pending.Remove(playerName);
			return list;
		}
		return new List<Bot>();
	}

	public override void SaveData(TagCompound tag)
	{
		var mine = BotWorldSystem.Bots
			.Concat(BotWorldSystem.DormantBuddies)
			.Where(bot => bot.Binding == SaveBinding.Player && bot.OwnerPlayerName == Player.name)
			.OrderBy(bot => bot.Id)
			.Select(bot => bot.Save())
			.ToList();
		if (mine.Count > 0)
			tag["buddies"] = mine;
	}

	public override void LoadData(TagCompound tag)
	{
		if (!tag.ContainsKey("buddies"))
			return;
		var restored = tag.GetList<TagCompound>("buddies").Select(Bot.Load).ToList();
		foreach (var bot in restored)
		{
			bot.Binding = SaveBinding.Player;
			bot.OwnerPlayerName = Player.name;
		}
		pending[Player.name] = restored;
	}
}
