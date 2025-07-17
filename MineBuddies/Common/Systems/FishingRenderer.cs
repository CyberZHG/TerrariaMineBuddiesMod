using System;
using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace MineBuddies.Common.Systems;

// Draws the fishing rod, line and bobber for a buddy that is fishing. The buddy's
// avatar never really casts (fishing is simulated), so none of this exists in the
// world — we paint it over the body. Runs on the host from the bot roster and on
// multiplayer clients from the rod + bobber positions streamed in the pose packet.
public static class FishingRenderer
{
	static readonly Color LineColor = new(200, 200, 200);
	const float RodReach = 22f;
	const float BobbingAmplitude = 2f;

	static Item clientPole;

	public static void DrawHost(IEnumerable<Bot> bots)
	{
		var fishers = bots.Where(bot => bot.FishingBobber.HasValue && bot.FishingPole != null).ToList();
		if (fishers.Count == 0)
			return;
		var spriteBatch = Main.spriteBatch;
		Begin(spriteBatch);
		foreach (var bot in fishers)
			DrawRod(spriteBatch, bot.Center, bot.Avatar.direction, bot.FishingPole.type, bot.FishingPole.shoot, bot.FishingBobber.Value);
		spriteBatch.End();
	}

	public static void DrawClient()
	{
		if (BuddyNet.ClientBobbers.Count == 0)
			return;
		var spriteBatch = Main.spriteBatch;
		var drawn = false;
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not Content.NPCs.BotNPC body || body.BotId < 0)
				continue;
			if (!BuddyNet.ClientBobbers.TryGetValue(body.BotId, out var fishing) || !BuddyNet.ClientAvatars.TryGetValue(body.BotId, out var avatar))
				continue;
			if (!drawn)
			{
				Begin(spriteBatch);
				drawn = true;
			}
			clientPole ??= new Item();
			if (clientPole.type != fishing.pole)
				clientPole.SetDefaults(fishing.pole);
			DrawRod(spriteBatch, npc.Center, avatar.direction, clientPole.type, clientPole.shoot, npc.Center + fishing.offset);
		}
		if (drawn)
			spriteBatch.End();
	}

	static void Begin(SpriteBatch spriteBatch) =>
		spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, Main.DefaultSamplerState, DepthStencilState.None, Main.Rasterizer, null, Main.GameViewMatrix.TransformationMatrix);

	static void DrawRod(SpriteBatch spriteBatch, Vector2 center, int facing, int poleType, int bobberProjectile, Vector2 bobber)
	{
		if (poleType <= ItemID.None)
			return;
		var hand = center + new Vector2(facing * 4f, -4f);
		var toBobber = bobber - hand;
		if (toBobber == Vector2.Zero)
			return;
		var direction = Vector2.Normalize(toBobber);

		Main.instance.LoadItem(poleType);
		var rod = TextureAssets.Item[poleType].Value;
		var rodLight = Lighting.GetColor(hand.ToTileCoordinates());
		// Item sprite points up-right from its bottom-left handle; rotate about the
		// handle at the hand so the tip swings toward the bobber.
		spriteBatch.Draw(rod, hand - Main.screenPosition, null, rodLight, direction.ToRotation() + MathHelper.PiOver4, new Vector2(0f, rod.Height), 1f, SpriteEffects.None, 0f);

		var tip = hand + direction * RodReach;
		var bob = bobber + new Vector2(0f, (float)Math.Sin(Main.GameUpdateCount * 0.08f) * BobbingAmplitude);
		var toBob = bob - tip;
		var lineLight = LineColor.MultiplyRGB(Lighting.GetColor(bob.ToTileCoordinates()));
		spriteBatch.Draw(TextureAssets.MagicPixel.Value, tip - Main.screenPosition, new Rectangle(0, 0, 1, 1), lineLight, toBob.ToRotation(), new Vector2(0f, 0.5f), new Vector2(toBob.Length(), 1f), SpriteEffects.None, 0f);

		if (bobberProjectile > ProjectileID.None)
		{
			Main.instance.LoadProjectile(bobberProjectile);
			var bobberTex = TextureAssets.Projectile[bobberProjectile].Value;
			var frame = new Rectangle(0, 0, bobberTex.Width, bobberTex.Height);
			spriteBatch.Draw(bobberTex, bob - Main.screenPosition, frame, Lighting.GetColor(bob.ToTileCoordinates()), 0f, frame.Size() / 2f, 1f, SpriteEffects.None, 0f);
		}
	}
}
