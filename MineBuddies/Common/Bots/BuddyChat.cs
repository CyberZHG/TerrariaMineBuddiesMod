using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Chat;
using Terraria.ID;
using Terraria.Localization;

namespace MineBuddies.Common.Bots;

// Player-facing one-liners from the buddies. Coalesces by key over a short window so a whole
// squad doing the same thing at once (all recalling home, all using a Life Crystal) shows a
// single line instead of one per buddy. Works in every mode: single-player and a listen host
// print locally, a dedicated server broadcasts to its clients.
public static class BuddyChat
{
	const uint DedupeTicks = 150; // ~2.5s
	static readonly Dictionary<string, uint> lastShown = new();

	public static void Say(string key, string text, byte r, byte g, byte b)
	{
		uint now = Main.GameUpdateCount;
		if (lastShown.TryGetValue(key, out uint at) && now - at < DedupeTicks)
			return;
		lastShown[key] = now;
		BotDiagnostics.LogWorld($"[chat] {text}");
		if (Main.netMode == NetmodeID.Server)
			ChatHelper.BroadcastChatMessage(NetworkText.FromLiteral(text), new Color(r, g, b));
		else if (!Main.dedServ)
			Main.NewText(text, r, g, b);
	}
}
