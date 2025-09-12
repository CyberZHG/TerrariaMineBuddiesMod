using System.Linq;
using MineBuddies.Common.Systems;
using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

public abstract class BotTask
{
	protected BotTask(Bot bot) => Bot = bot;

	protected Bot Bot { get; }
	protected Player Avatar => Bot.Avatar;
	protected Personality Traits => Bot.Personality;
	protected float HealthFraction => Avatar.statLifeMax2 > 0 ? (float)Avatar.statLife / Avatar.statLifeMax2 : 1f;

	public abstract string NameKey { get; }
	public string Detail { get; protected set; } = "";
	public bool IsFinished { get; protected set; }
	public bool Accomplished { get; protected set; }
	public virtual bool IsUrgent => false;

	public abstract float Evaluate();

	string probeLabel, evaluateLabel;
	public string ProbeLabel => probeLabel ??= GetType().Name;
	public string EvaluateLabel => evaluateLabel ??= "eval:" + GetType().Name;

	public virtual void Start() => IsFinished = false;

	public void Begin()
	{
		Accomplished = false;
		Start();
	}

	public abstract void Tick();

	public virtual void Stop() => Bot.Motor.Stop();

	const float MaxTunnelDistance = 16f * 200f;

	static readonly int[] RecallItems = { ItemID.MagicMirror, ItemID.IceMirror, ItemID.CellPhone, ItemID.Shellphone, ItemID.RecallPotion };

	public static bool IsRecall(Item item) => RecallItems.Contains(item.type);

	public static bool CarriesRecall(Player avatar) => Inventory.Items(avatar).Any(item => RecallItems.Contains(item.type));

	protected bool TryRecallToCamp()
	{
		bool viaOutpost = Bot.OutpostBed != null && !RecallLandsAtBase();
		// When we only have a respawn point out at an outpost, the mirror still has to put us at
		// the base (CampLanding), not back at the outpost bed — so pass the base as the landing.
		if (!TryRecallHome("Home", viaOutpost ? Bot.Faction.BaseFeet : null))
			return false;
		if (viaOutpost)
			LeaveOutpostIfBedside();
		return true;
	}

	// Recall straight to the shared base for a base chore (emptying a full bag, tidying,
	// draining the donation chest, crafting at the base stations). Unlike TryRecallToCamp this
	// always lands at the base itself rather than the respawn/bed point, so a buddy out in the
	// field can get home to empty its bag even when the player's spawn is nowhere near the base.
	// That stranding — a full-bag buddy whose respawn is outside the settlement could never
	// recall, so it circled far away forever and its bag never freed — was the "bots keep going
	// back to tidy but the bag never empties" bug.
	protected bool TryRecallToBase() => TryRecallHome("Home", Bot.Faction.BaseFeet);

	// The shared gate for a base chore whose target (a chest, a station) sits at or near the base:
	// blink to the base only when the buddy genuinely CANNOT walk/tunnel there (no route or stuck).
	// A buddy that can reach the base on foot just walks — so this never yanks a buddy out of the
	// field (or out of a fight) for a routine chore; it only rescues one that is truly stranded (the
	// far full-bag buddy whose respawn is outside the settlement, which otherwise circled forever and
	// never freed its bag). Conditions: a long trip from a target the base sits much closer to, no
	// walkable route, a mirror off cooldown, and no active squad job. Anchored on the base geometry,
	// not Faction.Settlement (which a chore target is near by definition), so it fires with or without
	// a built settlement.
	protected bool RecallForBaseChore(Point targetTile)
	{
		var target = targetTile.ToWorldCoordinates();
		return Vector2.Distance(Bot.Center, target) > 16f * 80f
			&& Vector2.Distance(Bot.Faction.BaseFeet, target) + RecallGainTiles * 16f < Vector2.Distance(Bot.Center, target)
			&& (Bot.Motor.HasNoRoute || Bot.Motor.IsStuck)
			&& !AccompanyingOwnerAfield()
			&& CarriesRecall(Avatar)
			&& Main.GameUpdateCount - Bot.LastRecallAt >= RecallCooldownTicks
			&& !Systems.SquadDirectives.Active
			&& TryRecallToBase();
	}

