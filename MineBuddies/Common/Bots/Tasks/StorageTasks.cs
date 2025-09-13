using System;
using System.Linq;
using MineBuddies.Common.Building;
using MineBuddies.Common.Planning;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

public abstract class ChestVisitTask : BotTask
{
	const int HandlingTicks = 20;

	int handlingTimer;

	protected ChestVisitTask(Bot bot) : base(bot) { }

	protected abstract Chest PickChest();
	protected abstract void UseChest(Chest chest);

	public override void Start()
	{
		base.Start();
		handlingTimer = 0;
	}

	public override void Tick()
	{
		var chest = PickChest();
		if (chest == null)
		{
			IsFinished = true;
			return;
		}
		var tile = BaseStorage.TileOf(chest);
		if (!Bot.Hands.CanReach(null, tile))
		{
			// A store/withdraw/tidy/donation chore whose chest is in the settlement but a long trip
			// away: mirror straight to the base so a full-bag buddy out in the field can always get
			// home to empty it, wherever the respawn point happens to be (not only when it lands in
			// the settlement). This is the fix for far-ranging buddies whose bags never freed.
			if (RecallForBaseChore(tile))
				return;
			if (!TravelOrTunnel(tile.ToWorldCoordinates(16f, 16f), 24f))
				IsFinished = true;
			return;
		}
		Bot.Motor.Stop();
		Bot.Motor.Face(tile.ToWorldCoordinates());
		if (handlingTimer++ == 0)
			SoundEngine.PlaySound(SoundID.MenuOpen, tile.ToWorldCoordinates());
		if (handlingTimer < HandlingTicks)
			return;
		UseChest(chest);
		Bot.Watchdog.RecordProgress();
		SoundEngine.PlaySound(SoundID.MenuClose, tile.ToWorldCoordinates());
		IsFinished = true;
	}
}

public sealed class StoreTask : ChestVisitTask
{
	const int FullishSlots = 40;
	const int PurgeBelowFreeSlots = 20;
	const int OpportunisticSlots = 30;
	const int MinimumStoreBatch = 8;
	const int CrampedSlots = 3;
	const float NearBase = 16f * 12f;
	const float NearBaseStore = 16f * 35f; // within this of base, offload surplus even mid-mining
	const float SurplusTreasurePriority = 45f;
	const float StoreAfterDeathPriority = 82f;
	const float HomeTidyPriority = 42f;

	public StoreTask(Bot bot) : base(bot) { }

	public override string NameKey => "Store";

	// After a visit that shelved nothing (no category chest has room for what we carry — e.g. an
	// unfinished base with only an ore shelf, which the ore-protection rule won't let other kinds
	// spill onto), stand down from storing for a bit. Otherwise a full-bag buddy re-picks Store every
	// tick and just opens the chest over and over (the endless chest sound) while never offloading —
	// and, being higher priority than building, it also starves the build crew that would add the
	// missing shelves. Yielding lets it build/do other work; it retries once the cooldown passes.
	const uint StoreFutileCooldown = 300;
	const int DropAfterFutileStores = 2; // this many visits that shelved nothing → start ditching surplus
	const int DropBatchPerVisit = 6;     // how many junk stacks to dump on the ground each time
	uint futileUntil;
	int futileStreak;

	public override float Evaluate()
	{
		if (Main.GameUpdateCount < futileUntil)
			return 0f;
		int used = Inventory.UsedSlots(Avatar);
		if (!BaseStorage.HasRoom(Bot.Faction) && (used < FullishSlots || !Junk.StorageHasClutter(Bot, BaseStorage.Chests(Bot.Faction))))
			return 0f;
		if (StatBoosters.CarriesBoostersToShare(Bot))
		{
			Detail = Terraria.Localization.Language.GetTextValue("Mods.MineBuddies.UI.SharingBoosters");
			return 55f;
		}
		Detail = "";
		bool atBase = Vector2.Distance(Bot.Center, Bot.Faction.BaseCenter) < NearBase;
		float score = atBase && Kit.CarriesSurplusTreasure(Bot) ? SurplusTreasurePriority : 0f;
		bool hasItemsToStore = Kit.ItemsToStore(Bot).Any();
		if (atBase && Bot.StoreAfterDeath && !Bot.UpgradeAfterDeath && hasItemsToStore)
			return StoreAfterDeathPriority;
		// A (nearly) full bag stores urgently — ahead of withdrawing/other work, and wherever it is.
		// This must come before the lower "tidy near base" priority below, or a full bag at base
		// capped at the tidy score and lost to WithdrawTask, leaving the buddy spinning on a
		// withdrawal it had no room to receive. (A full bag can't take in anything anyway.)
		if (hasItemsToStore && used >= FullishSlots && (used >= Inventory.MainSlotCount - CrampedSlots || Kit.ItemsToStore(Bot).Count() >= MinimumStoreBatch))
			return Math.Max(score, 60f + (used - FullishSlots) * 3f);
		// When the player is home, or the buddy is near the base, offload surplus even if the bag is
		// far from full — keep only the working kit and shelve the rest, rather than hauling it.
		if (hasItemsToStore && (FollowedPlayerAtHome() || NearStorage()))
			return Math.Max(score, HomeTidyPriority);
		if (used < OpportunisticSlots || !hasItemsToStore || Bot.CommittedToMining && used < Inventory.MainSlotCount - 1)
			return score;
		return Math.Max(score, atBase ? 40f : 0f);
	}

