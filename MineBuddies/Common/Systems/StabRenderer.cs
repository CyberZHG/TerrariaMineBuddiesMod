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

public static class StabRenderer
{
	const float RestingReach = 10f;
	const float ThrustReach = 18f;
	const float SpriteDiagonalOffset = MathHelper.PiOver4;

	// One buddy's held/thrown-weapon draw inputs. Built from the host's Bot, or on a
	// client from the synced body position + aim, so both sides render the same extras.
	public readonly struct Target
	{
		public readonly Player Avatar;
		public readonly Vector2 Center;
		public readonly Vector2 Aim;
		public readonly Vector2 YoyoTarget;
		public readonly Vector2 AimPoint;

		public Target(Player avatar, Vector2 center, Vector2 aim, Vector2 yoyoTarget, Vector2 aimPoint)
		{
			Avatar = avatar;
			Center = center;
			Aim = aim;
			YoyoTarget = yoyoTarget;
			AimPoint = aimPoint;
		}
	}

	public static void Draw(IEnumerable<Bot> bots) =>
		DrawAll(bots.Select(bot => new Target(bot.Avatar, bot.Center, bot.Hands.AimDirection, bot.Hands.YoyoTarget, bot.Hands.AimPoint)));

	public static void DrawTargets(IEnumerable<Target> targets) => DrawAll(targets);