	const float AccompanyRange = 16f * 140f;

	// This buddy is out with its player (the player is nearby, not at home). It must NOT blink back
	// to base for a chore and abandon them — it stays and the chore waits until the player goes home.
	// A buddy with no owner, or far from its owner, is on its own and may recall as usual.
	protected bool AccompanyingOwnerAfield() =>
		Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers
		&& Main.player[Bot.FollowPlayer] is { active: true } owner
		&& !Building.StorageBase.WithinHomeZone(owner.Center)
		&& Vector2.Distance(Bot.Center, owner.Center) < AccompanyRange;

	const float RecallGainTiles = 40f;

	protected bool RecallBringsCloser(Vector2 target) =>
		Vector2.Distance(CampLanding, target) + RecallGainTiles * 16f < Vector2.Distance(Bot.Center, target);

	protected Vector2 CampLanding => Bot.OutpostBed != null && !RecallLandsAtBase() ? Bot.Faction.BaseFeet : BotWorldSystem.RespawnFeet(Bot);

	const int PointlessRecallTiles = 8;

	protected bool TryRecallHome(string reason = "Home", Vector2? landing = null)
	{
		var home = landing ?? BotWorldSystem.RespawnFeet(Bot);
		var recall = Inventory.Items(Avatar).FirstOrDefault(item => RecallItems.Contains(item.type));
		var body = Bot.Npc;
		if (recall == null || body == null || Vector2.Distance(body.Bottom, home) < PointlessRecallTiles * 16f)
			return false;
		string name = recall.Name;
		if (recall.consumable)
			Inventory.ConsumeOne(Avatar, recall);
		// Catching up to the player (following their mirror, or regrouping after their death) is
		// meant to be imperceptible — no mirror sound, no chat line. A trip back to base for a chore
		// (bag full, or returning home) still plays the mirror and announces why it left.
		bool silent = reason is "FollowMirror" or "Regroup";
		if (!silent)
			SoundEngine.PlaySound(SoundID.Item6, body.Center);
		Bot.LastRecallAt = Main.GameUpdateCount;
		body.position = home - new Vector2(body.width / 2f, body.height);
		body.velocity = Vector2.Zero;
		Bot.Vitals.Teleported(body);
		if (Bot.Grapple.IsAttached)
			Bot.Grapple.Release(body, jump: false);
		Bot.Motor.Stop();
		BotDiagnostics.Log(Bot, $"used {name} to return home ({reason ?? "misc"})");
		Spectating.SpectatorSystem.AnnounceJump(Bot, "RecalledHome", Bot.Name, name);
		// Tell the player why a buddy went back to base (a chore), but stay quiet for a catch-up.
		if (reason != null && !silent)
			BuddyChat.Say($"Recall.{reason}", Terraria.Localization.Language.GetTextValue($"Mods.MineBuddies.Recall.{reason}", Bot.Name), 160, 200, 255);
		return true;
	}

	const float AspirationCap = 25f;

	protected float Aspire(float score) => Bosses.BossCredit.AllBossesDone(Bot.Faction) ? score : System.Math.Min(score, AspirationCap);

	const float BedsideReach = 16f * 4f;

	protected void LeaveOutpostIfBedside()
	{
		if (Bot.OutpostBed is not Point bed || bed == Bot.Faction.ArenaBed && Bot.Faction.Rally != null || Vector2.Distance(Bot.Center, bed.ToWorldCoordinates()) > BedsideReach)
			return;
		Bot.OutpostBed = null;
		BotDiagnostics.Log(Bot, $"cancelled the respawn point at the outpost bed {bed} on the way home");
	}

	protected bool RecallLandsAtBase()
	{
		var landing = BotWorldSystem.RespawnFeet(Bot).ToTileCoordinates();
		return Bot.Faction.Settlement?.Contains(landing.X, landing.Y - 1) != false;
	}

