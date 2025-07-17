using MineBuddies.Common.Building;
using MineBuddies.Common.Navigation;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

// R20: when the player is working an ore vein (not plain dirt/stone), the more
// mining-minded buddies come help clear the connected ore. They do not pick the
// drops up — DropRules leaves them for the player, who is right there.
public sealed class HelpMineTask : BotTask
{
	public HelpMineTask(Bot bot) : base(bot)
	{
	}

	public override string NameKey => "HelpMine";

	const float Score = 72f;
	const int HelpRadius = 11;
	const float HelperMiningTrait = 0.45f;

	Point? target;

	public override float Evaluate()
	{
		target = null;
		if (Bot.Npc == null || Traits.Mining < HelperMiningTrait)
			return 0f;
		var owner = Owner();
		if (owner == null || owner.HeldItem is not { pick: > 0 })
			return 0f;
		target = FindOreNear(owner.Center.ToTileCoordinates());
		if (target == null)
			return 0f;
		Detail = TileID.Search.GetName(Main.tile[target.Value.X, target.Value.Y].TileType);
		return Score;
	}

	Player Owner() => Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers && Main.player[Bot.FollowPlayer] is { active: true, dead: false } player ? player : null;

	Point? FindOreNear(Point center)
	{
		int power = Bot.Hands.BestPickaxe?.pick ?? 0;
		if (power <= 0)
			return null;
		Point? best = null;
		int bestDistance = int.MaxValue;
		for (int x = center.X - HelpRadius; x <= center.X + HelpRadius; x++)
		{
			for (int y = center.Y - HelpRadius; y <= center.Y + HelpRadius; y++)
			{
				if (!WorldGen.InWorld(x, y, 5) || !IsOre(x, y, power))
					continue;
				int distance = (x - Bot.CenterTile.X) * (x - Bot.CenterTile.X) + (y - Bot.CenterTile.Y) * (y - Bot.CenterTile.Y);
				if (distance < bestDistance)
				{
					best = new Point(x, y);
					bestDistance = distance;
				}
			}
		}
		return best;
	}

	static bool IsOre(int x, int y, int power)
	{
		var tile = Main.tile[x, y];
		if (!tile.HasTile || HouseInspector.IsProtected(x, y))
			return false;
		int type = tile.TileType;
		bool ore = OpportunisticMineTask.OreTiers.ContainsKey(type) || OpportunisticMineTask.GemDrops.ContainsKey(type);
		return ore && PickRequirement.MinimumPick(type, x, y) <= power && WorldGen.CanKillTile(x, y);
	}

	public override void Tick()
	{
		// Case 2: reaching the player's vein may mean digging the block over it.
		Bot.Motor.DiggingAllowed = true;
		if (target is not Point tile || !IsOre(tile.X, tile.Y, Bot.Hands.BestPickaxe?.pick ?? 0))
		{
			IsFinished = true;
			return;
		}
		var pick = Bot.Hands.BestPickaxe;
		if (pick != null && Bot.Hands.CanReach(pick, tile))
		{
			Bot.Motor.Stop();
			Bot.Motor.Face(tile.ToWorldCoordinates());
			Bot.Hands.Dig(tile);
			Accomplished = true;
			return;
		}
		Bot.Motor.MoveTo(tile.ToWorldCoordinates(), 24f);
		if (Bot.Motor.IsStalled)
			IsFinished = true;
	}
}
