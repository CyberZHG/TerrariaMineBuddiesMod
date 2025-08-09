using System.Collections.Generic;
using System.Linq;
using MineBuddies.Common.Bots;
using MineBuddies.Common.Building;
using MineBuddies.Common.Config;
using MineBuddies.Common.Factions;
using MineBuddies.Common.Planning;
using MineBuddies.Common.World;
using MineBuddies.Content.NPCs;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.IO;

namespace MineBuddies.Common.Systems;

// The world-side brain for Mine Buddies: it owns the buddy roster, spawns the
// bodies on the host, keeps everyone following a player, and persists the shared
// storage-base location. Buddies all belong to one cooperative group (Faction 0);
// ownership only decides whether a buddy is saved with the world or with a player.
public sealed class BotWorldSystem : ModSystem
{
	public static int FirstAvatarSlot => Main.maxPlayers - WorldBuddySettings.MaxBuddiesTotal;

	public static readonly List<Faction> Factions = new();
	public static readonly List<Bot> Bots = new();
	static readonly List<Bot> dormantBots = new();

	public static FactionRelation Relation { get; private set; } = FactionRelation.Cooperate;
	public static WorldBuddySettings Settings { get; private set; }

	static bool initialized;
	static int nextBotId;
	static int storageSide;
	static int lastPlayerCount = -1;
	static bool wasDay;

	public static int StorageSide => storageSide;

	public static IReadOnlyList<Bot> DormantBuddies => dormantBots;

	public static bool IsRunning => initialized && Main.netMode != NetmodeID.MultiplayerClient;

	public static Bot FindBot(int id)
	{
		foreach (var bot in Bots)
		{
			if (bot.Id == id)
				return bot;
		}
		return null;
	}

	public static Faction Group => Factions.Count > 0 ? Factions[0] : null;

	public static FactionKnowledge KnowledgeOf(Faction faction) => faction.Knowledge;

	public override void OnWorldLoad()
	{
		Clear();
		using var _ = Perf.Measure(PerfSection.Planner);
		ResourceSources.Warm();
		Planning.Shops.Warm();
		ProgressionPlanner.Warm();
	}

	public override void OnWorldUnload()
	{
		ReleaseAvatarSlots();
		Clear();
	}

	static void Clear()
	{
		Factions.Clear();
		Bots.Clear();
		dormantBots.Clear();
		World.SharedAltar.Origin = null;
		World.TilePresence.Reset();
		Relation = FactionRelation.Cooperate;
		Settings = null;
		initialized = false;
		nextBotId = 0;
		storageSide = 0;
		lastPlayerCount = -1;
		wasDay = false;
		savedBase = null;
		savedKnowledge = null;
		loadedMapBuddies = new List<Bot>();
		Stations.Reset();
		HouseInspector.Reset();
		PlayerHouse.Reset();
		BaseStorage.Reset();
		StorageBase.Reset();
		global::MineBuddies.Common.Bots.GearWatch.Reset();
		global::MineBuddies.Common.Bots.BuddyInspector.Reset();
		ItemReservations.Clear();
		ResourceSources.Reset();
		World.TempleDoor.Reset();
		World.SkyArena.Forget();
		World.ShimmerZone.Reset();
		World.MushroomPatch.Reset();
		World.TreeSupply.Reset();
		Planning.Shops.Reset();
		ProgressionPlanner.Reset();
		BuddyPlanner.Reset();
		Bosses.BossCredit.Reset();
		World.Highway.Forget();
		World.WaterFinder.Reset();
		Navigation.DangerSpots.Reset();
	}

	public override void SaveWorldData(TagCompound tag)
	{
		if (Settings != null)
			tag["settings"] = Settings.Save();
		tag["nextBotId"] = nextBotId;
		tag["storageSide"] = storageSide;
		StorageBase.Save(tag);
		if (Group is Faction group)
		{
			tag["baseX"] = group.BaseTile.X;
			tag["baseY"] = group.BaseTile.Y;
			tag["knowledge"] = group.Knowledge.Save();
		}
		var mapBuddies = Bots.Concat(dormantBots).Where(bot => bot.Binding == SaveBinding.Map).OrderBy(bot => bot.Id);
		tag["bots"] = mapBuddies.Select(bot => bot.Save()).ToList();
	}

	public override void LoadWorldData(TagCompound tag)
	{
		nextBotId = tag.GetInt("nextBotId");
		storageSide = tag.ContainsKey("storageSide") ? tag.GetInt("storageSide") : 0;
		savedBase = tag.ContainsKey("baseX") ? new Point(tag.GetInt("baseX"), tag.GetInt("baseY")) : null;
		StorageBase.Load(tag);
		savedKnowledge = tag.ContainsKey("knowledge") ? tag.GetCompound("knowledge") : null;
		loadedMapBuddies = tag.GetList<TagCompound>("bots").Select(Bot.Load).ToList();
		Settings = tag.ContainsKey("settings") ? WorldBuddySettings.Load(tag.GetCompound("settings")) : null;
		SyncConfigFromSettings();
	}