	protected bool TryRandomTeleport()
	{
		var potion = Inventory.Items(Avatar).FirstOrDefault(item => item.type == ItemID.TeleportationPotion);
		if (potion == null || Bot.Npc is not NPC body)
			return false;
		var before = Avatar.position;
		using (AvatarPresence.Enter())
			Avatar.TeleportationPotion();
		if (Avatar.position == before)
			return false;
		Inventory.ConsumeOne(Avatar, potion);
		body.Bottom = Avatar.Bottom;
		body.velocity = Vector2.Zero;
		Bot.Vitals.Teleported(body);
		if (Bot.Grapple.IsAttached)
			Bot.Grapple.Release(body, jump: false);
		Bot.Motor.Stop();
		BotDiagnostics.Log(Bot, $"drank a Teleportation Potion and landed at {Bot.CenterTile}");
		return true;
	}

	Vector2? campExit;

	const float LongTripTiles = 150f;
	const float RecallSavesTiles = 100f;
	const int UndergroundTiles = 30;

	static float Walk(Vector2 from, Vector2 to) => (System.Math.Abs(from.X - to.X) + System.Math.Abs(from.Y - to.Y)) / 16f;

	protected const uint RecallCooldownTicks = 1800;
	const uint SameTripTicks = 18000;
	const float SameTripReach = 16f * 32f;

	bool RecallBeatsLongTrip(Vector2 target)
	{
		// Never recall home mid-squad-job: a commanded buddy heading for the work must keep going to
		// reach it (it warps in once the frontier is off-screen), not teleport back to base — that
		// is what sent buddies "home" right after a dig-down command instead of joining the dig.
		if (Systems.SquadDirectives.Active)
			return false;
		// Stay out in the field with the player instead of constantly mirroring back to base for a
		// chore (store/craft/withdraw) — a whole squad recalling home every minute while the player
		// explores was a flood of mirror sounds and messages. Base chores wait until the player is
		// home (buddies follow them in and do the chores there).
		var owner = Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers ? Main.player[Bot.FollowPlayer] : null;
		if (owner is { active: true } && !Building.StorageBase.WithinHomeZone(owner.Center))
			return false;
		if (Bot.CenterTile.Y < Main.worldSurface + UndergroundTiles || !CarriesRecall(Avatar) || Main.GameUpdateCount - Bot.LastRecallAt < RecallCooldownTicks)
			return false;
		if (Bot.LastRecallTarget is Vector2 earlier && Vector2.Distance(earlier, target) < SameTripReach && Main.GameUpdateCount - Bot.LastRecallAt < SameTripTicks)
			return false;
		float fromHere = Vector2.Distance(Bot.Center, target) / 16f;
		if (fromHere < LongTripTiles)
			return false;
		// Only mirror home when the buddy genuinely can't path there (stuck, or the search found no
		// route) — a long but walkable trip is walked, so buddies stop blinking back to base from the
		// field for every errand. A truly stranded buddy (like one that can't climb back up) still
		// recalls to get unstuck.
		if (!Bot.Motor.HasNoRoute && !Bot.Motor.IsStuck)
			return false;
		fromHere = Walk(Bot.Center, target);
		float fromHome = Walk(BotWorldSystem.RespawnFeet(Bot), target);
		return fromHere - fromHome > RecallSavesTiles;
	}

	protected bool PlugLavaAround(Point tile)
	{
		if (Bot.Hands.Explosives.IsFused)
		{
			Bot.Motor.Stop();
			return true;
		}
		if (TileQuery.TouchesLava(tile.X, tile.Y) && Bot.Hands.Explosives.Carries && Explosives.CanBlast(tile.X, tile.Y) && Bot.Hands.Explosives.Light(tile))
		{
			BotDiagnostics.Log(Bot, $"blasting {tile} next to lava");
			Bot.Watchdog.RecordProgress();
			return true;
		}
		foreach (var next in new[] { new Point(tile.X - 1, tile.Y), new Point(tile.X + 1, tile.Y), new Point(tile.X, tile.Y - 1), new Point(tile.X, tile.Y + 1) })
		{
			if (!TileQuery.IsDangerousLiquid(next.X, next.Y) || TileQuery.HasTile(next))
				continue;
			var plug = Inventory.Items(Avatar).Where(Building.Outpost.IsBlock).OrderBy(item => item.type == ItemID.StoneBlock ? 0 : 1).FirstOrDefault();
			if (plug == null)
				return false;
			if (!Bot.Hands.CanReach(plug, next))
			{
				Bot.Motor.MoveTo(next.ToWorldCoordinates(), 24f);
				return !Bot.Motor.IsStuck;
			}
			if (!Bot.Hands.Ready)
				return true;
			if (!Bot.Hands.Place(plug, next))
			{
				BotDiagnostics.Log(Bot, $"cannot plug lava at {next} with {plug.Name}");
				return false;
			}
			Main.tile[next.X, next.Y].LiquidAmount = 0;
			BotDiagnostics.Log(Bot, $"plugged lava at {next} to clear the corridor");
			Bot.Watchdog.RecordProgress();
			return true;
		}
		return false;
	}

