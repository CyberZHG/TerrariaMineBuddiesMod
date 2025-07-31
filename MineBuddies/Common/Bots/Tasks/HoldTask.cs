using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Bots.Tasks;

// Hold position for AFK farming: the buddy anchors to where it was ordered to hold and
// stays there, but still fights (the reflex combat layer fires at anything in range
// without chasing) and collects the drops. It steps out to grab loot within a leash of
// the anchor, then returns. Never selected on its own (Evaluate is 0); BotBrain forces
// it while the standing orders are Hold.
public sealed class HoldTask : BotTask
{
	const float LeashTiles = 16f * 20f;    // how far from the hold spot it will step for loot
	const float LungeTiles = 16f * 8f;     // how far a melee buddy lunges from itself at a mob
	const float AnchorTolerance = 16f * 2f;
	const int ForgetUnreachableTicks = 600;

	readonly HashSet<int> unreachable = new();
	uint unreachableClearedAt;

	public HoldTask(Bot bot) : base(bot) { }

	public override string NameKey => "Hold";

	public override float Evaluate() => 0f;

	public override void Start()
	{
		base.Start();
		// Anchor once, where the order found the buddy; kept on the Bot so it survives
		// death and the buddy walks back here after respawning.
		Bot.HoldAnchor ??= Bot.Npc?.Center;
	}

	public override void Tick()
	{
		var npc = Bot.Npc;
		if (npc == null)
			return;
		Bot.HoldAnchor ??= npc.Center;
		var anchor = Bot.HoldAnchor.Value;
		if (Main.GameUpdateCount - unreachableClearedAt > ForgetUnreachableTicks)
		{
			unreachable.Clear();
			unreachableClearedAt = Main.GameUpdateCount;
		}
		// Ranged, magic and summon buddies fire from the reflex layer without moving, but
		// a melee buddy cannot reach a mob a few tiles off — so lunge to a hostile that is
		// still within leash of the hold spot (the reflex layer then lands the hit), and
		// hold when it is already in reach.
		var weapon = Bot.Hands.BestWeapon();
		if (weapon != null && weapon.DamageType.CountsAsClass(Terraria.ModLoader.DamageClass.Melee)
			&& Engagement.NearestHostile(Bot, LungeTiles, requireSight: true) is NPC foe
			&& Vector2.Distance(foe.Center, anchor) <= LeashTiles)
		{
			Bot.Motor.Face(foe.Center);
			if (Bot.Hands.InMeleeReach(foe, weapon))
				Bot.Motor.Stop();
			else
				Bot.Motor.MoveTo(foe.Center, BotHands.MeleeReach(weapon) * 0.5f);
			return;
		}

		// Combat otherwise handled by the reflex layer after this task ticks, and vacuum
		// pickup runs every tick; here we only fetch loot that landed a little away, then
		// settle back on the hold spot. After a respawn the buddy is far from the anchor,
		// so this walks it home.
		int loot = NearestLoot(anchor);
		if (loot >= 0)
		{
			Bot.Motor.MoveTo(Main.item[loot].Center, 16f);
			if (Bot.Motor.IsStalled)
				unreachable.Add(loot);
			return;
		}
		if (Vector2.Distance(npc.Center, anchor) > AnchorTolerance)
			Bot.Motor.MoveTo(anchor, AnchorTolerance);
		else
			Bot.Motor.Stop();
	}

	int NearestLoot(Vector2 anchor)
	{
		int nearest = -1;
		float best = LeashTiles;
		for (int i = 0; i < Main.maxItems; i++)
		{
			var item = Main.item[i];
			if (!item.active || unreachable.Contains(i) || ItemReservations.IsReservedForOther(i, Bot) || Junk.IsAbandoned(i) || Junk.IsUnwanted(Bot, item) || !DropRules.MayGrab(Bot, item, i))
				continue;
			if (!Inventory.HasRoomFor(Avatar, item))
				continue;
			float distance = Vector2.Distance(item.Center, anchor);
			if (distance < best)
			{
				nearest = i;
				best = distance;
			}
		}
		return nearest;
	}
}
