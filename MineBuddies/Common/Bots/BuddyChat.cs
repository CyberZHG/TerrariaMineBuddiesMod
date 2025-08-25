using System.Collections.Generic;
using Terraria;

namespace MineBuddies.Common.Bots;

// Player-facing one-liners from the buddies. Coalesces by key over a short window so a whole
// squad doing the same thing at once (all recalling home, all using a Life Crystal) shows a
// single line instead of one per buddy.
public static class BuddyChat
{
	const uint DedupeTicks = 150; // ~2.5s
	static readonly Dictionary<string, uint> lastShown = new();

	public static void Say(string key, string text, byte r, byte g, byte b)
	{
		if (Main.dedServ)
			return;
		uint now = Main.GameUpdateCount;
		if (lastShown.TryGetValue(key, out uint at) && now - at < DedupeTicks)
			return;
		lastShown[key] = now;
		Main.NewText(text, r, g, b);
	}
}