	const float ShaftDropMargin = 16f * 6f;
	const float ShaftDropFinish = 16f;
	const float ShaftCentring = 5f;
	const int ShaftMouthReach = 20;

	const float NudgePerTick = 1.5f;
	const float ShaftSlide = 8f;
	const int ShaftMouthHeadroom = 6;
	const int ShaftCatchment = 80;
	const int ShaftCatchmentDepth = 60;

	protected void CentreIn(World.Hellevator shaft)
	{
		Bot.Motor.Stop();
		if (Bot.Npc is not NPC body)
			return;
		if (Bot.Grapple.IsAttached)
			Bot.Grapple.Release(body, jump: false);
		float offset = (shaft.X + 1) * 16f - Bot.Center.X;
		if (System.Math.Abs(offset) >= ShaftCentring)
			body.position.X += System.Math.Clamp(offset, -NudgePerTick, NudgePerTick);
		else if (body.velocity.Y == 0f)
		{
			Bot.Motor.DropThroughPlatform();
			int footRow = (int)((body.position.Y + body.height + ShaftSlide) / 16f);
			if (!TileQuery.IsSolid(shaft.X, footRow) && !TileQuery.IsSolid(shaft.X + 1, footRow))
			{
				body.position.Y += ShaftSlide;
				Bot.Vitals.Teleported(body);
			}
		}
		Bot.Watchdog.RecordProgress();
	}

	bool ShaftShortcut(Vector2 target)
	{
		if (Bot.Faction.Hellevator is not { } shaft || target.Y < Bot.Center.Y + ShaftDropFinish)
			return false;
		float centerX = (shaft.X + 1) * 16f;
		var tile = Bot.CenterTile;
		bool inShaft = tile.X >= shaft.X && tile.X <= shaft.Right && tile.Y >= shaft.TopY - ShaftMouthHeadroom && tile.Y < Main.maxTilesY - 10;
		if (inShaft && (target.Y >= Bot.Center.Y + ShaftDropMargin || Bot.Npc?.velocity.Y > 0f))
		{
			CentreIn(shaft);
			return true;
		}
		var targetTile = target.ToTileCoordinates();
		bool intoShaft = targetTile.X >= shaft.X - 1 && targetTile.X <= shaft.Right + 1 && targetTile.Y > shaft.TopY
			|| System.Math.Abs(targetTile.X - shaft.X) < ShaftCatchment && targetTile.Y > shaft.TopY + ShaftCatchmentDepth;
		if (!(intoShaft || shaft.IsComplete && target.Y >= Main.UnderworldLayer * 16f) || tile.Y > shaft.TopY + ShaftMouthReach)
			return false;
		Bot.Motor.MoveTo(new Vector2(centerX, shaft.TopY * 16f - 21f), 8f);
		return !Bot.Motor.IsStuck;
	}