	static Point? savedBase;
	static TagCompound savedKnowledge;
	static List<Bot> loadedMapBuddies = new();

	// The config menu is a per-world editor: on load it is pointed at this world's
	// saved settings so it never shows (or imposes) another world's counts.
	static void SyncConfigFromSettings()
	{
		if (Settings == null)
			return;
		var config = ModContent.GetInstance<BuddyConfig>();
		config.BuddiesPerPlayer = Settings.BuddiesPerPlayer;
		config.BuddiesOnMap = Settings.BuddiesOnMap;
	}

	public static void ChangeSettings(WorldBuddySettings settings)
	{
		Settings = settings;
		if (!initialized || Main.netMode == NetmodeID.MultiplayerClient)
			return;
		RebuildRoster();
	}

	public static void ApplyRenames(IEnumerable<BuddyRename> renames)
	{
		foreach (var rename in renames)
		{
			if (string.IsNullOrWhiteSpace(rename.CurrentName) || string.IsNullOrWhiteSpace(rename.NewName))
				continue;
			foreach (var bot in Bots.Concat(dormantBots).Where(bot => bot.Name == rename.CurrentName))
				Rename(bot, rename.NewName);
		}
	}

	static void Rename(Bot bot, string name)
	{
		bot.Name = name;
		bot.Avatar.name = name;
		if (bot.Npc is NPC body)
			body.GivenName = name;
	}

	// The map-bound crew (world save) and each player's crew (player save) are named
	// from separate pools, so merging them into one world can surface two buddies with
	// the same name. Keep the player-bound buddy's name (the player may recognise it)
	// and roll a fresh unused name for the clashing map-bound (or later) buddy.
	static void ResolveNameCollisions()
	{
		var seen = new HashSet<string>();
		foreach (var bot in Bots.OrderBy(bot => bot.Binding == SaveBinding.Player ? 0 : 1).ThenBy(bot => bot.Id))
		{
			if (seen.Add(bot.Name))
				continue;
			var taken = AllNames();
			taken.UnionWith(seen);
			string fresh = Bot.FreshName(taken, Main.rand, bot.Id);
			Rename(bot, fresh);
			seen.Add(fresh);
		}
	}

	public override void PreUpdateWorld()
	{
		if (Main.netMode == NetmodeID.MultiplayerClient || initialized)
			return;
		Settings ??= WorldBuddySettings.Default;
		SyncConfigFromSettings();
		Initialize();
	}

	public override void PostUpdateNPCs()
	{
		if (!IsRunning)
			return;
		int players = Main.player.Count(player => player.active);
		if (players != lastPlayerCount)
		{
			lastPlayerCount = players;
			AssignFollowers();
			RebuildRoster();
		}
		if (Main.dayTime && !wasDay)
			ReshuffleFollowDistances();
		wasDay = Main.dayTime;
		foreach (var bot in Bots)
		{
			if (!bot.IsAlive && --bot.RespawnTicks <= 0)
				Spawn(bot, RespawnFeet(bot));
		}
		Navigation.DangerSpots.Prune();
	}

	static void Initialize()
	{
		var baseTile = savedBase ?? ChooseStorageAnchor();
		Factions.Add(new Faction { Id = 0, BaseTile = baseTile });
		if (savedKnowledge != null)
			Group.Knowledge.Load(savedKnowledge);
		foreach (var bot in loadedMapBuddies)
		{
			nextBotId = System.Math.Max(nextBotId, bot.Id + 1);
			Bots.Add(bot);
		}
		loadedMapBuddies = new List<Bot>();
		RebuildRoster();
		AssignFollowers();
		AssignAvatarSlots();
		foreach (var bot in Bots)
		{
			Spawn(bot, bot.SavedFeetPosition ?? RespawnFeet(bot));
			bot.SavedFeetPosition = null;
		}
		initialized = true;
	}

	// Each buddy pool (map-bound, and one per present player) is grown to its
	// configured size or shrunk by hiding the extras while keeping their data.
	static void RebuildRoster()
	{
		Settings ??= WorldBuddySettings.Default;
		AdjustPool(SaveBinding.Map, "", HeadlessTestMode.MapBuddyOverride ?? Settings.BuddiesOnMap);
		foreach (var owner in PresentPlayerNames())
		{
			AdoptRestored(owner);
			AdjustPool(SaveBinding.Player, owner, Settings.BuddiesPerPlayer);
		}
		ResolveNameCollisions();
		AssignAvatarSlots();
	}

	// Pull a player's saved buddies (from their player file) into the live roster
	// so reconnecting restores the same crew instead of rolling new ones.
	static void AdoptRestored(string owner)
	{
		var known = Bots.Concat(dormantBots).Select(bot => bot.Id).ToHashSet();
		foreach (var bot in BuddyPlayer.TakePending(owner))
		{
			if (known.Contains(bot.Id))
				continue;
			nextBotId = System.Math.Max(nextBotId, bot.Id + 1);
			Bots.Add(bot);
		}
	}

	static IEnumerable<string> PresentPlayerNames() =>
		Main.player.Where(player => player.active && !string.IsNullOrEmpty(player.name)).Select(player => player.name).Distinct();

