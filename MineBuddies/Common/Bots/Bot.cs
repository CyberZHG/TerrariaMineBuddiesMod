using System;
using System.Linq;
using MineBuddies.Common.Factions;
using MineBuddies.Common.Systems;
using MineBuddies.Content.NPCs;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.DataStructures;
using Terraria.Localization;
using Terraria.ModLoader.IO;
using Terraria.Utilities;

namespace MineBuddies.Common.Bots;

public enum SaveBinding
{
	Map,
	Player
}

public sealed class Bot
{
	// Nature / mineral / terrain / weather words, chosen to read as neutral — no gendered
	// given names and nothing religious. Must comfortably exceed WorldBuddySettings
	// MaxBuddiesTotal (108) so a maxed-out roster never has to fall back to an id-suffixed
	// duplicate (see FreshName). Keep that invariant when editing this list.
	static readonly string[] NamePool =
	{
		"Alder", "Briar", "Cobble", "Dusk", "Ember", "Flint", "Garnet", "Hollow", "Ivy", "Jasper",
		"Kestrel", "Loam", "Moss", "Nettle", "Onyx", "Pike", "Quill", "Rowan", "Slate", "Thorn",
		"Umber", "Vale", "Wren", "Yarrow", "Zinc", "Ash", "Birch", "Clay", "Drift", "Fern",
		"Agate", "Aspen", "Basalt", "Bay", "Bluff", "Bog", "Bracken", "Bramble", "Burl", "Cedar",
		"Chalk", "Cinder", "Cliff", "Clove", "Cobalt", "Copper", "Crag", "Dune", "Fen", "Flax",
		"Fog", "Frost", "Gale", "Gorse", "Granite", "Gravel", "Grove", "Haze", "Heath", "Holt",
		"Husk", "Iron", "Jet", "Kelp", "Knoll", "Larch", "Lark", "Ledge", "Lichen", "Lode",
		"Marl", "Marsh", "Mica", "Mire", "Moor", "Nimbus", "Oak", "Peat", "Pebble", "Pine",
		"Plume", "Pyrite", "Quartz", "Raft", "Reed", "Ridge", "Rime", "Rill", "Root", "Rush",
		"Rust", "Sable", "Sand", "Scree", "Sedge", "Shale", "Shard", "Silt", "Sleet", "Snow",
		"Sorrel", "Spar", "Sprig", "Spruce", "Stone", "Sumac", "Tansy", "Tarn", "Teasel", "Thaw",
		"Thistle", "Till", "Timber", "Vetch", "Vine", "Welkin", "Wisp", "Yew", "Zephyr", "Brook",
		"Cove", "Delta", "Fjord", "Mesa", "Shoal", "Spire", "Steppe", "Karst", "Wold", "Reef"
	};

	public Bot(int id, int factionId, string name, Personality personality, Player avatar)
	{
		Id = id;
		FactionId = factionId;
		Name = name;
		Personality = personality;
		Avatar = avatar;
		Motor = new BotMotor(this);
		Grapple = new BotGrapple(this);
		Hands = new BotHands(this);
		Vitals = new BotVitals(this);
		Brain = new BotBrain(this);
		Watchdog = new BotWatchdog(this);
	}

	public int Id { get; }
	public int FactionId { get; }
	public string Name { get; set; }
	public Personality Personality { get; }

	public SaveBinding Binding { get; set; } = SaveBinding.Map;
	public string OwnerPlayerName { get; set; } = "";
	public int FollowPlayer { get; set; } = -1;
	public int FollowDistanceTiles { get; set; } = 10;
	// Where this buddy holds position under a Hold order; kept across death so it walks
	// back to the farming spot after respawning. Null when not holding.
	public Vector2? HoldAnchor { get; set; }
	public Player Avatar { get; }
	public BotMotor Motor { get; }
	public BotGrapple Grapple { get; }
	public BotHands Hands { get; }
	public BotVitals Vitals { get; }
	public BotBrain Brain { get; }
	public BotWatchdog Watchdog { get; }