	protected bool TravelOrTunnel(Vector2 target, float radius)
	{
		if (campExit != null && Bot.Motor.Tunneling && !Bot.Motor.HasArrived && !Bot.Motor.IsStuck)
			return true;
		if (deepTunnel is Vector2 tunnel && Vector2.DistanceSquared(tunnel, target) < 32f * 32f && Bot.Motor.Tunneling && !Bot.Motor.HasArrived && !Bot.Motor.IsStuck)
			return true;
		deepTunnel = null;
		if (TempleApproach(target) is Vector2 approach)
			target = approach;
		if (RecallBeatsLongTrip(target) && TryRecallHome())
		{
			Bot.LastRecallTarget = target;
			return true;
		}
		if (ShaftShortcut(target))
			return true;
		if (BridgeLeg(target) is Vector2 leg)
			target = leg;
		else if (SurfaceFirst(target) is Vector2 overland)
			target = overland;
		campExit = null;
		if (Bot.Motor.Tunneling && Main.GameUpdateCount - tunnelingSince > TunnelPathRetryTicks)
			Bot.Motor.Stop();
		if (InOwnShaft() && LeavesShaft(target) && System.Math.Abs(target.ToTileCoordinates().Y - Bot.CenterTile.Y) > ShaftLevelRows && DeepDetour(target, radius))
			return true;
		if (target.Y >= Main.UnderworldLayer * 16f && Bot.CenterTile.Y < Main.UnderworldLayer && !InOwnShaft() && Bot.Faction.Hellevator is { IsComplete: true } && DeepDetour(target, radius))
			return true;
		Bot.Motor.MoveTo(target, radius);
		if (!Bot.Motor.IsStuck)
			return true;
		if (Bot.Motor.Tunneling || Bot.Hands.BestPickaxe == null || Navigation.PathFinder.InsideMaze(target.ToTileCoordinates()))
			return false;
		bool beneath = BelowWithinReach(target);
		if (!beneath && (Vector2.Distance(Bot.Center, target) >= MaxTunnelDistance || InOwnShaft()) && DeepDetour(target, radius))
			return true;
		if (!beneath && Vector2.Distance(Bot.Center, target) >= MaxTunnelDistance)
		{
			Bot.Motor.Stop();
			Bot.Motor.MoveTo(target, radius);
			return true;
		}
		if (CampExitAbove(target) is Vector2 exit)
		{
			BotDiagnostics.Log(Bot, $"stuck under the camp, tunneling out to {exit.ToTileCoordinates()}");
			campExit = exit;
			Bot.Motor.TunnelTo(exit, 32f);
			return true;
		}
		BotDiagnostics.Log(Bot, $"no walkable route to {target.ToTileCoordinates()}, tunneling");
		tunnelingSince = Main.GameUpdateCount;
		Bot.Motor.TunnelTo(target, radius);
		return true;
	}

	const int TempleArrival = 6;
	const int GuideHop = 30;
	const int DoorStepInside = 2;

	Vector2? TempleApproach(Vector2 target)
	{
		var goal = target.ToTileCoordinates();
		var here = Bot.CenterTile;
		if (!Navigation.PathFinder.InsideMaze(goal))
			return null;
		if (Navigation.PathFinder.InsideMaze(here))
		{
			if (System.Math.Abs(goal.X - here.X) + System.Math.Abs(goal.Y - here.Y) <= GuideHop)
				return null;
			return World.TempleDoor.GuideStep(goal, here, GuideHop) is Point step && step != here ? step.ToWorldCoordinates(8f, 0f) : null;
		}
		var door = World.TempleDoor.Near(goal);
		var mouth = door is Point found ? World.TempleDoor.Mouth(found) : null;
		if (Main.GameUpdateCount - templeLoggedAt > TempleLogTicks)
		{
			templeLoggedAt = Main.GameUpdateCount;
			BotDiagnostics.Log(Bot, $"heading into the temple for {goal}: door {door?.ToString() ?? "none"}, mouth {mouth?.ToString() ?? "none"}");
		}
		if (door is not Point doorTile || mouth is not Point mouthTile)
			return null;
		return TempleLeg(here, doorTile, mouthTile);
	}

	uint templeLoggedAt;
	const uint TempleLogTicks = 3600;

