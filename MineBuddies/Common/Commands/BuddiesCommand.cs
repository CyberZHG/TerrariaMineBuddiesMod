using Terraria.ModLoader;
using MineBuddies.Common.Systems;

namespace MineBuddies.Common.Commands;

// /buddies <work|follow|hold|nodig|noplace|status> — standing orders for every buddy.
// In multiplayer this runs on the host, which applies the change and echoes it back.
public sealed class BuddiesCommand : ModCommand
{
	public override CommandType Type => CommandType.Chat;
	public override string Command => "buddies";
	public override string Usage => "/buddies <work|hold|nodig|noplace|near|default|far|status>";
	public override string Description => "Set standing orders for all buddies.";

	public override void Action(CommandCaller caller, string input, string[] args)
	{
		string verb = args.Length > 0 ? args[0].ToLowerInvariant() : "status";
		switch (verb)
		{
			case "work":
			case "normal":
				BuddyOrders.SetMode(OrderMode.Normal);
				break;
			case "hold":
			case "stay":
			case "wait":
				BuddyOrders.SetMode(OrderMode.Hold);
				break;
			case "nodig":
			case "dig":
				BuddyOrders.ToggleNoDig();
				break;
			case "noplace":
			case "place":
				BuddyOrders.ToggleNoPlace();
				break;
			case "near":
			case "close":
				BuddyOrders.SetSpacing(FollowSpacing.Near);
				break;
			case "default":
			case "normalspacing":
				BuddyOrders.SetSpacing(FollowSpacing.Default);
				break;
			case "far":
			case "back":
				BuddyOrders.SetSpacing(FollowSpacing.Far);
				break;
			case "spacing":
				BuddyOrders.CycleSpacing();
				break;
			case "status":
				break;
			default:
				caller.Reply("Unknown option. " + Usage);
				return;
		}
		caller.Reply("Buddies: " + BuddyOrders.Describe());
	}
}
