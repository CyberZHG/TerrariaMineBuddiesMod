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
		// is dead, R21), but spawns and town-NPC housing deliberately key off the
		// real player only — so the monster-spawn and town-NPC hooks are left off.
		On_NPC.AI += LetHostilesTargetBots;
		On_NPC.CheckActive += KeepNpcsNearBotsActive;
		On_Main.DrawPlayers_AfterProjectiles += DrawBotAvatars;
		On_Projectile.Update += UpdateAvatarProjectiles;
		On_Player.KillMe += KeepAvatarsOutOfDeath;
	}

	static int FirstAvatarSlot => BotWorldSystem.FirstAvatarSlot;
	const int MinionKeepAliveTicks = 10;

	static void KeepAvatarsOutOfDeath(On_Player.orig_KillMe orig, Player self, Terraria.DataStructures.PlayerDeathReason damageSource, double dmg, int hitDirection, bool pvp)
	{
		if (self.whoAmI >= FirstAvatarSlot && self.whoAmI < Main.maxPlayers)
			return;
		orig(self, damageSource, dmg, hitDirection, pvp);
	}

	static void UpdateAvatarProjectiles(On_Projectile.orig_Update orig, Projectile self, int i)
	{
		if (!BotWorldSystem.IsRunning || self.owner < FirstAvatarSlot || self.owner >= Main.maxPlayers)
		{
			orig(self, i);
			return;
		}
		int localPlayer = Main.myPlayer;
		using (Perf.Measure(PerfSection.VanillaHooks))
		using (AvatarPresence.Enter())
		{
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
	}

	// On a multiplayer client there is no Bot/avatar roster — only the synced NPC
	// bodies and the appearance/pose packets. We rebuild a lightweight avatar per
	// body from BuddyNet and draw it over the body.
	static void DrawClientAvatars()
	{
		var view = new Rectangle((int)Main.screenPosition.X - 64, (int)Main.screenPosition.Y - 64, Main.screenWidth + 128, Main.screenHeight + 128);
		visibleAvatars.Clear();
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not Content.NPCs.BotNPC body || body.BotId < 0)
				continue;
			if (!view.Intersects(npc.Hitbox) || !BuddyNet.ClientAvatars.TryGetValue(body.BotId, out var avatar))
				continue;
			PoseClientAvatar(avatar, npc);
			visibleAvatars.Add(avatar);
		}
		if (visibleAvatars.Count == 0)
			return;
		foreach (var avatar in visibleAvatars)
			avatar.active = true;
		Main.PlayerRenderer.DrawPlayers(Main.Camera, visibleAvatars);
		foreach (var avatar in visibleAvatars)
			avatar.active = false;
		FishingRenderer.DrawClient();
	}

	static void PoseClientAvatar(Player avatar, NPC body)
	{
		avatar.position = body.position + new Vector2((body.width - avatar.width) / 2f, body.height - avatar.height);
		avatar.velocity = body.velocity;
		avatar.wet = body.wet;
		try
		{
			avatar.ResetEffects();
			avatar.PlayerFrame();
		}
		catch
		{
			// vanilla animation can throw on a half-built avatar; skip this frame.
		}
	}
}
