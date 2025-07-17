using Terraria;

namespace MineBuddies.Common.Bots;

// R17: the storage base is shared, so only one buddy at a time leaves to craft an
// upgrade back home (and only when there is more than one buddy to spare).
public static class UpgradeTrips
{
	const uint StaleTicks = 60 * 60;

	static int holderId = -1;
	static uint claimedAt;

	public static bool Available(int botId)
	{
		if (holderId == botId)
			return true;
		if (holderId < 0 || Main.GameUpdateCount - claimedAt > StaleTicks || Systems.BotWorldSystem.FindBot(holderId) is not { IsAlive: true })
			return true;
		return false;
	}

	public static void Claim(int botId)
	{
		holderId = botId;
		claimedAt = Main.GameUpdateCount;
	}

	public static void Release(int botId)
	{
		if (holderId == botId)
			holderId = -1;
	}
}