	static void AdjustPool(SaveBinding binding, string owner, int wanted)
	{
		bool Matches(Bot bot) => bot.Binding == binding && (binding == SaveBinding.Map || bot.OwnerPlayerName == owner);
		var active = Bots.Where(Matches).OrderBy(bot => bot.Id).ToList();
		while (active.Count > wanted)
		{
			var hide = active[^1];
			active.RemoveAt(active.Count - 1);
			Hide(hide);
			Bots.Remove(hide);
			dormantBots.Add(hide);
		}
		while (active.Count < wanted && TotalBuddies() < WorldBuddySettings.MaxBuddiesTotal)
		{
			var revived = dormantBots.FirstOrDefault(Matches);
			if (revived != null)
			{
				dormantBots.Remove(revived);
				Bots.Add(revived);
				active.Add(revived);
				continue;
			}
			var created = Bot.Create(nextBotId++, Group, Main.rand, AllNames());
			created.Binding = binding;
			created.OwnerPlayerName = owner;
			Bots.Add(created);
			active.Add(created);
		}
	}

	static int TotalBuddies() => Bots.Count;

	static ISet<string> AllNames() => Bots.Concat(dormantBots).Select(bot => bot.Name).ToHashSet();

	static void AssignFollowers()
	{
		var present = Main.player.Where(player => player.active).ToList();
		if (present.Count == 0)
			return;
		foreach (var bot in Bots)
		{
			var owner = bot.Binding == SaveBinding.Player ? present.FirstOrDefault(player => player.name == bot.OwnerPlayerName) : null;
			owner ??= present[Main.rand.Next(present.Count)];
			bot.FollowPlayer = owner.whoAmI;
			bot.FollowDistanceTiles = Main.rand.Next(6, 16);
		}
	}

	// Buddies pick a fresh following distance at dawn so the pack spreads out.
	public static void ReshuffleFollowDistances()
	{
		foreach (var bot in Bots)
			bot.FollowDistanceTiles = Main.rand.Next(6, 16);
	}

	const int AnchorOffset = 60;

	static Point ChooseStorageAnchor()
	{
		storageSide = Main.rand.NextBool() ? 1 : -1;
		StorageBase.FreeChestSide = Main.rand.NextBool() ? 1 : -1;
		int x = Utils.Clamp(Main.spawnTileX + storageSide * AnchorOffset, 60, Main.maxTilesX - 60);
		return new Point(x, TileQuery.SurfaceY(x) - 1);
	}

	public static Vector2 RespawnFeet(Bot bot)
	{
		// Respawn/recall to the followed player's own spawn point (their bed) so a buddy
		// regroups where the player does after a death or mirror, falling back to the
		// world spawn when that player has no bed set.
		int sx = Main.spawnTileX, sy = Main.spawnTileY;
		if (bot.FollowPlayer >= 0 && bot.FollowPlayer < Main.maxPlayers
			&& Main.player[bot.FollowPlayer] is { active: true } owner
			&& owner.SpawnX >= 0 && WorldGen.InWorld(owner.SpawnX, owner.SpawnY, 10))
		{
			sx = owner.SpawnX;
			sy = owner.SpawnY;
		}
		int x = Utils.Clamp(sx, 10, Main.maxTilesX - 10);
		int y = sy;
		return new Vector2(x * 16f + 8f, (y + 1) * 16f);
	}

	static void Hide(Bot bot)
	{
		if (bot.Npc is NPC npc)
		{
			bot.SavedFeetPosition = npc.Bottom;
			bot.Grapple.Release(npc, jump: false);
			npc.active = false;
		}
		bot.NpcIndex = -1;
	}

	static void AssignAvatarSlots()
	{
		for (int i = 0; i < Bots.Count; i++)
		{
			var avatar = Bots[i].Avatar;
			avatar.whoAmI = FirstAvatarSlot + i;
			avatar.active = false;
			if (avatar.whoAmI < Main.maxPlayers)
				Main.player[avatar.whoAmI] = avatar;
		}
	}

	static void ReleaseAvatarSlots()
	{
		foreach (var bot in Bots.Concat(dormantBots))
		{
			int slot = bot.Avatar.whoAmI;
			if (slot >= FirstAvatarSlot && slot < Main.maxPlayers && Main.player[slot] == bot.Avatar)
				Main.player[slot] = new Player();
		}
	}

	static void Spawn(Bot bot, Vector2 feet)
	{
		int index = NPC.NewNPC(new EntitySource_Misc("MineBuddies:BuddySpawn"), (int)feet.X, (int)feet.Y, ModContent.NPCType<BotNPC>());
		if (index >= Main.maxNPCs)
			return;
		var npc = Main.npc[index];
		((BotNPC)npc.ModNPC).BotId = bot.Id;
		npc.GivenName = bot.Name;
		bot.NpcIndex = index;
		bot.Vitals.OnSpawned(npc);
		if (Main.netMode == NetmodeID.Server)
		{
			NetMessage.SendData(Terraria.ID.MessageID.SyncNPC, number: index);
			BuddyNet.BroadcastAppearance(bot);
		}
	}
}