	static Vector2 TempleLeg(Point here, Point door, Point mouth)
	{
		Point leg;
		if (System.Math.Abs(mouth.X - here.X) > TempleArrival && here.Y < mouth.Y - TempleArrival)
			leg = new Point(mouth.X, here.Y);
		else if (System.Math.Abs(mouth.X - here.X) + System.Math.Abs(mouth.Y - here.Y) > TempleArrival)
			leg = mouth;
		else
			leg = new Point(door.X - System.Math.Sign(mouth.X - door.X) * DoorStepInside, mouth.Y);
		return leg.ToWorldCoordinates(8f, 0f);
	}

	const int BridgeRowSlack = 4;
	const int BridgeLegTiles = 100;
	const int BridgeLegThreshold = 120;
	const int BridgeLegGrid = 50;

	Vector2? BridgeLeg(Vector2 target)
	{
		var here = Bot.CenterTile;
		var goal = target.ToTileCoordinates();
		foreach (var faction in BotWorldSystem.Factions)
		{
			if (faction.Hellbridge is { } bridge && Along(bridge.Y, here, goal))
				return Leg(here, goal, x => bridge.FeetRow(x));
			foreach (var highway in World.Highway.For(faction))
			{
				if (Along(highway.Y, here, goal) && highway.Spans(here.X) && highway.Spans(goal.X))
					return Leg(here, goal, _ => highway.Y);
			}
		}
		return null;
	}

	const int SurfaceFirstSpan = 150;

	bool BelowWithinReach(Vector2 target)
	{
		var goal = target.ToTileCoordinates();
		var here = Bot.CenterTile;
		return goal.Y < Main.UnderworldLayer && goal.Y - here.Y > System.Math.Abs(goal.X - here.X) && System.Math.Abs(goal.X - here.X) <= SurfaceFirstSpan && !InOwnShaft();
	}
	const int SurfaceFirstDepth = 60;

	Vector2? SurfaceFirst(Vector2 target)
	{
		var goal = target.ToTileCoordinates();
		var here = Bot.CenterTile;
		if (goal.Y >= Main.UnderworldLayer || System.Math.Abs(goal.X - here.X) <= SurfaceFirstSpan || OnCorridorRow(goal))
			return null;
		int surface = TileQuery.SurfaceY(goal.X);
		if (goal.Y < surface + SurfaceFirstDepth)
			return null;
		return new Vector2(goal.X * 16f + 8f, (surface - 2) * 16f);
	}

	static bool OnCorridorRow(Point goal)
	{
		foreach (var faction in BotWorldSystem.Factions)
		{
			if (faction.Hellbridge is { } bridge && System.Math.Abs(goal.Y - bridge.Y) <= BridgeRowSlack)
				return true;
			if (World.Highway.For(faction).Any(highway => System.Math.Abs(goal.Y - highway.Y) <= BridgeRowSlack && highway.Spans(goal.X)))
				return true;
		}
		return false;
	}

	static bool Along(int row, Point here, Point goal) => System.Math.Abs(here.Y - row) <= BridgeRowSlack && System.Math.Abs(goal.Y - row) <= BridgeRowSlack;

	Vector2? Leg(Point here, Point goal, System.Func<int, int> feetRow)
	{
		Bot.Motor.NoteAlongCorridor();
		int dx = goal.X - here.X;
		if (System.Math.Abs(dx) <= BridgeLegThreshold)
			return null;
		int x = here.X / BridgeLegGrid * BridgeLegGrid + System.Math.Sign(dx) * BridgeLegTiles;
		return new Vector2(x * 16f + 8f, (feetRow(x) + 1) * 16f - 21f);
	}

	Vector2? deepTunnel;
	const int DeepDetourRows = 60;
	const int ShaftLevelRows = 3;
	const int DeepDetourRise = 40;
	const int MaxSidewaysTunnel = 300;

	const int ShaftExitMargin = 3;

	bool LeavesShaft(Vector2 target) =>
		Bot.Faction.Hellevator is { } shaft && target.ToTileCoordinates() is var goal && (goal.X < shaft.X - ShaftExitMargin || goal.X > shaft.Right + ShaftExitMargin);

	bool InOwnShaft() => Bot.Faction.Hellevator is { } shaft && shaft.Contains(Bot.CenterTile.X, Bot.CenterTile.Y);

