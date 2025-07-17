using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Bots;

public sealed class BotWatchdog
{
	const int CheckIntervalTicks = 60;
	const int DecisionStallTicks = 1200;
	const int TrappedStallTicks = 2400;
	const int RetryTicks = 1200;
	const int TravelProgressTiles = 12;
	const int TrappedRadiusTiles = 10;
	const int ForceEscapeStallTicks = 3600;
	const int NavigationFailureWindowTicks = 3600;
	const int NavigationFailuresBeforeEscape = 4;

	readonly Bot bot;
	uint lastProgress;
	uint lastEscalation;
	Point travelAnchor;
	Point trapAnchor;
	uint trapAnchorSince;
	int checkTimer;
	readonly System.Collections.Generic.Queue<uint> navigationFailures = new();
	Point failureAnchor;

	public BotWatchdog(Bot bot)
	{
		this.bot = bot;
		checkTimer = bot.Id % CheckIntervalTicks;
	}

	public bool EscapeRequested { get; private set; }
	public int EscapeDirection { get; private set; } = 1;
	public int StalledSeconds => (int)((Main.GameUpdateCount - lastProgress) / 60);

	public void RecordProgress() => lastProgress = Main.GameUpdateCount;

	public void Reset()
	{
		RecordProgress();
		EscapeRequested = false;
		travelAnchor = trapAnchor = bot.CenterTile;
		trapAnchorSince = Main.GameUpdateCount;
	}

	public void ReportNavigationFailure()
	{
		uint now = Main.GameUpdateCount;
		var here = bot.CenterTile;
		if (navigationFailures.Count == 0 || System.Math.Abs(here.X - failureAnchor.X) + System.Math.Abs(here.Y - failureAnchor.Y) > TravelProgressTiles)
		{
			navigationFailures.Clear();
			failureAnchor = here;
		}
		navigationFailures.Enqueue(now);
		while (navigationFailures.Count > 0 && now - navigationFailures.Peek() > NavigationFailureWindowTicks)
			navigationFailures.Dequeue();
		if (navigationFailures.Count < NavigationFailuresBeforeEscape || EscapeRequested)
			return;
		navigationFailures.Clear();
		EscapeRequested = true;
		EscapeDirection = -EscapeDirection;
		if (bot.Faction.RallyLeaderId != bot.Id || bot.Faction.Rally == null)
			bot.Brain.SuppressCurrentGoal();
		BotDiagnostics.Log(bot, $"watchdog: repeated navigation failures near {bot.CenterTile}, escaping; motor: {bot.Motor.Describe()}{TerrainDump.Around(bot.CenterTile, 20, 10)}");
		CaptureTerrain();
		bot.Brain.ForceReconsider();
	}

	void CaptureTerrain()
	{
		if (bot.Npc is { } body)
			BotDiagnostics.LogWorld(TerrainDump.Capture(Navigation.PathFinder.FeetOf(body), bot.Motor.Destination));
	}

	public void RequestEscape()
	{
		EscapeRequested = true;
		bot.Brain.ForceReconsider();
	}

	public void EscapeFinished()
	{
		EscapeRequested = false;
		RecordProgress();
	}

	public void Tick()
	{
		if (++checkTimer < CheckIntervalTicks)
			return;
		checkTimer = 0;
		var here = bot.CenterTile;
		if (WorldScan.DistanceSq(here, travelAnchor) > TravelProgressTiles * TravelProgressTiles)
		{
			travelAnchor = here;
			RecordProgress();
		}
		if (WorldScan.DistanceSq(here, trapAnchor) > TrappedRadiusTiles * TrappedRadiusTiles)
		{
			trapAnchor = here;
			trapAnchorSince = Main.GameUpdateCount;
		}
		uint now = Main.GameUpdateCount;
		if (now - lastProgress < DecisionStallTicks || now - lastEscalation < RetryTicks || EscapeRequested)
			return;
		lastEscalation = now;
		bool trapped = now - trapAnchorSince >= TrappedStallTicks || now - lastProgress >= ForceEscapeStallTicks;
		bot.Brain.SuppressCurrentGoal();
		if (trapped)
		{
			EscapeRequested = true;
			EscapeDirection = -EscapeDirection;
		}
		BotDiagnostics.Log(bot, trapped
			? $"watchdog: trapped near {here} for {StalledSeconds}s, escaping; motor: {bot.Motor.Describe()}{TerrainDump.Around(here)}"
			: $"watchdog: no progress for {StalledSeconds}s heading to {bot.Motor.Destination?.ToTileCoordinates().ToString() ?? "nowhere"}, suppressing current goal; motor: {bot.Motor.Describe()}");
		// Record the surroundings as a navcapture for both cases (stuck, or just not
		// reaching the target in time) so the situation can be replayed as a nav test.
		CaptureTerrain();
		bot.Brain.ForceReconsider();
	}
}
