using System.Linq;
using MineBuddies.Common.Planning;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

public sealed class NaturalistTask : BotTask
{
	const float SightRadius = 16f * 50f;
	const float CatchScore = 55f;

	const int MinRamble = 60;
	const int MaxRamble = 100;

	NPC critter;
	Vector2? ramble;

	// Critters we couldn't reach lately, remembered so we stop re-chasing the same
	// unreachable one every reconsider and move on to another (or other work).
	readonly System.Collections.Generic.Dictionary<int, uint> ignored = new();
	const uint IgnoreTicks = 30 * 60;

	bool Ignored(int whoAmI) => ignored.TryGetValue(whoAmI, out uint at) && Main.GameUpdateCount - at < IgnoreTicks;

	public NaturalistTask(Bot bot) : base(bot) { }

	public override string NameKey => "Catch";

	public static bool StudiesCritters(Bot bot) => bot.Personality.Aspiration == Aspiration.Naturalist;

	public static bool IsCage(Item item) => item.createTile >= 0 && TileID.Sets.CritterCageLidStyle[item.createTile] != -1;

	public override float Evaluate()
	{
		critter = null;
		// Every buddy carries a bug net and catches critters. Only the actual
		// naturalists go on to ramble and cage them for an exhibition.
		if (Inventory.Count(Avatar, ItemID.BugNet) == 0 && Inventory.Count(Avatar, ItemID.GoldenBugNet) == 0)
			return 0f;
		// Anything the net can catch (catchItem > 0) counts, not only the "critter
		// companionship" set: that set leaves out the bait critters (worms, grubby,
		// sluggy, buggy, grasshoppers), which buddies should also scoop up.
		critter = Main.npc.Where(npc => npc.active && npc.catchItem > 0 && !npc.SpawnedFromStatue && !Ignored(npc.whoAmI)
				&& Inventory.Count(Avatar, npc.catchItem) == 0 && !AlreadyCaged(npc.catchItem)
				&& Vector2.Distance(npc.Center, Bot.Center) < SightRadius)
			.OrderBy(npc => Vector2.Distance(npc.Center, Bot.Center)).FirstOrDefault();
		if (critter == null)
		{
			if (!StudiesCritters(Bot) || !Main.dayTime || !DecorateTask.Leisure(Bot))
				return 0f;
			int x = Bot.Faction.BaseTile.X + (Main.rand.NextBool() ? 1 : -1) * Main.rand.Next(MinRamble, MaxRamble);
			ramble = new Vector2(x * 16f, (World.TileQuery.SurfaceY(x) - 2) * 16f);
			Detail = "";
			return Aspire(30f);
		}
		ramble = null;
		Detail = critter.GivenOrTypeName;
		// Catching is a job every buddy does eagerly, not a capped hobby, so it
		// ranks on its own merit; drifting too far just lets Follow outscore it.
		return CatchScore;
	}

	bool AlreadyCaged(int critterItem) =>
		CageGoal.CagesFor(critterItem).Any(cage => Inventory.Count(Avatar, cage) > 0 || Stations.BaseHas(Bot.Faction, ContentSamples.ItemsByType[cage].createTile));

	public override void Tick()
	{
		// Chasing a critter is never worth laying bridges/platforms/ropes for — if it
		// can't be reached by walking, let it go (the motor resets this each tick).
		Bot.Motor.PlacementForbidden = true;
		if (ramble is Vector2 meadow)
		{
			Bot.Motor.MoveTo(meadow, 32f);
			if (Bot.Motor.HasArrived || Bot.Motor.IsStalled)
				IsFinished = true;
			return;
		}
		if (critter == null || !critter.active)
		{
			IsFinished = true;
			return;
		}
		var net = Inventory.Items(Avatar).FirstOrDefault(item => item.type is ItemID.BugNet or ItemID.GoldenBugNet);
		if (net == null)
		{
			IsFinished = true;
			return;
		}
		// Use the net's real swing reach (the same native swing-area test combat uses):
		// if the critter is not within an actual swing, walk right up to it before
		// catching, rather than netting it from across the gap.
		if (!Bot.Hands.InMeleeReach(critter, net))
		{
			Bot.Motor.MoveTo(critter.Center, BotHands.MeleeReach(net) * 0.5f);
			if (Bot.Motor.IsStalled)
			{
				// Can't get to this one (it flew off, or it's walled away) — remember it so
				// we don't keep chasing the same critter, and let another be picked.
				ignored[critter.whoAmI] = Main.GameUpdateCount;
				IsFinished = true;
			}
			return;
		}
		Bot.Motor.Stop();
		Bot.Motor.Face(critter.Center);
		// Swing the net, then land the catch halfway through the swing so there
		// is a visible sweep rather than the critter just vanishing.
		if (Bot.Hands.Ready)
		{
			Bot.Hands.SwingTool(net, critter.Center);
			return;
		}
		if (Avatar.itemAnimation > Avatar.itemAnimationMax / 2)
			return;
		var caught = new Item();
		caught.SetDefaults(critter.catchItem);
		critter.active = false;
		Inventory.Add(Avatar, caught);
		BotDiagnostics.Log(Bot, $"caught a {Lang.GetItemNameValue(caught.type)} with the bug net");
		Systems.BotEmotes.Caught(Bot, caught.type);
		Bot.Watchdog.RecordProgress();
		IsFinished = true;
	}
}
