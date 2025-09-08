using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameInput;
using Terraria.ModLoader;
using MineBuddies.Common.Systems;

namespace MineBuddies.Common.Input;

// Quick global toggles for every buddy, rebindable under Settings > Controls. Defaults
// are the rarely-used ; , . keys.
public sealed class BuddyKeybinds : ModSystem
{
	public static ModKeybind CycleMode { get; private set; }
	public static ModKeybind ToggleDigging { get; private set; }
	public static ModKeybind TogglePlacing { get; private set; }
	public static ModKeybind CycleSpacing { get; private set; }

	public override void Load()
	{
		CycleMode = KeybindLoader.RegisterKeybind(Mod, "CycleBuddyMode", "OemSemicolon");
		ToggleDigging = KeybindLoader.RegisterKeybind(Mod, "ToggleBuddyDigging", "OemComma");
		TogglePlacing = KeybindLoader.RegisterKeybind(Mod, "ToggleBuddyPlacing", "OemPeriod");
		CycleSpacing = KeybindLoader.RegisterKeybind(Mod, "CycleBuddySpacing", "OemQuotes");
	}

	public override void Unload()
	{
		CycleMode = ToggleDigging = TogglePlacing = CycleSpacing = null;
	}
}

public sealed class BuddyKeybindPlayer : ModPlayer
{
	static readonly Color Tone = new(140, 220, 255);

	public override void ProcessTriggers(TriggersSet triggersSet)
	{
		if (BuddyKeybinds.CycleMode.JustPressed)
			Announce(ModeName(BuddyOrders.NextMode) + (BuddyOrders.NoDig ? ", no digging" : "") + (BuddyOrders.NoPlace ? ", no placing" : ""), BuddyOrders.CycleMode);
		if (BuddyKeybinds.ToggleDigging.JustPressed)
			Announce((!BuddyOrders.NoDig ? "no digging" : "digging on"), BuddyOrders.ToggleNoDig);
		if (BuddyKeybinds.TogglePlacing.JustPressed)
			Announce((!BuddyOrders.NoPlace ? "no placing" : "placing on"), BuddyOrders.ToggleNoPlace);
		if (BuddyKeybinds.CycleSpacing.JustPressed)
			Announce(BuddyOrders.SpacingName(BuddyOrders.NextSpacing), BuddyOrders.CycleSpacing);
	}

	static void Announce(string intent, System.Action act)
	{
		act();
		Main.NewText("Buddies: " + intent, Tone);
	}

	static string ModeName(OrderMode mode) => mode == OrderMode.Hold ? "hold position" : "work freely";
}
