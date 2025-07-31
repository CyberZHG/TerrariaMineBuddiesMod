using System.Collections.Generic;
using System.Linq;
using Terraria;
using Terraria.GameContent.UI;
using Terraria.ID;

namespace MineBuddies.Common.Systems;

// A trimmed emote layer: buddies pop a speech bubble on two player-facing moments —
// a boss they fought going down, and a rare critter catch (Truffle Worm, Prismatic
// Lacewing). Host-only; vanilla syncs the bubble out to clients. Upstream AutoTerraMod
// emotes far more events; Mine Buddies keeps just these two by request.
public static class BotEmotes
{
	const int BubbleTicks = 180;

	public static void Show(Bots.Bot bot, int emote)
	{
		if (emote < 0 || !bot.IsAlive || bot.Npc is not NPC body || Main.netMode == NetmodeID.MultiplayerClient)
			return;
		EmoteBubble.NewBubble(emote, new WorldUIAnchor(body), BubbleTicks);
	}

	public static int ForBoss(int npcType) => npcType switch
	{
		NPCID.KingSlime => EmoteID.BossKingSlime,
		NPCID.EyeofCthulhu => EmoteID.BossEoC,
		NPCID.EaterofWorldsHead => EmoteID.BossEoW,
		NPCID.BrainofCthulhu => EmoteID.BossBoC,
		NPCID.QueenBee => EmoteID.BossQueenBee,
		NPCID.SkeletronHead => EmoteID.BossSkeletron,
		NPCID.Deerclops => EmoteID.BossDeerclops,
		NPCID.WallofFlesh => EmoteID.BossWoF,
		NPCID.QueenSlimeBoss => EmoteID.BossQueenSlime,
		NPCID.TheDestroyer => EmoteID.BossDestroyer,
		NPCID.Retinazer or NPCID.Spazmatism => EmoteID.BossTwins,
		NPCID.SkeletronPrime => EmoteID.BossSkeletronPrime,
		NPCID.Plantera => EmoteID.BossPlantera,
		NPCID.Golem => EmoteID.BossGolem,
		NPCID.DukeFishron => EmoteID.BossFishron,
		NPCID.HallowBoss => EmoteID.BossEmpressOfLight,
		NPCID.CultistBoss => EmoteID.BossCultist,
		NPCID.MoonLordCore => EmoteID.BossMoonmoon,
		_ => -1
	};

	// Buddies credited with the kill cheer (a love heart, or the boss's own emote);
	// a buddy that fought but got no credit fumes instead.
	public static void BossOver(int bossType, IEnumerable<int> fighters, IReadOnlyCollection<Factions.Faction> credited)
	{
		foreach (int botId in fighters)
		{
			if (BotWorldSystem.FindBot(botId) is not { } bot)
				continue;
			bool won = credited.Any(faction => faction.Id == bot.FactionId);
			Show(bot, !won ? EmoteID.EmotionAnger : Main.rand.NextBool() || ForBoss(bossType) < 0 ? EmoteID.EmotionLove : ForBoss(bossType));
		}
	}

	// A rare critter netted — the kind that gates a boss summon, so it is worth showing.
	public static void Caught(Bots.Bot bot, int itemType)
	{
		int emote = itemType switch
		{
			ItemID.TruffleWorm => EmoteID.TownTruffle,
			ItemID.EmpressButterfly => EmoteID.CritterButterfly, // the Prismatic Lacewing item
			_ => -1
		};
		Show(bot, emote);
	}
}
