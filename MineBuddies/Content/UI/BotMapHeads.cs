using MineBuddies.Common.Config;
using MineBuddies.Common.Systems;
using MineBuddies.Content.NPCs;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Map;
using Terraria.ModLoader;

namespace MineBuddies.Content.UI;

// Draws each buddy's head on the map the way a player's head marks their position. As a
// ModMapLayer it covers every map mode — the corner minimap, the overlay and the
// fullscreen map — with the right transform and clipping for each. Gated by the same
// ShowBuddyNames toggle as the over-head labels. Works on the host/single player (live
// roster) and on a multiplayer client (synced avatars).
public sealed class BotMapHeads : ModMapLayer
{
	const float HoverPixels = 10f;

	public override void Draw(ref MapOverlayDrawContext context, ref string text)
	{
		if (!ModContent.GetInstance<BuddyConfig>().ShowBuddyNames)
			return;
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not BotNPC body || body.BotId < 0)
				continue;
			var avatar = AvatarFor(body.BotId);
			if (avatar == null)
				continue;
			var tile = new Vector2(npc.Center.X / 16f, npc.position.Y / 16f);
			var screen = (tile - context.MapPosition) * context.MapScale + context.MapOffset;
			if (context.ClippingRectangle is Rectangle clip && !clip.Contains(screen.ToPoint()))
				continue;
			Main.MapPlayerRenderer.DrawPlayerHead(Main.Camera, avatar, screen, 1f, context.DrawScale, ColorFor(body.BotId));
			if (Vector2.Distance(Main.MouseScreen, screen) < HoverPixels * context.DrawScale)
			{
				string name = NameOf(body.BotId);
				if (!string.IsNullOrEmpty(name))
					text = name;
			}
		}
	}

	static Player AvatarFor(int botId)
	{
		if (BotWorldSystem.FindBot(botId) is { } bot)
			return bot.Avatar;
		return BuddyNet.ClientAvatars.TryGetValue(botId, out var avatar) ? avatar : null;
	}

	static string NameOf(int botId)
	{
		if (BotWorldSystem.FindBot(botId) is { } bot)
			return bot.Name;
		return BuddyNet.ClientAvatars.TryGetValue(botId, out var avatar) ? avatar.name : null;
	}

	static readonly Color DefaultColor = new(180, 220, 255);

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
