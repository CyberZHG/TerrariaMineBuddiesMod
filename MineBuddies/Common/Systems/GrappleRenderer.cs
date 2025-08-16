using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ID;

namespace MineBuddies.Common.Systems;

// Draws a buddy's grappling-hook chain + hook sprite from its body to the anchor.
// The grapple is a pure velocity pull (no real hook projectile), so nothing drew it
// before; the host draws from Bot state and clients from the synced anchor.
public static class GrappleRenderer
{
	static readonly Color ChainTint = new(130, 130, 130);
	const float ChainWidth = 2f;

	public static void Draw(IEnumerable<(Vector2 center, Vector2 anchor, int hook)> hooks)
	{
		SpriteBatch spriteBatch = null;
		foreach (var (center, anchor, hook) in hooks)
		{
			if (hook <= ProjectileID.None || hook >= TextureAssets.Projectile.Length)
				continue;
			if (spriteBatch == null)
			{
				spriteBatch = Main.spriteBatch;
				spriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, Main.DefaultSamplerState, DepthStencilState.None, Main.Rasterizer, null, Main.GameViewMatrix.TransformationMatrix);
			}
			DrawHook(spriteBatch, center, anchor, hook);
		}
		spriteBatch?.End();
	}

	static void DrawHook(SpriteBatch spriteBatch, Vector2 center, Vector2 anchor, int hook)
	{
		var hand = center + new Vector2(0f, -2f);
		var toAnchor = anchor - hand;
		if (toAnchor == Vector2.Zero)
			return;
		// Draw an actual chain: tile the chain sprite from the hand to the hook, each link lit
		// by the tile it crosses — rather than a flat bar that just reads as a black line.
		var chain = TextureAssets.Chain.Value;
		float distance = toAnchor.Length();
		var step = toAnchor / distance;
		float rotation = toAnchor.ToRotation() - MathHelper.PiOver2; // the chain sprite runs vertically
		float segment = chain.Height > 6 ? chain.Height - 2f : 8f;
		var origin = new Vector2(chain.Width / 2f, 0f);
		for (float covered = 0f; covered < distance; covered += segment)
		{
			var at = hand + step * covered;
			spriteBatch.Draw(chain, at - Main.screenPosition, null, Lighting.GetColor(at.ToTileCoordinates()), rotation, origin, 1f, SpriteEffects.None, 0f);
		}
		Main.instance.LoadProjectile(hook);
		var texture = TextureAssets.Projectile[hook].Value;
		var hookLight = Lighting.GetColor(anchor.ToTileCoordinates());
		spriteBatch.Draw(texture, anchor - Main.screenPosition, null, hookLight, (hand - anchor).ToRotation() + MathHelper.PiOver2, texture.Size() / 2f, 1f, SpriteEffects.None, 0f);
	}
}
