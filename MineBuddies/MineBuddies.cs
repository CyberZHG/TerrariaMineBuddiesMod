using System.IO;
using MineBuddies.Common.Systems;
using Terraria.ModLoader;

namespace MineBuddies;

public enum BuddyMessage : byte
{
	Appearance,
	State,
	InspectRequest,
	InspectReply,
	Orders,
	Swing,
	Squad
}

public sealed class MineBuddies : Mod
{
	public override void HandlePacket(BinaryReader reader, int whoAmI)
	{
		var message = (BuddyMessage)reader.ReadByte();
		switch (message)
		{
			case BuddyMessage.Appearance:
				BuddyNet.ReceiveAppearance(reader);
				break;
			case BuddyMessage.State:
				BuddyNet.ReceiveState(reader);
				break;
			case BuddyMessage.InspectRequest:
				Common.Bots.BuddyInspector.ReceiveRequest(reader, whoAmI);
				break;
			case BuddyMessage.InspectReply:
				Common.Bots.BuddyInspector.ReceiveReply(reader);
				break;
			case BuddyMessage.Orders:
				BuddyOrders.Receive(reader, whoAmI);
				break;
			case BuddyMessage.Swing:
				BuddyNet.ReceiveSwing(reader);
				break;
			case BuddyMessage.Squad:
				SquadDirectives.Receive(reader, whoAmI);
				break;
		}
	}
}
