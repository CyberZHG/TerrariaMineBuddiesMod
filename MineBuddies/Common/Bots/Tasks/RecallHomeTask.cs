using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Bots.Tasks;

// Uses the magic mirror to return to the shared spawn (buddies never teleport
// back out to the player — they walk). Covers three cases:
//   Inventory is full and there is no boss fight — go home to offload.
//   The followed player has died and no monsters are left — regroup home.
//   The player mirrored back to spawn and left us behind — follow by mirror.
public sealed class RecallHomeTask : BotTask
{
	public RecallHomeTask(Bot bot) : base(bot)
	{
	}

	public override string NameKey => "RecallHome";

	const float FullScore = 52f;
	const float RegroupScore = 60f;
	const float HostileRadius = 16f * 40f;
	const float BossRadius = 16f * 150f;
	const float FarFromPlayerTiles = 120f;
	const float SpawnRadiusTiles = 60f;

	bool recalled;
	string reason;

	public override float Evaluate()
	{
		if (Bot.Npc == null || !CarriesRecall(Avatar) || InBossFight())
			return 0f;
		// Already in the home area (the followed player's spawn): don't keep mirroring at
		// the respawn point — store or get on with work instead of looping on the mirror.
		if (Vector2.Distance(Bot.Center, Systems.BotWorldSystem.RespawnFeet(Bot)) < SpawnRadiusTiles * 16f)
			return 0f;
		if (OwnerDeadAndSafe())
		{
			reason = "Regroup";
			return RegroupScore;
		}
		if (OwnerMirroredToSpawn())
		{
			reason = "FollowMirror";
			return RegroupScore;
		}
		// Offloading a full bag is a convenience, not an escape: never do it while hurt
		// (the buddy stays and heals/fights with the player) or where the player can watch
		// the teleport — keep the mirror off-screen like the catch-up warp.
		if (Inventory.IsNearlyFull(Avatar) && HealthFraction >= Traits.FleeHealthFraction && !World.PlayerView.AnyoneSees(Bot.Center)
			&& !Systems.SquadDirectives.Active)
		{
			reason = "BagFull";
			return FullScore;
		}
		return 0f;
	}

	bool InBossFight() => Bosses.BossCatalog.NearestActiveBoss(Bot.Center, BossRadius) != null;

	bool OwnerDeadAndSafe()
	{
		var owner = Owner();
		return owner is { dead: true } && Engagement.NearestHostile(Bot, HostileRadius, false) == null;
	}

	bool OwnerMirroredToSpawn()
	{
		var owner = Owner();
		if (owner == null)
			return false;
		// Measure against the player's OWN spawn (their bed, else the world spawn) — the same point
		// RespawnFeet sends the buddy to — so mirroring to a bed, not just the world spawn, is noticed.
		var spawn = Systems.BotWorldSystem.RespawnFeet(Bot);
		return Vector2.Distance(owner.Center, spawn) < SpawnRadiusTiles * 16f
			&& Vector2.Distance(Bot.Center, owner.Center) > FarFromPlayerTiles * 16f;
	}

	Player Owner() => Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers && Main.player[Bot.FollowPlayer] is { active: true } player ? player : null;

	public override void Start()
	{
		base.Start();
		recalled = false;
	}

	public override void Tick()
	{
		// Grab anything useful right here first, then mirror home.
		Bot.Hands.CollectNearbyItems();
		if (NearbyUsefulDrop())
		{
			Bot.Motor.Stop();
			return;
		}
		if (!recalled)
			recalled = TryRecallHome(reason);
		IsFinished = recalled;
	}

	bool NearbyUsefulDrop()
	{
		var npc = Bot.Npc;
		if (npc == null)
			return false;
		var area = npc.Hitbox;
		area.Inflate(Player.defaultItemGrabRange, Player.defaultItemGrabRange);
		foreach (var item in Main.ActiveItems)
			if (area.Intersects(item.Hitbox) && item.noGrabDelay == 0
				&& DropRules.MayGrab(Bot, item, item.whoAmI) && Inventory.HasRoomFor(Avatar, item) && !Junk.IsUnwanted(Bot, item))
				return true;
		return false;
	}
}