	bool FollowedPlayerAtHome() =>
		Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers
		&& Main.player[Bot.FollowPlayer] is { active: true } owner
		&& StorageBase.WithinHomeZone(owner.Center);

	bool NearStorage()
	{
		if (Vector2.Distance(Bot.Center, Bot.Faction.BaseCenter) < NearBaseStore)
			return true;
		foreach (var chest in BaseStorage.Chests(Bot.Faction))
			if (Vector2.Distance(Bot.Center, BaseStorage.TileOf(chest).ToWorldCoordinates()) < NearBaseStore)
				return true;
		return false;
	}

	protected override Chest PickChest()
	{
		// Walk to a chest of a category we are actually carrying, so each item lands on
		// its own shelf. Only if no matching row has room do we fall back to any chest.
		var categories = Kit.ItemsToStore(Bot).Select(BaseStorage.CategoryOf).ToHashSet();
		return BaseStorage.ChestWithRoomFor(Bot.Faction, categories, Bot.Center)
			?? BaseStorage.ChestWithRoom(Bot.Faction, Bot.Center)
			?? BaseStorage.Chests(Bot.Faction).OrderBy(chest => Vector2.DistanceSquared(Bot.Center, BaseStorage.TileOf(chest).ToWorldCoordinates())).FirstOrDefault();
	}

	protected override void UseChest(Chest chest)
	{
		var reachable = BaseStorage.Chests(Bot.Faction)
			.Where(candidate => Bot.Hands.CanReach(null, BaseStorage.TileOf(candidate)))
			.ToList();
		if (!reachable.Contains(chest))
			reachable.Add(chest);
		if (BaseStorage.FreeSlots(Bot.Faction) < PurgeBelowFreeSlots)
			Junk.PurgeStorage(Bot, BaseStorage.Chests(Bot.Faction));
		int stored = 0;
		foreach (var item in Kit.ItemsToStore(Bot))
		{
			var category = BaseStorage.CategoryOf(item);
			// Prefer the item's own category chest, then the Misc overflow row, then any
			// chest in reach so a store always makes progress (never loops storing
			// nothing). PickChest has already walked us to the right row where it could,
			// and TidyStorageTask later relocates anything that had to fall back here.
			// When it does spill onto another category's shelf, spill onto the top (least
			// important) shelves first and leave the bottom ones alone, so the heavily used
			// low rows — ore on the very bottom — stay clean and keep room for their own kind.
			var ordered = reachable
				// Prefer the item's own shelf, then any other non-ore shelf, and only spill onto the
				// ore shelf as a LAST resort. The ore shelf is the bottom row the player watches, so
				// keep other kinds off it while anything else has room — but spilling there beats
				// storing nothing: on an unfinished base whose only chest is the ore shelf, refusing it
				// outright stranded every surplus, so full-bag buddies looped forever on Store (never
				// freeing a slot to pick up stone and build the missing shelves). TidyStorageTask
				// relocates whatever lands here once a proper shelf exists.
				.OrderBy(candidate => BaseStorage.CategoryOfChest(Bot.Faction, candidate) == category ? 0
					: BaseStorage.CategoryOfChest(Bot.Faction, candidate) == BuddyShelfCategory.Ores ? 2 : 1)
				.ThenBy(candidate => BaseStorage.CategoryOfChest(Bot.Faction, candidate) == BuddyShelfCategory.Misc ? 0 : 1)
				.ThenBy(candidate => candidate.y)
				.ThenBy(BaseStorage.FillKey); // within a row, pack from the entrance (anchor) side first
			foreach (var target in ordered)
			{
				int before = item.stack;
				var leftover = BaseStorage.Deposit(target, item.Clone());
				int moved = before - (leftover.IsAir ? 0 : leftover.stack);
				item.stack -= moved;
				stored += moved;
				if (item.stack <= 0)
				{
					item.TurnToAir();
					break;
				}
			}
		}
		BotDiagnostics.Log(Bot, $"stored {stored} items by category");
		// Nothing fit anywhere reachable (an unfinished base with no shelf for what we carry): stand
		// down from storing for a bit so we don't just reopen the chest forever and so the build crew
		// can add the missing shelves. A store that shelved something clears the cooldown.
		if (stored == 0 && Kit.ItemsToStore(Bot).Any())
		{
			futileUntil = Main.GameUpdateCount + StoreFutileCooldown;
			// After a couple of visits that offloaded nothing, there is genuinely nowhere to put this
			// surplus (the base isn't built out, its shelves can't take it, and expansion is blocked).
			// Rather than keep a full bag forever and freeze, ditch the junkiest surplus on the ground
			// so the bag frees up and the buddy can get back to building/working.
			if (++futileStreak >= DropAfterFutileStores)
				Junk.DropUnstorableSurplus(Bot, DropBatchPerVisit);
		}
		else
		{
			futileUntil = 0;
			futileStreak = 0;
		}
		Bot.FinishChoresAfterDeath();
	}
}

