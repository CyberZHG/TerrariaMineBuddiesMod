using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

// Drives the multiplayer appearance/pose streaming. The host sends a frequent
// pose update (facing + held item) and a slower full appearance refresh so late
// joiners and gear changes are picked up without a dedicated join handshake.
public sealed class BuddySync : ModSystem
{
	const int PoseInterval = 5;
	const int AppearanceInterval = 180;

	public override void OnWorldUnload() => BuddyNet.Reset();

	public override void PostUpdateEverything()
	{
		if (Main.netMode != NetmodeID.Server || !BotWorldSystem.IsRunning)
			return;
		if (Main.GameUpdateCount % PoseInterval == 0)
			BuddyNet.BroadcastPoses();
		if (Main.GameUpdateCount % AppearanceInterval == 0)
		{
			foreach (var bot in BotWorldSystem.Bots)
				BuddyNet.BroadcastAppearance(bot);
		}
	}
}