	bool DeepDetour(Vector2 target, float radius)
	{
		if (Bot.Faction.Hellevator is not { } shaft)
			return false;
		var goal = target.ToTileCoordinates();
		if (goal.Y < shaft.TopY + DeepDetourRows)
			return false;
		int levelRow = System.Math.Min(goal.Y, shaft.FirstImpassableRow() - 2);
		var tile = Bot.CenterTile;
		bool inShaft = tile.X >= shaft.X && tile.X <= shaft.Right && tile.Y >= shaft.TopY - ShaftMouthHeadroom;
		if (!inShaft && goal.Y - tile.Y < DeepDetourRise)
			return false;
		if (!inShaft && goal.Y < Main.UnderworldLayer && (System.Math.Abs(goal.X - shaft.X) > System.Math.Abs(goal.X - tile.X) + DeepDetourRise || System.Math.Abs(goal.X - shaft.X) > MaxSidewaysTunnel))
			return false;
		var feet = Bot.Npc is NPC body ? Navigation.PathFinder.FeetOf(body) : tile;
		if (inShaft && System.Math.Abs(feet.Y - levelRow) <= 1)
		{
			int mouthX = goal.X < shaft.X ? shaft.X - 1 : shaft.Right + 1;
			if (OpenShaftMouth(mouthX, feet.Y))
				return true;
			BotDiagnostics.Log(Bot, $"tunneling sideways from the hellevator at row {feet.Y} toward {goal}");
			deepTunnel = target;
			Bot.Motor.TunnelTo(target, radius);
			return true;
		}
		var level = Navigation.PathFinder.BodyCenterAt(new Point(shaft.X, levelRow));
		if (ShaftShortcut(level))
			return true;
		if (inShaft)
		{
			Bot.Motor.MoveTo(level, 8f);
			return !Bot.Motor.IsStuck;
		}
		bool sameTrip = Bot.LastRecallTarget is Vector2 earlier && Vector2.Distance(earlier, target) < SameTripReach && Main.GameUpdateCount - Bot.LastRecallAt < SameTripTicks;
		if (tile.Y > shaft.TopY + ShaftMouthReach && !sameTrip && CarriesRecall(Avatar) && RecallLandsAtBase() && TryRecallHome())
		{
			Bot.LastRecallTarget = target;
			return true;
		}
		Bot.Motor.MoveTo(new Vector2((shaft.X + 1) * 16f, shaft.TopY * 16f - 21f), 12f);
		return !Bot.Motor.IsStuck;
	}

	bool OpenShaftMouth(int x, int feetRow)
	{
		for (int y = feetRow - 2; y <= feetRow; y++)
		{
			if (!TileQuery.IsSolid(x, y) || Building.HouseInspector.IsProtected(x, y))
				continue;
			Bot.Motor.Stop();
			Bot.Hands.Dig(new Point(x, y));
			return true;
		}
		if (!TileQuery.IsSolid(x, feetRow + 1) && !TileQuery.IsPlatform(x, feetRow + 1))
		{
			Bot.Motor.Stop();
			Bot.Hands.PlaceBridge(new Point(x, feetRow + 1), solidDeck: true);
			return true;
		}
		return false;
	}

	const uint TunnelPathRetryTicks = 600;
	uint tunnelingSince;

	const int BelowCampDepth = 60;
	const int CampExitMargin = 3;

	protected bool BelowOwnCamp()
	{
		var here = Bot.CenterTile;
		return Bot.Faction.Settlement is { } camp && here.X >= camp.Left && here.X <= camp.Right && here.Y > camp.Floor && here.Y < camp.Floor + BelowCampDepth;
	}

	protected Vector2? CampExitAbove(Vector2 target)
	{
		if (!BelowOwnCamp() || target.Y / 16f > Bot.Faction.Settlement.Floor)
			return null;
		var camp = Bot.Faction.Settlement;
		var here = Bot.CenterTile;
		int exitX = here.X - camp.Left < camp.Right - here.X ? camp.Left - CampExitMargin : camp.Right + CampExitMargin;
		return new Vector2(exitX * 16f + 8f, (camp.Floor - 2) * 16f);
	}
}