	// Where this buddy's bobber is floating while it fishes (null when not fishing),
	// and the pole it is holding. Set each tick by FishingTask, cleared by BotHands;
	// together they drive the rod/line/bobber visual (FishingRenderer).
	public Vector2? FishingBobber { get; set; }
	public Item FishingPole { get; set; }

	const int IgnoreUnreachableTicks = 1200;

	readonly System.Collections.Generic.Dictionary<int, uint> ignoredTargets = new();

	public void IgnoreTarget(NPC target)
	{
		ignoredTargets[target.whoAmI] = Main.GameUpdateCount + IgnoreUnreachableTicks;
		BotDiagnostics.Log(this, $"ignoring unreachable {target.GivenOrTypeName}");
	}

	public bool IsIgnoring(NPC target) =>
		ignoredTargets.TryGetValue(target.whoAmI, out uint until) && Main.GameUpdateCount < until;

	public int NpcIndex { get; set; } = -1;
	public int RespawnTicks { get; set; }
	public Vector2? SavedFeetPosition { get; set; }
	public Point? OutpostBed { get; set; }

	public uint LastRecallAt { get; set; }

	public Vector2? LastRecallTarget { get; set; }

	public System.Collections.Generic.Dictionary<int, uint> WithdrawnAt { get; } = new();

	const uint WithdrawnKeepTicks = 5 * 60 * 60;

	public bool RecentlyWithdrew(int itemType) =>
		WithdrawnAt.TryGetValue(itemType, out uint at) && Main.GameUpdateCount - at < WithdrawnKeepTicks;

	const uint MiningCommitmentTicks = 20 * 60 * 60;
	const int UndergroundDepth = 20;
	const uint SessionCheckTicks = 60;
	uint undergroundSince;
	uint sessionCheckedAt;

	const uint ChoresAfterDeathTicks = 2 * 60 * 60;
	uint diedAt;

	public bool UpgradeAfterDeath { get; set; }
	public void FinishChoresAfterDeath() => diedAt = 0;
	public bool StoreAfterDeath => diedAt != 0 && Main.GameUpdateCount - diedAt < ChoresAfterDeathTicks;

	public bool CommittedToMining => undergroundSince != 0 && Main.GameUpdateCount - undergroundSince < MiningCommitmentTicks;

	public void TrackMiningSession()
	{
		if (Main.GameUpdateCount - sessionCheckedAt < SessionCheckTicks)
			return;
		sessionCheckedAt = Main.GameUpdateCount;
		var here = CenterTile;
		bool underground = here.Y > World.TileQuery.SurfaceY(here.X) + UndergroundDepth && Faction.Settlement?.Contains(here.X, here.Y) != true
			&& Brain.Plan is not (Planning.BuildBridgeStep or Planning.HangRopeStep) && !World.Highway.InAnyClearance(here.X, here.Y);
		if (!underground)
			undergroundSince = 0;
		else if (undergroundSince == 0)
			undergroundSince = Math.Max(1u, Main.GameUpdateCount);
	}

	public Faction Faction => BotWorldSystem.Factions[FactionId];
	public bool IsAlive => Npc != null;
	public Vector2 Center => Npc?.Center ?? Avatar.Center;
	public Point CenterTile => Center.ToTileCoordinates();

	public NPC Npc
	{
		get
		{
			if (NpcIndex < 0)
				return null;
			var npc = Main.npc[NpcIndex];
			return npc.active && npc.ModNPC is BotNPC body && body.BotId == Id ? npc : null;
		}
	}

	public static Bot Create(int id, Faction faction, UnifiedRandom rand, System.Collections.Generic.ISet<string> takenNames)
	{
		string name = FreshName(takenNames, rand, id);
		return new Bot(id, faction.Id, name, Personality.Roll(rand), AvatarFactory.Create(name, faction.Color, rand));
	}