public sealed class WithdrawTask : ChestVisitTask
{
	WithdrawStep step;

	public WithdrawTask(Bot bot) : base(bot) { }

	public override string NameKey => "Withdraw";

	public override float Evaluate()
	{
		if (Bot.Brain.Plan is not WithdrawStep withdraw)
			return 0f;
		step = withdraw;
		// Never spin on a withdrawal the bag has no room to receive — yield so the store task frees
		// space first (a full buddy stuck on Withdraw was the "bag full, never empties" bug).
		if (!Inventory.HasRoomForType(Avatar, withdraw.ItemType))
			return 0f;
		Detail = $"{Lang.GetItemNameValue(withdraw.ItemType)} x{withdraw.Amount}";
		return 65f;
	}

	protected override Chest PickChest() => step == null ? null : BaseStorage.ChestWith(Bot.Faction, step.ItemType, Bot.Center);

	protected override void UseChest(Chest chest)
	{
		int taken = BaseStorage.Withdraw(Avatar, chest, step.ItemType, step.Amount);
		if (taken > 0)
			Bot.WithdrawnAt[step.ItemType] = Main.GameUpdateCount;
		BotDiagnostics.Log(Bot, $"withdrew {Lang.GetItemNameValue(step.ItemType)} x{taken}");
	}
}

// Re-sorts the base's own shelves: when the player drops items straight into the wrong
// category chest, a buddy lifts the misfiled stacks into its hands and carries them to
// the right shelf itself — a self-contained two-phase chore so a small batch is never
// left stranded waiting on the (slot-count-gated) store task. Low priority: it never
// pre-empts real work, but once it has lifted a batch it stays on until the batch is
// re-filed (the items live in the bot's inventory meanwhile, so none are lost).
public sealed class TidyStorageTask : BotTask
{
	const int HandlingTicks = 20;
	const int RoomNeededSlots = 10;
	const int MaxTypesPerVisit = 8;
	const float TripRadius = 24f;
	const float NearBaseRange = 16f * 60f;
	const float AtBasePriority = 48f; // above routine store (40) / mining, below follow-catch-up & combat

	int timer;
	bool delivering;

	public TidyStorageTask(Bot bot) : base(bot) { }

	public override string NameKey => "TidyStorage";

	public override void Start()
	{
		base.Start();
		timer = 0;
		delivering = false;
	}

	static string TidyingDetail => Terraria.Localization.Language.GetTextValue("Mods.MineBuddies.UI.TidyingStorage");

