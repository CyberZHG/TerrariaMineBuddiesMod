using System.Collections.Generic;
using MineBuddies.Common.Config;
using MineBuddies.Common.Systems;
using MineBuddies.Content.NPCs;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;
using Terraria.UI;

namespace MineBuddies.Content.UI;

// Draws each buddy's name above its head (you can rename them). Gated by the
// ShowBuddyNames config. Works everywhere: the host and single player read the
// live roster; a multiplayer client falls back to the synced avatar's name.
public sealed class BuddyLabels : ModSystem
{
	static readonly Color DefaultColor = new(180, 220, 255);

	public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
	{
		// Anchor the world-space name labels just below the inventory layer, so every UI
		// panel (the inventory, map, tooltips) paints over them instead of the names
		// floating on top of the open inventory screen.
		int anchor = layers.FindIndex(layer => layer.Name == "Vanilla: Inventory");
		if (anchor < 0)
			anchor = layers.FindIndex(layer => layer.Name == "Vanilla: Mouse Text");
		if (anchor < 0)
			return;
		layers.Insert(anchor, new LegacyGameInterfaceLayer("MineBuddies: Names", DrawNames, InterfaceScaleType.Game));
	}

	static bool DrawNames()
	{
		if (Main.gameMenu || !ModContent.GetInstance<BuddyConfig>().ShowBuddyNames)
			return true;
		var view = new Rectangle((int)Main.screenPosition.X - 64, (int)Main.screenPosition.Y - 64, Main.screenWidth + 128, Main.screenHeight + 128);
		foreach (var npc in Main.npc)
		{
			if (!npc.active || npc.ModNPC is not BotNPC body || body.BotId < 0 || !view.Intersects(npc.Hitbox))
				continue;
			string name = NameOf(body.BotId);
			if (string.IsNullOrEmpty(name))
				continue;
			var anchor = npc.Top - Main.screenPosition + new Vector2(0f, 4f);
			if (UnderMinimap(anchor))
				continue; // a buddy up near the corner shouldn't paint its name over the minimap
			Utils.DrawBorderString(Main.spriteBatch, name, anchor, ColorFor(body.BotId), 0.8f, 0.5f, 1f);
		}
		return true;
	}

	// The minimap sits in the top-right corner (unless the full map is open); keep names out
	// of that box so they don't paint over it.
	static bool UnderMinimap(Vector2 screenAnchor)
	{
		if (Main.mapFullscreen || !Main.mapEnabled || Main.mapStyle != 1)
			return false;
		var box = new Rectangle(Main.miniMapX, Main.miniMapY, Main.miniMapWidth, Main.miniMapHeight);
		box.Inflate(90, 24); // allow for the name's width/height around its anchor
		return box.Contains((int)screenAnchor.X, (int)screenAnchor.Y);
	}

	static string NameOf(int botId)
	{
		if (BotWorldSystem.FindBot(botId) is { } bot)
			return bot.Name;
		return BuddyNet.ClientAvatars.TryGetValue(botId, out var avatar) ? avatar.name : null;
	}

	// The name is tinted by the followed player's PvP team, so in multiplayer each
	// player's buddies read in that player's team colour.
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