	// A pool name no one in `taken` already has; once the pool is exhausted, a pool
	// name suffixed with the bot id (always unique). Used both when rolling a fresh
	// buddy and when breaking a name clash between the map-bound and player-bound
	// crews, which are named from separate saves and can arrive sharing a name.
	public static string FreshName(System.Collections.Generic.ISet<string> taken, UnifiedRandom rand, int id)
	{
		var available = NamePool.Where(candidate => !taken.Contains(candidate)).ToArray();
		return available.Length > 0 ? available[rand.Next(available.Length)] : $"{NamePool[rand.Next(NamePool.Length)]}{id}";
	}

	string WallDistance() =>
		Main.wofNPCIndex >= 0 && Main.npc[Main.wofNPCIndex].active ? $"{Math.Abs(Main.npc[Main.wofNPCIndex].Center.X - Center.X) / 16f:0}" : "-";

	public void Die()
	{
		var npc = Npc;
		if (npc == null)
			return;
		BotDiagnostics.Log(this, $"died at {CenterTile} from {Vitals.LastDamageSource} while {Brain.Current?.NameKey} ({Brain.GoalName}); obsidianSkin={Avatar.HasBuff(Terraria.ID.BuffID.ObsidianSkin)} fireWalk={Avatar.fireWalk} heals={Inventory.Items(Avatar).Where(item => item.potion && item.healLife > 0).Sum(item => item.stack)} defense={Avatar.statDefense} shots={Hands.ShotsFired} wall={WallDistance()} lifeRegen={Avatar.lifeRegen} buffs=[{string.Join(",", Avatar.buffType.Where((type, slot) => type > 0 && Avatar.buffTime[slot] > 0).Select(type => Lang.GetBuffName(type)))}] wet={npc.wet} lavaWet={npc.lavaWet}");
		Hands.ShotsFired = 0;
		GearWatch.Forget(Id);
		BotVitals.SyncAvatar(npc, Avatar);
		Main.NewText(Language.GetTextValue("Mods.MineBuddies.UI.BotDied", Name), Faction.Color);
		RespawnTicks = BotVitals.RespawnDelay(npc.Center);
		Vitals.OnDeath();
		npc.active = false;
		NpcIndex = -1;
		SavedFeetPosition = null;
		Brain.Reset();
		diedAt = Math.Max(1u, Main.GameUpdateCount);
		UpgradeAfterDeath = true;
		undergroundSince = 0;
		Motor.Stop();
		Grapple.Release(npc, jump: false);
	}

	public TagCompound Save()
	{
		var tag = new TagCompound
		{
			["id"] = Id,
			["faction"] = FactionId,
			["name"] = Name,
			["binding"] = (int)Binding,
			["ownerPlayer"] = OwnerPlayerName,
			["followDistance"] = FollowDistanceTiles,
			["personality"] = Personality.Save(),
			["avatar"] = AvatarStorage.Save(Avatar)
		};
		var npc = Npc;
		if (npc != null)
			tag["feet"] = npc.Bottom;
		if (OutpostBed is Point bed)
		{
			tag["outpostX"] = bed.X;
			tag["outpostY"] = bed.Y;
		}
		if (HoldAnchor is Vector2 hold)
			tag["holdAnchor"] = hold;
		return tag;
	}

	public static Bot Load(TagCompound tag)
	{
		var bot = new Bot(
			tag.GetInt("id"),
			tag.GetInt("faction"),
			tag.GetString("name"),
			Personality.Load(tag.GetCompound("personality")),
			AvatarStorage.Load(tag.GetCompound("avatar")));
		bot.Binding = (SaveBinding)tag.GetInt("binding");
		bot.OwnerPlayerName = tag.GetString("ownerPlayer");
		if (tag.ContainsKey("followDistance"))
			bot.FollowDistanceTiles = tag.GetInt("followDistance");
		if (tag.ContainsKey("feet"))
			bot.SavedFeetPosition = tag.Get<Vector2>("feet");
		if (tag.ContainsKey("outpostX"))
			bot.OutpostBed = new Point(tag.GetInt("outpostX"), tag.GetInt("outpostY"));
		if (tag.ContainsKey("holdAnchor"))
			bot.HoldAnchor = tag.Get<Vector2>("holdAnchor");
		return bot;
	}
}
