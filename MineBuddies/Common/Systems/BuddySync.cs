using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

// Drives the multiplayer state/appearance streaming. The host sends a frequent
// state update (position, velocity, facing, held item and swing progress) that
// clients extrapolate between, and a slower full appearance refresh so late
// joiners and gear changes are picked up without a dedicated join handshake.
public sealed class BuddySync : ModSystem
{
	// Clients extrapolate between samples, so a few updates a second suffice for
	// smooth motion and swings without flooding the network.
	const int StateInterval = 2;
	const int AppearanceInterval = 180;

	public override void OnWorldUnload() => BuddyNet.Reset();

	public override void PostUpdateEverything()
	{
		if (Main.netMode != NetmodeID.Server || !BotWorldSystem.IsRunning)
			return;
		if (Main.GameUpdateCount % StateInterval == 0)
			BuddyNet.BroadcastState();
		if (Main.GameUpdateCount % AppearanceInterval == 0)
		{
			foreach (var bot in BotWorldSystem.Bots)
				BuddyNet.BroadcastAppearance(bot);
		}
	}
}
