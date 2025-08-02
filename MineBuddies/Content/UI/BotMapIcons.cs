using MineBuddies.Common.Config;
using MineBuddies.Common.Systems;
using MineBuddies.Content.NPCs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;

namespace MineBuddies.Content.UI;

// Marks each buddy's position on the fullscreen map (the M-key map), the way a player's
// head marks theirs. Gated by the same ShowBuddyNames toggle as the over-head labels.
// The corner minimap/overlay has no clean draw hook, so it is not covered here.
public sealed class BotMapIcons : ModSystem
{
	static readonly Color DefaultColor = new(180, 220, 255);

	public override void PostDrawFullscreenMap(ref string mouseText)
	{
		if (Main.gameMenu || !ModContent.GetInstance<BuddyConfig>().ShowBuddyNames)
			return;
		var sb = Main.spriteBatch;
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not BotNPC body || body.BotId < 0)
				continue;
			var tile = npc.Center / 16f;
			var screen = (tile - Main.mapFullscreenPos) * Main.mapFullscreenScale + new Vector2(Main.screenWidth, Main.screenHeight) * 0.5f;
			DrawMarker(sb, screen, ColorFor(body.BotId));
		}
	}

	const int MarkerSize = 8;
	const int BorderWidth = 2;

	static void DrawMarker(SpriteBatch sb, Vector2 center, Color color)
	{
		var pixel = TextureAssets.MagicPixel.Value;
		int x = (int)(center.X - MarkerSize * 0.5f);
		int y = (int)(center.Y - MarkerSize * 0.5f);
		sb.Draw(pixel, new Rectangle(x - BorderWidth, y - BorderWidth, MarkerSize + BorderWidth * 2, MarkerSize + BorderWidth * 2), new Color(0, 0, 0, 200));
		sb.Draw(pixel, new Rectangle(x, y, MarkerSize, MarkerSize), color);
	}

	static Color ColorFor(int botId)
	{
		int team = TeamOf(botId);
		return team > 0 && team < Main.teamColor.Length ? Main.teamColor[team] : DefaultColor;
	}

	static int TeamOf(int botId)
	{
		if (BotWorldSystem.FindBot(botId) is { } bot)
		{
			if (bot.FollowPlayer >= 0 && bot.FollowPlayer < Main.maxPlayers && Main.player[bot.FollowPlayer] is { active: true } owner)
				return owner.team;
			return bot.Avatar?.team ?? 0;
		}
		return BuddyNet.ClientAvatars.TryGetValue(botId, out var avatar) ? avatar.team : 0;
	}
}