	static void DrawAll(IEnumerable<Target> targets)
	{
		var stabbing = targets.Where(target => IsStabbing(target) || IsThrowing(target) || IsHoldingTool(target)).ToList();
		if (stabbing.Count == 0)
			return;
		var spriteBatch = Main.spriteBatch;
		spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, Main.DefaultSamplerState, DepthStencilState.None, Main.Rasterizer, null, Main.GameViewMatrix.TransformationMatrix);
		foreach (var target in stabbing)
		{
			if (IsHoldingTool(target))
				DrawHeldTool(spriteBatch, target);
			else if (IsThrowing(target))
				DrawYoyo(spriteBatch, target);
			else
				DrawStab(spriteBatch, target);
		}
		spriteBatch.End();
	}

	static bool IsStabbing(Target target)
	{
		var item = target.Avatar.lastVisualizedSelectedItem;
		return target.Avatar.itemAnimation > 0 && item != null && !item.IsAir && item.useStyle == ItemUseStyleID.Rapier;
	}

	static bool IsHeldTool(Item item) => item.channel && (item.pick > 0 || item.axe > 0 || item.hammer > 0);

	static bool IsHoldingTool(Target target)
	{
		var item = target.Avatar.lastVisualizedSelectedItem;
		return target.Avatar.itemAnimation > 0 && item != null && !item.IsAir && item.shoot > ProjectileID.None && IsHeldTool(item);
	}

	static bool IsThrowing(Target target)
	{
		var item = target.Avatar.lastVisualizedSelectedItem;
		return target.Avatar.itemAnimation > 0 && item != null && !item.IsAir && item.shoot > ProjectileID.None && item.useStyle != ItemUseStyleID.Rapier && !IsHeldTool(item)
			&& (BotHands.IsYoyo(item) || BotHands.IsWhip(item) || item.noUseGraphic && item.DamageType.CountsAsClass(Terraria.ModLoader.DamageClass.Melee));
	}

	const float ToolHold = 14f;
	const float ToolJitter = 1.5f;

	static void DrawHeldTool(SpriteBatch spriteBatch, Target target)
	{
		var item = target.Avatar.lastVisualizedSelectedItem;
		if (item.type == ItemID.LaserDrill)
		{
			DrawLaserDrill(spriteBatch, target, item);
			return;
		}
		Main.instance.LoadProjectile(item.shoot);
		var texture = TextureAssets.Projectile[item.shoot].Value;
		var aim = target.Aim;
		var jitter = new Vector2(Main.rand.NextFloat(-ToolJitter, ToolJitter), Main.rand.NextFloat(-ToolJitter, ToolJitter));
		var position = target.Center + aim * ToolHold + jitter;
		var light = Lighting.GetColor(position.ToTileCoordinates());
		var effects = aim.X < 0f ? SpriteEffects.FlipVertically : SpriteEffects.None;
		spriteBatch.Draw(texture, position - Main.screenPosition, null, light, aim.ToRotation(), texture.Size() / 2f, 1f, effects, 0f);
	}

	const float LaserHandReach = 4f;
	const float LaserMuzzle = 22f;
	const int LaserDrillGlow = 39;
	static readonly Color[] LaserColors = { new Color(50, 205, 50, 128) * 0.5f, new Color(100, 149, 237, 128) * 0.5f };

	// The Laser Drill is held in the hand and fires its twin green/blue beam at the
	// tile being mined, so the whole team sees it working rather than a static sprite.
	static void DrawLaserDrill(SpriteBatch spriteBatch, Target target, Item item)
	{
		Main.instance.LoadItem(item.type);
		var texture = TextureAssets.Item[item.type].Value;
		var aim = target.Aim;
		var hand = target.Center + new Vector2(0f, 2f) + aim * LaserHandReach;
		var effects = aim.X < 0f ? SpriteEffects.FlipVertically : SpriteEffects.None;
		var origin = new Vector2(0f, texture.Height / 2f);
		spriteBatch.Draw(texture, hand - Main.screenPosition, null, Lighting.GetColor(hand.ToTileCoordinates()), aim.ToRotation(), origin, item.scale, effects, 0f);
		spriteBatch.Draw(TextureAssets.GlowMask[LaserDrillGlow].Value, hand - Main.screenPosition, null, new Color(255, 255, 255, 0), aim.ToRotation(), origin, item.scale, effects, 0f);
		var muzzle = hand + aim * LaserMuzzle;
		var beam = target.AimPoint - muzzle;
		if (Vector2.Dot(beam, aim) <= 0f || beam == Vector2.Zero)
			return;
		float spin = Main.GlobalTimeWrappedHourly * MathHelper.TwoPi;
		var normal = new Vector2(-beam.Y, beam.X) / beam.Length();
		for (int strand = 0; strand < LaserColors.Length; strand++)
		{
			var offset = normal * (float)Math.Sin(spin + strand * MathHelper.Pi) * 2f;
			spriteBatch.Draw(TextureAssets.MagicPixel.Value, muzzle + offset - Main.screenPosition, new Rectangle(0, 0, 1, 1), LaserColors[strand], beam.ToRotation(), new Vector2(0f, 0.5f), new Vector2(beam.Length(), 2f), SpriteEffects.None, 0f);
		}
	}

	const float YoyoSpinTurns = 6f;
	const float YoyoMaxThrow = 16f * 14f;
	const float YoyoFallbackThrow = 16f * 6f;
	static readonly Color YoyoString = new(220, 220, 220);

	static void DrawYoyo(SpriteBatch spriteBatch, Target target)
	{
		var avatar = target.Avatar;
		var item = avatar.lastVisualizedSelectedItem;
		Main.instance.LoadProjectile(item.shoot);
		var texture = TextureAssets.Projectile[item.shoot].Value;
		float progress = 1f - avatar.itemAnimation / (float)Math.Max(1, avatar.itemAnimationMax);
		var hand = target.Center + new Vector2(avatar.direction * 6f, -2f);
		var destination = Vector2.Distance(hand, target.YoyoTarget) <= YoyoMaxThrow ? target.YoyoTarget : hand + target.Aim * YoyoFallbackThrow;
		var position = Vector2.Lerp(hand, destination, (float)Math.Sin(progress * MathHelper.Pi));
		var line = position - hand;
		var light = Lighting.GetColor(position.ToTileCoordinates());
		if (BotHands.IsYoyo(item) || BotHands.IsWhip(item))
			spriteBatch.Draw(TextureAssets.MagicPixel.Value, hand - Main.screenPosition, new Rectangle(0, 0, 1, 1), YoyoString.MultiplyRGB(light), line.ToRotation(), Vector2.Zero, new Vector2(line.Length(), 1f), SpriteEffects.None, 0f);
		spriteBatch.Draw(texture, position - Main.screenPosition, null, light, progress * MathHelper.TwoPi * YoyoSpinTurns, texture.Size() / 2f, 1f, SpriteEffects.None, 0f);
	}

	static void DrawStab(SpriteBatch spriteBatch, Target target)
	{
		var avatar = target.Avatar;
		var item = avatar.lastVisualizedSelectedItem;
		Main.instance.LoadItem(item.type);
		var texture = TextureAssets.Item[item.type].Value;
		float progress = 1f - avatar.itemAnimation / (float)Math.Max(1, avatar.itemAnimationMax);
		var aim = target.Aim;
		var position = target.Center + aim * (RestingReach + (float)Math.Sin(progress * MathHelper.Pi) * ThrustReach);
		var light = Lighting.GetColor(position.ToTileCoordinates());
		spriteBatch.Draw(texture, position - Main.screenPosition, null, item.GetAlpha(light), aim.ToRotation() + SpriteDiagonalOffset, texture.Size() / 2f, item.scale, SpriteEffects.None, 0f);
	}
}
