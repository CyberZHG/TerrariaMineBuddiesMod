using System.IO;
using MineBuddies.Common.Systems;
using Terraria.ModLoader;

namespace MineBuddies;

public enum BuddyMessage : byte
{
	Appearance,
	Pose,
	InspectRequest,
	InspectReply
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
			case BuddyMessage.Pose:
				BuddyNet.ReceivePose(reader);
				break;
			case BuddyMessage.InspectRequest:
				Common.Bots.BuddyInspector.ReceiveRequest(reader, whoAmI);
				break;
			case BuddyMessage.InspectReply:
				Common.Bots.BuddyInspector.ReceiveReply(reader);
				break;
		}
	}
}
