using System.Collections.Generic;
using System.IO;
using MineBuddies.Common.Bots;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

// Multiplayer glue. The host runs every buddy's AI and vanilla syncs the NPC
// bodies, but only the host owns the hidden avatar Player that carries the
// armour and held item. So the host streams a compact appearance + pose for each
// buddy and every client rebuilds a local avatar to draw over the synced body.
public static class BuddyNet
{
	public static readonly Dictionary<int, Player> ClientAvatars = new();
	// Rod type + bobber position (relative to the body) for each buddy that is fishing.
	public static readonly Dictionary<int, (int pole, Vector2 offset)> ClientBobbers = new();

	public static void Reset()
	{
		ClientAvatars.Clear();
		ClientBobbers.Clear();
	}

	static Mod Mod => ModContent.GetInstance<MineBuddies>();

	public static void BroadcastAppearance(Bot bot)
	{
		if (Main.netMode != NetmodeID.Server)
			return;
		var packet = Mod.GetPacket();
		packet.Write((byte)BuddyMessage.Appearance);
		WriteAppearance(packet, bot);
		packet.Send();
	}

	public static void SendAllTo(int toClient)
	{
		if (Main.netMode != NetmodeID.Server)
			return;
		foreach (var bot in BotWorldSystem.Bots)
		{
			var packet = Mod.GetPacket();
			packet.Write((byte)BuddyMessage.Appearance);
			WriteAppearance(packet, bot);
			packet.Send(toClient);
		}
	}

	public static void BroadcastPoses()
	{
		if (Main.netMode != NetmodeID.Server)
			return;
		foreach (var bot in BotWorldSystem.Bots)
		{
			if (!bot.IsAlive)
				continue;
			var packet = Mod.GetPacket();
			packet.Write((byte)BuddyMessage.Pose);
			WritePose(packet, bot);
			packet.Send();
		}
	}

	static void WriteAppearance(BinaryWriter writer, Bot bot)
	{
		var avatar = bot.Avatar;
		writer.Write(bot.Id);
		writer.Write(bot.Name);
		writer.Write((byte)avatar.team);
		writer.Write((byte)avatar.skinVariant);
		writer.Write(avatar.hair);
		WriteColor(writer, avatar.hairColor);
		WriteColor(writer, avatar.skinColor);
		WriteColor(writer, avatar.eyeColor);
		WriteColor(writer, avatar.shirtColor);
		WriteColor(writer, avatar.underShirtColor);
		WriteColor(writer, avatar.pantsColor);
		WriteColor(writer, avatar.shoeColor);
		for (int slot = 0; slot < 3; slot++)
			writer.Write(avatar.armor[slot].type);
	}

	static void WritePose(BinaryWriter writer, Bot bot)
	{
		var avatar = bot.Avatar;
		writer.Write(bot.Id);
		writer.Write((sbyte)avatar.direction);
		writer.Write(avatar.selectedItem >= 0 && avatar.selectedItem < avatar.inventory.Length ? avatar.inventory[avatar.selectedItem].type : ItemID.None);
		writer.Write((byte)System.Math.Clamp(avatar.itemAnimation, 0, 255));
		bool fishing = bot.FishingBobber.HasValue && bot.FishingPole != null;
		writer.Write(fishing);
		if (fishing)
		{
			writer.Write(bot.FishingPole.type);
			var offset = bot.FishingBobber.Value - bot.Center;
			writer.Write((short)System.Math.Clamp(offset.X, short.MinValue, short.MaxValue));
			writer.Write((short)System.Math.Clamp(offset.Y, short.MinValue, short.MaxValue));
		}
	}

	public static void ReceiveAppearance(BinaryReader reader)
	{
		int id = reader.ReadInt32();
		var avatar = AvatarFor(id);
		avatar.name = reader.ReadString();
		avatar.team = reader.ReadByte();
		avatar.skinVariant = reader.ReadByte();
		avatar.hair = reader.ReadInt32();
		avatar.hairColor = ReadColor(reader);
		avatar.skinColor = ReadColor(reader);
		avatar.eyeColor = ReadColor(reader);
		avatar.shirtColor = ReadColor(reader);
		avatar.underShirtColor = ReadColor(reader);
		avatar.pantsColor = ReadColor(reader);
		avatar.shoeColor = ReadColor(reader);
		for (int slot = 0; slot < 3; slot++)
		{
			int type = reader.ReadInt32();
			avatar.armor[slot] = new Item();
			if (type > ItemID.None)
				avatar.armor[slot].SetDefaults(type);
		}
	}

	public static void ReceivePose(BinaryReader reader)
	{
		int id = reader.ReadInt32();
		var avatar = AvatarFor(id);
		avatar.direction = reader.ReadSByte();
		int held = reader.ReadInt32();
		avatar.inventory[0] = new Item();
		if (held > ItemID.None)
			avatar.inventory[0].SetDefaults(held);
		avatar.selectedItem = 0;
		avatar.itemAnimation = reader.ReadByte();
		if (reader.ReadBoolean())
		{
			int pole = reader.ReadInt32();
			ClientBobbers[id] = (pole, new Vector2(reader.ReadInt16(), reader.ReadInt16()));
		}
		else
			ClientBobbers.Remove(id);
	}

	static Player AvatarFor(int id)
	{
		if (ClientAvatars.TryGetValue(id, out var avatar))
			return avatar;
		avatar = new Player { active = false, statLifeMax = 100, statLife = 100 };
		ClientAvatars[id] = avatar;
		return avatar;
	}

	static void WriteColor(BinaryWriter writer, Color color)
	{
		writer.Write(color.R);
		writer.Write(color.G);
		writer.Write(color.B);
	}

	static Color ReadColor(BinaryReader reader) => new(reader.ReadByte(), reader.ReadByte(), reader.ReadByte());
}
