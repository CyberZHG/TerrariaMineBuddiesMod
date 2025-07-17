using System.Collections.Generic;
using System.ComponentModel;
using Terraria.ModLoader.Config;

namespace MineBuddies.Common.Config;

public sealed class BuddyRename
{
	[DefaultValue("")]
	public string CurrentName { get; set; } = "";

	[DefaultValue("")]
	public string NewName { get; set; } = "";

	public override bool Equals(object obj) => obj is BuddyRename other && other.CurrentName == CurrentName && other.NewName == NewName;

	public override int GetHashCode() => System.HashCode.Combine(CurrentName, NewName);
}

public sealed class BuddyConfig : ModConfig
{
	public override ConfigScope Mode => ConfigScope.ServerSide;

	[Range(0, WorldBuddySettings.MaxBuddiesPerSide)]
	[DefaultValue(0)]
	[Slider]
	public int BuddiesPerPlayer;

	[Range(0, WorldBuddySettings.MaxBuddiesPerSide)]
	[DefaultValue(0)]
	[Slider]
	public int BuddiesOnMap;

	public List<BuddyRename> Renames = new();

	[DefaultValue(true)]
	public bool ShowBuddyNames = true;

	// Writes verbose buddy diagnostics to the tModLoader log (client.log /
	// server.log). Off by default; turn on only when investigating behaviour.
	[DefaultValue(false)]
	public bool DebugLogging;

	public override void OnChanged()
	{
		var current = Systems.BotWorldSystem.Settings;
		if (current == null)
			return;
		var wanted = current with { BuddiesPerPlayer = BuddiesPerPlayer, BuddiesOnMap = BuddiesOnMap };
		if (wanted != current)
			Systems.BotWorldSystem.ChangeSettings(wanted);
		Systems.BotWorldSystem.ApplyRenames(Renames);
	}
}
