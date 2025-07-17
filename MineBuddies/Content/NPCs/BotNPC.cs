using MineBuddies.Common.Bots;
using MineBuddies.Common.Systems;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Content.NPCs;

public sealed class BotNPC : ModNPC
{
	public int BotId = -1;

	public override string Texture => $"Terraria/Images/NPC_{NPCID.Guide}";

	public Bot Bot => BotWorldSystem.FindBot(BotId);

	public override void SetStaticDefaults()
	{
		NPCID.Sets.NPCBestiaryDrawOffset[Type] = new NPCID.Sets.NPCBestiaryDrawModifiers { Hide = true };
	}

	public override void SetDefaults()
	{
		NPC.width = 20;
		NPC.height = 42;
		NPC.aiStyle = -1;
		NPC.lifeMax = 100;
		NPC.damage = 0;
		NPC.defense = 0;
		NPC.knockBackResist = 0f;
		NPC.friendly = true;
		NPC.dontTakeDamageFromHostiles = true;
		NPC.npcSlots = 0f;
		NPC.dontCountMe = true;
		NPC.chaseable = false;
		NPC.HitSound = SoundID.PlayerHit;
	}

	public override void AI()
	{
		// Clients only draw the body; the host runs the brain and vanilla syncs
		// the position, so a client leaves a buddy it does not yet know alone.
		if (Main.netMode == NetmodeID.MultiplayerClient)
			return;
		var bot = Bot;
		if (bot == null)
		{
			NPC.active = false;
			return;
		}
		using (Perf.Measure(PerfSection.BotAi))
		using (Common.World.ShrineGuard.BotActing())
			bot.Brain.Tick(NPC);
		// The host drives movement directly, so without frequent syncs clients only
		// get the occasional round-robin NPC update and the buddy appears to snap.
		// Flag a sync a few times a second, staggered by id to spread the traffic.
		if (Main.netMode == NetmodeID.Server && (Main.GameUpdateCount + (uint)BotId) % NetSyncInterval == 0)
			NPC.netUpdate = true;
	}

	const uint NetSyncInterval = 8;

	public override void PostAI()
	{
		if (Main.netMode != NetmodeID.MultiplayerClient && Bot is { IsAlive: true } bot && bot.Brain.Override == null)
			bot.Motor.ApplyTerrainHazards(NPC);
	}

	public override void SendExtraAI(System.IO.BinaryWriter writer) => writer.Write(BotId);

	public override void ReceiveExtraAI(System.IO.BinaryReader reader) => BotId = reader.ReadInt32();

	public override bool CheckActive() => false;

	public override bool NeedSaving() => false;

	public override bool? CanFallThroughPlatforms() => Bot?.Motor.WantsToDropThroughPlatforms ?? false;

	public override bool? CanBeHitByItem(Player player, Item item) => false;

	public override bool? CanBeHitByProjectile(Projectile projectile) => false;

	public override bool CanBeHitByNPC(NPC attacker) => false;

	public override bool PreDraw(SpriteBatch spriteBatch, Vector2 screenPos, Color drawColor) => false;
}