	public override float Evaluate()
	{
		// Mid-move: finish re-filing the lifted batch before anything else store-related.
		if (delivering && Kit.ItemsToStore(Bot).Any())
		{
			Detail = TidyingDetail;
			return AtBasePriority;
		}
		if (Inventory.UsedSlots(Avatar) > Inventory.MainSlotCount - RoomNeededSlots || !BaseStorage.HasFixableMisplaced(Bot.Faction))
			return 0f;
		Detail = TidyingDetail;
		// When a buddy is at the base it tidies the shelves ahead of routine storing/mining so
		// the base actually gets sorted (the player drops items into the wrong rows, and a
		// category change leaves the old layout misfiled); away from base it stays low so no
		// buddy treks home from real work just to tidy.
		return Vector2.Distance(Bot.Center, Bot.Faction.BaseCenter) < NearBaseRange ? AtBasePriority : 33f;
	}

	public override void Tick()
	{
		if (delivering)
			Deliver();
		else
			Lift();
	}

	// Walk to a chest holding misfiled items and pull a batch of them into our hands.
	void Lift()
	{
		var source = BaseStorage.ChestWithFixableMisplaced(Bot.Faction, Bot.Center);
		if (source == null)
		{
			IsFinished = true;
			return;
		}
		if (!AtChest(source))
			return;
		if (timer++ < HandlingTicks)
			return;
		timer = 0;
		var shelf = BaseStorage.CategoryOfChest(Bot.Faction, source);
		var room = BaseStorage.CategoriesWithRoom(Bot.Faction);
		// Only lift misfiles that actually have a shelf with room to receive them, so a stack with
		// nowhere to go is left put instead of being carried out and dumped straight back (the churn).
		var types = source.item
			.Where(item => item != null && !item.IsAir && BaseStorage.CategoryOf(item) != shelf && BaseStorage.CanRehome(room, item))
			.Select(item => item.type)
			.Distinct()
			.Take(MaxTypesPerVisit)
			.ToList();
		int pulled = 0;
		foreach (int type in types)
		{
			if (Inventory.UsedSlots(Avatar) >= Inventory.MainSlotCount - 1)
				break;
			pulled += BaseStorage.Withdraw(Avatar, source, type, int.MaxValue);
		}
		BotDiagnostics.Log(Bot, $"lifted {pulled} misfiled items off the {shelf} shelf to re-sort");
		if (pulled == 0)
			IsFinished = true;
		else
			delivering = true;
	}

	// Carry the lifted items to their proper shelves, one chest visit at a time.
	void Deliver()
	{
		var item = Kit.ItemsToStore(Bot).FirstOrDefault();
		if (item == null)
		{
			IsFinished = true;
			return;
		}
		var category = BaseStorage.CategoryOf(item);
		var target = BaseStorage.ChestWithRoomFor(Bot.Faction, Single(category), Bot.Center)
			?? BaseStorage.ChestWithRoomFor(Bot.Faction, Single(BuddyShelfCategory.Misc), Bot.Center);
		if (target == null)
		{
			// Every matching shelf is full — leave the rest in hand for the store task /
			// shelf expansion to deal with, and stop so we are not circling pointlessly.
			IsFinished = true;
			return;
		}
		if (!AtChest(target))
			return;
		if (timer++ < HandlingTicks)
			return;
		timer = 0;
		var reachable = BaseStorage.Chests(Bot.Faction).Where(chest => Bot.Hands.CanReach(null, BaseStorage.TileOf(chest))).ToList();
		foreach (var storable in Kit.ItemsToStore(Bot).ToList())
		{
			var cat = BaseStorage.CategoryOf(storable);
			var ordered = reachable
				.Where(chest => BaseStorage.CategoryOfChest(Bot.Faction, chest) is var cc && (cc == cat || cc == BuddyShelfCategory.Misc))
				.OrderBy(chest => BaseStorage.CategoryOfChest(Bot.Faction, chest) == cat ? 0 : 1);
			foreach (var chest in ordered)
			{
				int before = storable.stack;
				var leftover = BaseStorage.Deposit(chest, storable.Clone());
				storable.stack -= before - (leftover.IsAir ? 0 : leftover.stack);
				if (storable.stack <= 0)
				{
					storable.TurnToAir();
					break;
				}
			}
		}
	}

	bool AtChest(Chest chest)
	{
		var tile = BaseStorage.TileOf(chest);
		if (Bot.Hands.CanReach(null, tile))
		{
			Bot.Motor.Stop();
			Bot.Motor.Face(tile.ToWorldCoordinates());
			return true;
		}
		if (!TravelOrTunnel(tile.ToWorldCoordinates(16f, 16f), TripRadius))
			IsFinished = true;
		return false;
	}

	static System.Collections.Generic.HashSet<BuddyShelfCategory> Single(BuddyShelfCategory category) => new() { category };
}
