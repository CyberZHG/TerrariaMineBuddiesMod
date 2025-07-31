using System.ComponentModel;
using Terraria.ModLoader.Config;

namespace MineBuddies.Common.Config;

// Per-player display preferences (not shared over the network).
public sealed class BuddyClientConfig : ModConfig
{
	public override ConfigScope Mode => ConfigScope.ClientSide;

	// The on-screen order strip (shown at the bottom-left while the inventory is open).
	// Off by default; the keybinds, chat command and right-click inspector still work.
	[DefaultValue(false)]
	public bool ShowOrderStrip;
}
