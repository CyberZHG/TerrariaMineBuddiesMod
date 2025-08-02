using System.Collections.Generic;
using System.IO;
using MineBuddies.Common.Bots;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace MineBuddies.Common.Systems;

// Multiplayer glue. The host runs every buddy's AI and owns the hidden avatar
// Player that carries the armour and held item; clients only draw. So the host
// streams a compact appearance (slow) plus a high-frequency state (position,
// velocity, facing, held item and swing progress), and every client rebuilds a
// local avatar and *simulates* it between packets — extrapolating the body along
// its velocity and playing the item-use animation locally — so a buddy glides and
// swings smoothly like a real player instead of snapping on the slow NPC sync.
public static class BuddyNet
{
	public static readonly Dictionary<int, Player> ClientAvatars = new();
	// Rod type + bobber position (relative to the body) for each buddy that is fishing.
	public static readonly Dictionary<int, (int pole, Vector2 offset)> ClientBobbers = new();

	// Client-side motion each buddy's body is extrapolated along between packets.
	sealed class MotionState
	{
		public Vector2 Drawn, AuthPos, AuthVel;
		public uint AuthAt;
		public float Aim;
		public float Rotation;
		public int Slot = -1;
		public bool Seeded;
	}

	static readonly Dictionary<int, MotionState> ClientMotion = new();
	static readonly List<Bot> stateBuffer = new();

	// Grapple anchor (offset from the body) + hook projectile type for each attached
	// buddy, so clients can draw the chain the host no longer has to own alone.
	public static readonly Dictionary<int, (int hook, Vector2 offset)> ClientGrapples = new();

	// Main.player slots this client has parked a buddy avatar in, so avatar-owned
	// projectiles (minions, pets) find a live owner and survive + draw.
	static readonly HashSet<int> clientSlots = new();

	// How hard the drawn body chases the latest authoritative sample each tick, how
	// far off before it just teleports, and how long it keeps coasting on the last
	// known velocity when packets stop (so a stale velocity never flings it away).
	const float MotionSmooth = 0.4f;
	const float MotionSnap = 16f * 12f;
	const uint MaxExtrapolateTicks = 10;

