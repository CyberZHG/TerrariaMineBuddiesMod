using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

public sealed class VanillaHooks : ModSystem
{
	static readonly List<Player> visibleAvatars = new();

	public override void Load()
	{
		// Enemies see and hit the buddies (and bosses stay alive while the player
		// is dead), but spawns and town-NPC housing deliberately key off the
		// real player only — so the monster-spawn and town-NPC hooks are left off.
		On_NPC.AI += LetHostilesTargetBots;
		On_NPC.CheckActive += KeepNpcsNearBotsActive;
		On_NPC.ScaleStats += ScaleBossForRealPlayers;
		On_Main.DrawPlayers_AfterProjectiles += DrawBotAvatars;
		On_Projectile.Update += UpdateAvatarProjectiles;
		On_Player.KillMe += KeepAvatarsOutOfDeath;
	}

	static int FirstAvatarSlot => BotWorldSystem.FirstAvatarSlot;
	const int MinionKeepAliveTicks = 10;

	// Expert/Master boss HP scales with the active player count, and buddy avatars (parked in
	// player slots) are live when a buddy summons a boss — BossTasks runs the summon inside an
	// AvatarPresence scope — which would inflate the boss. Rather than force a player count
	// (which would clobber vanilla's own counting and any other mod's), we just hide our
	// avatars while vanilla scales, then restore them: vanilla still counts for itself, we
	// only remove our avatars, so the scaling stays correct and composes with other mods.
	static readonly List<Player> scaleHidden = new();

	static void ScaleBossForRealPlayers(On_NPC.orig_ScaleStats orig, NPC self, int? activePlayersCount, Terraria.DataStructures.GameModeData gameModeData, float? strengthOverride)
	{
		if (!BotWorldSystem.IsRunning)
		{
			orig(self, activePlayersCount, gameModeData, strengthOverride);
			return;
		}
		scaleHidden.Clear();
		foreach (var bot in BotWorldSystem.Bots)
		{
			if (bot.Avatar.active)
			{
				bot.Avatar.active = false;
				scaleHidden.Add(bot.Avatar);
			}
		}
		try
		{
			orig(self, activePlayersCount, gameModeData, strengthOverride);
		}
		finally
		{
			foreach (var avatar in scaleHidden)
				avatar.active = true;
			scaleHidden.Clear();
		}
	}

	static void KeepAvatarsOutOfDeath(On_Player.orig_KillMe orig, Player self, Terraria.DataStructures.PlayerDeathReason damageSource, double dmg, int hitDirection, bool pvp)
	{
		if (self.whoAmI >= FirstAvatarSlot && self.whoAmI < Main.maxPlayers)
			return;
		orig(self, damageSource, dmg, hitDirection, pvp);
	}

	static void UpdateAvatarProjectiles(On_Projectile.orig_Update orig, Projectile self, int i)
	{
		// On the host the avatars live in Main.player and AvatarPresence covers them;
		// on a client we parked each avatar in its slot ourselves, so keep its minions
		// and pets alive the same way (they'd otherwise despawn with no live owner).
		bool hostOwned = BotWorldSystem.IsRunning && self.owner >= FirstAvatarSlot && self.owner < Main.maxPlayers;
		bool clientOwned = !BotWorldSystem.IsRunning && BuddyNet.HasClientAvatar(self.owner);
		if (!hostOwned && !clientOwned)
		{
			orig(self, i);
			return;
		}
		using (Perf.Measure(PerfSection.VanillaHooks))
		{
			if (hostOwned)
			{
				using var presence = AvatarPresence.Enter();
				RunAvatarProjectile(orig, self, i);
			}
			else
			{
				using var presence = new BuddyNet.ClientPresence(self.owner);
				RunAvatarProjectile(orig, self, i);
			}
		}
	}

	static void RunAvatarProjectile(On_Projectile.orig_Update orig, Projectile self, int i)
	{
		int localPlayer = Main.myPlayer;
		Main.myPlayer = self.owner;
		try
		{
			orig(self, i);
			if (self.active && self.minion && !Main.player[self.owner].dead)
				self.timeLeft = MinionKeepAliveTicks;
		}
		finally
		{
			Main.myPlayer = localPlayer;
		}
	}

	static void LetBotsAttractTownNpcs(On_Main.orig_UpdateTime_SpawnTownNPCs orig)
	{
		if (!BotWorldSystem.IsRunning)
		{
			orig();
			return;
		}
		using (AvatarPresence.Enter())
			orig();
	}

	static void LetHostilesTargetBots(On_NPC.orig_AI orig, NPC self)
	{
		if (self.friendly || !BotWorldSystem.IsRunning)
		{
			orig(self);
			return;
		}
		using (Perf.Measure(PerfSection.VanillaHooks))
		using (AvatarPresence.Enter())
			orig(self);
	}

	static void SpawnAroundBots(On_NPC.orig_SpawnNPC orig)
	{
		if (!BotWorldSystem.IsRunning)
		{
			orig();
			return;
		}
		using (Perf.Measure(PerfSection.VanillaHooks))
		using (AvatarPresence.Enter(hideSpectator: true))
			orig();
	}

	static void KeepNpcsNearBotsActive(On_NPC.orig_CheckActive orig, NPC self)
	{
		if (!BotWorldSystem.IsRunning)
		{
			orig(self);
			return;
		}
		using (AvatarPresence.Enter())
			orig(self);
	}

