using MineBuddies.Common.World;
using Microsoft.Xna.Framework;
using Terraria;

namespace MineBuddies.Common.Bots.Tasks;

// Buddies never fell trees on their own. Only while the followed player is
// actually swinging an axe at a tree do the nearby buddies pitch in — and they
// chop the root (base) of that same tree. Like HelpMine, the wood is left for
// the player, who is right there.
public sealed class HelpChopTask : BotTask
{
	public HelpChopTask(Bot bot) : base(bot)
	{
	}

	public override string NameKey => "HelpChop";

	const float Score = 70f;
	const int PlayerReachTiles = 4;
	const int EngageTiles = 30;

	Point? target;

	public override float Evaluate()
	{
		target = null;
		if (Bot.Npc == null || !Bot.Hands.HasAxe)
			return 0f;
		var owner = Owner();
		if (owner == null || owner.HeldItem is not { axe: > 0 } || !(owner.controlUseItem || owner.itemAnimation > 0))
			return 0f;
		if (TreeRootBeingChopped(owner) is not Point root)
			return 0f;
		if (DistanceTiles(root, Bot.CenterTile) > EngageTiles)
			return 0f;
		target = root;
		Detail = "";
		return Score;
	}

	Player Owner() => Bot.FollowPlayer >= 0 && Bot.FollowPlayer < Main.maxPlayers && Main.player[Bot.FollowPlayer] is { active: true, dead: false } player ? player : null;

	// The player chops the tile under their cursor; approximate the worked tree as
	// the nearest trunk within arm's reach of them, then walk down to its root.
	Point? TreeRootBeingChopped(Player owner)
	{
		var center = owner.Center.ToTileCoordinates();
		Point? nearest = null;
		int bestDistance = int.MaxValue;
		for (int x = center.X - PlayerReachTiles; x <= center.X + PlayerReachTiles; x++)
		{
			for (int y = center.Y - PlayerReachTiles; y <= center.Y + PlayerReachTiles; y++)
			{
				if (!WorldGen.InWorld(x, y, 5) || !IsTrunk(x, y))
					continue;
				int distance = (x - center.X) * (x - center.X) + (y - center.Y) * (y - center.Y);
				if (distance < bestDistance)
				{
					nearest = new Point(x, y);
					bestDistance = distance;
				}
			}
		}
		return nearest is Point trunk ? RootOf(trunk) : null;
	}

	static Point RootOf(Point trunk)
	{
		int y = trunk.Y;
		while (IsTrunk(trunk.X, y + 1))
			y++;
		return new Point(trunk.X, y);
	}

	static bool IsTrunk(int x, int y)
	{
		var tile = Main.tile[x, y];
		return tile.HasTile && TileQuery.IsChoppableTree(tile.TileType);
	}

	static int DistanceTiles(Point a, Point b) => System.Math.Max(System.Math.Abs(a.X - b.X), System.Math.Abs(a.Y - b.Y));

	public override void Tick()
	{
		if (target is not Point root || !IsTrunk(root.X, root.Y) || !(Bot.Hands.BestAxe is { } axe))
		{
			IsFinished = true;
			return;
		}
		if (Bot.Hands.CanReach(axe, root))
		{
			Bot.Motor.Stop();
			Bot.Motor.Face(root.ToWorldCoordinates());
			Bot.Hands.Chop(root);
			Accomplished = true;
			return;
		}
		Bot.Motor.MoveTo(root.ToWorldCoordinates(), 24f);
		if (Bot.Motor.IsStalled)
			IsFinished = true;
	}
}