	public static void Reset()
	{
		foreach (int slot in clientSlots)
			if (slot >= 0 && slot < Main.maxPlayers && Main.player[slot] is { } parked && ClientAvatars.ContainsValue(parked))
				Main.player[slot] = new Player();
		clientSlots.Clear();
		ClientAvatars.Clear();
		ClientBobbers.Clear();
		ClientGrapples.Clear();
		ClientMotion.Clear();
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

	// One packet per broadcast carrying every alive buddy's state, sent several
	// times a second. Clients fill the gaps by extrapolation, so this need not run
	// every tick.
	public static void BroadcastState()
	{
		if (Main.netMode != NetmodeID.Server)
			return;
		stateBuffer.Clear();
		foreach (var bot in BotWorldSystem.Bots)
			if (bot.IsAlive && bot.Npc != null)
				stateBuffer.Add(bot);
		if (stateBuffer.Count == 0)
			return;
		var packet = Mod.GetPacket();
		packet.Write((byte)BuddyMessage.State);
		packet.Write((ushort)stateBuffer.Count);
		foreach (var bot in stateBuffer)
			WriteState(packet, bot);
		packet.Send();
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

	static void WriteState(BinaryWriter writer, Bot bot)
	{
		var avatar = bot.Avatar;
		var npc = bot.Npc;
		writer.Write(bot.Id);
		writer.Write(npc.position.X);
		writer.Write(npc.position.Y);
		writer.Write(npc.velocity.X);
		writer.Write(npc.velocity.Y);
		writer.Write((sbyte)avatar.direction);
		// The avatar's player slot, so clients can park it there and let minions/pets
		// (projectiles owned by this slot) find a live owner.
		writer.Write((byte)avatar.whoAmI);
		writer.Write(avatar.selectedItem >= 0 && avatar.selectedItem < avatar.inventory.Length ? avatar.inventory[avatar.selectedItem].type : ItemID.None);
		writer.Write((byte)System.Math.Clamp(avatar.itemAnimation, 0, 255));
		writer.Write((byte)System.Math.Clamp(avatar.itemAnimationMax, 0, 255));
		writer.Write(bot.Hands.AimDirection.ToRotation());
		// So held-out guns and bows aim correctly on clients, not just swing items.
		writer.Write(avatar.itemRotation);
		bool grappling = bot.Grapple.IsAttached && bot.Grapple.Anchor is { } && bot.Grapple.HookProjectile > ProjectileID.None;
		writer.Write(grappling);
		if (grappling)
		{
			writer.Write(bot.Grapple.HookProjectile);
			var offset = bot.Grapple.Anchor.Value - bot.Center;
			writer.Write((short)System.Math.Clamp(offset.X, short.MinValue, short.MaxValue));
			writer.Write((short)System.Math.Clamp(offset.Y, short.MinValue, short.MaxValue));
		}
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

	// Sent the instant a buddy starts a swing, so clients play the animation at once
	// instead of waiting for the next periodic State packet. The host applies damage the
	// same tick the swing starts, so without this the hit landed (HP dropped) a beat
	// before the arm was seen to move on a client.
	public static void BroadcastSwing(Bot bot)
	{
		if (Main.netMode != NetmodeID.Server || bot.Npc == null)
			return;
		var avatar = bot.Avatar;
		var packet = Mod.GetPacket();
		packet.Write((byte)BuddyMessage.Swing);
		packet.Write(bot.Id);
		packet.Write((sbyte)avatar.direction);
		packet.Write(avatar.selectedItem >= 0 && avatar.selectedItem < avatar.inventory.Length ? avatar.inventory[avatar.selectedItem].type : ItemID.None);
		packet.Write((byte)System.Math.Clamp(avatar.itemAnimation, 0, 255));
		packet.Write((byte)System.Math.Clamp(avatar.itemAnimationMax, 0, 255));
		packet.Write(bot.Hands.AimDirection.ToRotation());
		packet.Write(avatar.itemRotation);
		packet.Send();
	}

	public static void ReceiveSwing(BinaryReader reader)
	{
		int id = reader.ReadInt32();
		int direction = reader.ReadSByte();
		int held = reader.ReadInt32();
		int itemAnimation = reader.ReadByte();
		int itemAnimationMax = reader.ReadByte();
		float aim = reader.ReadSingle();
		float rotation = reader.ReadSingle();

		var motion = MotionFor(id);
		motion.Aim = aim;
		motion.Rotation = rotation;

		var avatar = AvatarFor(id);
		avatar.direction = direction;
		if (avatar.inventory[0] is not { } shown || shown.type != held)
		{
			avatar.inventory[0] = new Item();
			if (held > ItemID.None)
				avatar.inventory[0].SetDefaults(held);
		}
		avatar.selectedItem = 0;
		avatar.lastVisualizedSelectedItem = avatar.inventory[0];
		avatar.itemAnimation = itemAnimation;
		avatar.itemAnimationMax = System.Math.Max(itemAnimationMax, 1);
		avatar.itemRotation = rotation;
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

	public static void ReceiveState(BinaryReader reader)
	{
		int count = reader.ReadUInt16();
		for (int n = 0; n < count; n++)
		{
			int id = reader.ReadInt32();
			var pos = new Vector2(reader.ReadSingle(), reader.ReadSingle());
			var vel = new Vector2(reader.ReadSingle(), reader.ReadSingle());
			int direction = reader.ReadSByte();
			int slot = reader.ReadByte();
			int held = reader.ReadInt32();
			int itemAnimation = reader.ReadByte();
			int itemAnimationMax = reader.ReadByte();
			float aim = reader.ReadSingle();
			float rotation = reader.ReadSingle();
			bool grappling = reader.ReadBoolean();
			(int hook, Vector2 offset)? grapple = grappling
				? (reader.ReadInt32(), new Vector2(reader.ReadInt16(), reader.ReadInt16()))
				: null;
			bool fishing = reader.ReadBoolean();
			(int pole, Vector2 offset)? bobber = fishing
				? (reader.ReadInt32(), new Vector2(reader.ReadInt16(), reader.ReadInt16()))
				: null;

			var motion = MotionFor(id);
			motion.AuthPos = pos;
			motion.AuthVel = vel;
			motion.AuthAt = Main.GameUpdateCount;
			motion.Aim = aim;
			motion.Rotation = rotation;
			motion.Slot = slot;
			if (!motion.Seeded)
			{
				motion.Drawn = pos;
				motion.Seeded = true;
			}

			var avatar = AvatarFor(id);
			avatar.direction = direction;
			if (avatar.inventory[0] is not { } shown || shown.type != held)
			{
				avatar.inventory[0] = new Item();
				if (held > ItemID.None)
					avatar.inventory[0].SetDefaults(held);
			}
			avatar.selectedItem = 0;
			avatar.lastVisualizedSelectedItem = avatar.inventory[0];
			// Trust the authoritative swing progress on each packet; the per-tick
			// advance below plays it out smoothly in between.
			avatar.itemAnimation = itemAnimation;
			avatar.itemAnimationMax = System.Math.Max(itemAnimationMax, 1);
			avatar.itemRotation = rotation;

			if (bobber is { } landed)
				ClientBobbers[id] = landed;
			else
				ClientBobbers.Remove(id);

			if (grapple is { } hooked)
				ClientGrapples[id] = hooked;
			else
				ClientGrapples.Remove(id);
		}
	}

	// Called once per tick for each buddy body on a client (from BotNPC.PostAI).
	// Eases the body toward the extrapolated authoritative position and advances the
	// item-use animation one frame, so movement and swings render at full rate.
	public static void ApplyClientState(NPC npc, int botId)
	{
		if (botId < 0 || !ClientMotion.TryGetValue(botId, out var motion) || !motion.Seeded)
			return;
		uint dt = System.Math.Min(Main.GameUpdateCount - motion.AuthAt, MaxExtrapolateTicks);
		var predicted = motion.AuthPos + motion.AuthVel * dt;
		motion.Drawn = Vector2.DistanceSquared(motion.Drawn, predicted) > MotionSnap * MotionSnap
			? predicted
			: Vector2.Lerp(motion.Drawn, predicted, MotionSmooth);
		npc.position = motion.Drawn;
		npc.velocity = motion.AuthVel;
		if (ClientAvatars.TryGetValue(botId, out var avatar))
		{
			if (avatar.itemAnimation > 0)
				avatar.itemAnimation--;
			ParkAvatar(avatar, motion.Slot, npc);
		}
	}

	// Keep the buddy's avatar in its player slot, positioned at the body, so its
	// minions and pets (projectiles owned by that slot) follow it and render. It
	// stays inactive here; the projectile hook flips it active only while their AI
	// runs, mirroring the host's AvatarPresence.
	static void ParkAvatar(Player avatar, int slot, NPC npc)
	{
		if (slot < 0 || slot >= Main.maxPlayers)
			return;
		avatar.whoAmI = slot;
		avatar.position = npc.position;
		avatar.active = false;
		avatar.dead = false;
		Main.player[slot] = avatar;
		clientSlots.Add(slot);
	}

	public static bool HasClientAvatar(int slot) => clientSlots.Contains(slot);

	// Scoped presence for a parked client avatar: make it look like a live owner
	// while an avatar-owned projectile updates, then restore.
	public readonly struct ClientPresence : System.IDisposable
	{
		readonly int slot;
		readonly bool wasActive;

		public ClientPresence(int slot)
		{
			this.slot = slot;
			wasActive = slot >= 0 && slot < Main.maxPlayers && Main.player[slot] is { active: true };
			if (slot >= 0 && slot < Main.maxPlayers && Main.player[slot] is { } avatar)
			{
				avatar.active = true;
				avatar.dead = false;
			}
		}

		public void Dispose()
		{
			if (slot >= 0 && slot < Main.maxPlayers && Main.player[slot] is { } avatar)
				avatar.active = wasActive;
		}
	}

	public static float ClientAim(int botId) => ClientMotion.TryGetValue(botId, out var motion) ? motion.Aim : 0f;

	// The last synced item rotation, so held-out weapons keep aiming between draws
	// (ResetEffects/PlayerFrame may otherwise clear it).
	public static float ClientItemRotation(int botId) => ClientMotion.TryGetValue(botId, out var motion) ? motion.Rotation : 0f;

	static MotionState MotionFor(int id)
	{
		if (!ClientMotion.TryGetValue(id, out var motion))
			ClientMotion[id] = motion = new MotionState();
		return motion;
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