	static void DrawBotAvatars(On_Main.orig_DrawPlayers_AfterProjectiles orig, Main self)
	{
		orig(self);
		if (Main.dedServ)
			return;
		if (Main.netMode == NetmodeID.MultiplayerClient)
		{
			DrawClientAvatars();
			return;
		}
		if (!BotWorldSystem.IsRunning)
			return;
		using var _ = Perf.Measure(PerfSection.Drawing);
		var view = new Rectangle((int)Main.screenPosition.X - 64, (int)Main.screenPosition.Y - 64, Main.screenWidth + 128, Main.screenHeight + 128);
		visibleAvatars.Clear();
		foreach (var bot in BotWorldSystem.Bots)
		{
			var body = bot.Npc;
			if (body == null || !view.Intersects(body.Hitbox))
				continue;
			BotVitals.SyncAvatar(body, bot.Avatar);
			visibleAvatars.Add(bot.Avatar);
		}
		if (visibleAvatars.Count == 0)
			return;
		using (AvatarPresence.Enter())
			Main.PlayerRenderer.DrawPlayers(Main.Camera, visibleAvatars);
		var shown = BotWorldSystem.Bots.Where(bot => bot.IsAlive && visibleAvatars.Contains(bot.Avatar)).ToList();
		StabRenderer.Draw(shown);
		FishingRenderer.DrawHost(shown);
		GrappleRenderer.Draw(shown
			.Where(bot => bot.Grapple.IsAttached && bot.Grapple.Anchor is { })
			.Select(bot => (bot.Center, bot.Grapple.Anchor.Value, bot.Grapple.HookProjectile)));
	}

	// On a multiplayer client there is no Bot/avatar roster — only the synced NPC
	// bodies and the appearance/pose packets. We rebuild a lightweight avatar per
	// body from BuddyNet and draw it over the body.
	const float ClientToolReach = 16f * 5f;
	static readonly List<StabRenderer.Target> clientStabs = new();
	static readonly List<(Vector2 center, Vector2 anchor, int hook)> clientHooks = new();

	static void DrawClientAvatars()
	{
		var view = new Rectangle((int)Main.screenPosition.X - 64, (int)Main.screenPosition.Y - 64, Main.screenWidth + 128, Main.screenHeight + 128);
		visibleAvatars.Clear();
		clientStabs.Clear();
		clientHooks.Clear();
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not Content.NPCs.BotNPC body || body.BotId < 0)
				continue;
			if (!view.Intersects(npc.Hitbox) || !BuddyNet.ClientAvatars.TryGetValue(body.BotId, out var avatar))
				continue;
			PoseClientAvatar(avatar, npc, body.BotId);
			visibleAvatars.Add(avatar);
			// No exact aim target is synced, so throw the yoyo along the aim (the
			// unreachable target forces StabRenderer's fallback throw) and beam a held
			// drill a fixed reach along the aim direction.
			var aim = BuddyNet.ClientAim(body.BotId).ToRotationVector2();
			clientStabs.Add(new StabRenderer.Target(avatar, npc.Center, aim, new Vector2(float.MaxValue), npc.Center + aim * ClientToolReach));
			if (BuddyNet.ClientGrapples.TryGetValue(body.BotId, out var grapple))
				clientHooks.Add((npc.Center, npc.Center + grapple.offset, grapple.hook));
		}
		if (visibleAvatars.Count == 0)
			return;
		foreach (var avatar in visibleAvatars)
			avatar.active = true;
		Main.PlayerRenderer.DrawPlayers(Main.Camera, visibleAvatars);
		foreach (var avatar in visibleAvatars)
			avatar.active = false;
		StabRenderer.DrawTargets(clientStabs);
		FishingRenderer.DrawClient();
		GrappleRenderer.Draw(clientHooks);
	}

	static void PoseClientAvatar(Player avatar, NPC body, int botId)
	{
		avatar.position = body.position + new Vector2((body.width - avatar.width) / 2f, body.height - avatar.height);
		avatar.velocity = body.velocity;
		// PlayerFrame draws the jump/fall pose whenever velocity.Y != 0. The synced
		// velocity can keep a small residual Y after the buddy has already landed, which
		// would freeze it mid-jump while it walks; flatten it to the ground pose when a
		// solid tile sits right under its feet.
		if (avatar.velocity.Y != 0f && Collision.SolidCollision(new Vector2(avatar.position.X, avatar.position.Y + avatar.height), avatar.width, 1))
			avatar.velocity.Y = 0f;
		avatar.wet = body.wet;
		try
		{
			avatar.ResetEffects();
			// Mirror the host's per-tick avatar prep (BotHands.Animate): pose the
			// use-style arm with the synced item rotation set first (so held-out guns
			// and bows aim), then frame the body, then re-assert the rotation since
			// PlayerFrame can clear it.
			var held = avatar.inventory[avatar.selectedItem];
			bool using_ = avatar.itemAnimation > 0 && held is { IsAir: false };
			float rotation = BuddyNet.ClientItemRotation(botId);
			if (using_)
			{
				avatar.itemRotation = rotation;
				avatar.ItemCheck_ApplyUseStyle(0f, held, Item.GetDrawHitbox(held.type, avatar));
			}
			avatar.PlayerFrame();
			if (using_)
				avatar.itemRotation = rotation;
		}
		catch
		{
			// vanilla animation can throw on a half-built avatar; skip this frame.
		}
	}
}
