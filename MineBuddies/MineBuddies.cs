using System.IO;
using MineBuddies.Common.Systems;
using Terraria.ModLoader;

namespace MineBuddies;

public enum BuddyMessage : byte
{
	Appearance,
	Pose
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
		}
	}
}
