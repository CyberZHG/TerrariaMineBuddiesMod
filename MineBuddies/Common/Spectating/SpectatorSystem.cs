using MineBuddies.Common.Bots;

namespace MineBuddies.Common.Spectating;

// Mine Buddies has a real controllable player, so there is no spectator camera.
// This shim keeps the few call sites (buddy jump announcements) compiling as no-ops.
public static class SpectatorSystem
{
	public static bool IsSpectating => false;

	public static void AnnounceJump(Bot bot, string key, params object[] args)
	{
	}
}
