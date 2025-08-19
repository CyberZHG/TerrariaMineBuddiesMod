using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace MineBuddies.Common.Bots.Tasks;

// Frees a bound/captive town NPC (the Bound Goblin, Webbed Stylist, Sleeping Angler, …) a buddy
// comes across, by walking to it and setting it loose the way a player would.
public sealed class RescueTask : BotTask
{
	public static readonly Dictionary<int, int> RescuedForms = new()
	{
		[NPCID.BoundGoblin] = NPCID.GoblinTinkerer,
		[NPCID.BoundWizard] = NPCID.Wizard,
		[NPCID.BoundMechanic] = NPCID.Mechanic,
		[NPCID.WebbedStylist] = NPCID.Stylist,
		[NPCID.SleepingAngler] = NPCID.Angler,
		[NPCID.BartenderUnconscious] = NPCID.DD2Bartender,
		[NPCID.GolferRescue] = NPCID.Golfer
	};

	const float NoticeRange = 16f * 130f;
	int target = -1;

	public RescueTask(Bot bot) : base(bot) { }

	public override string NameKey => "Rescue";

	public override float Evaluate()
	{
		target = FindBound();
		if (target < 0)
			return 0f;
		Detail = Lang.GetNPCNameValue(Main.npc[target].type);
		return 45f; // above routine mining, so a buddy near a captive goes to free them
	}

	int FindBound()
	{
		int best = -1;
		float bestDist = NoticeRange;
		for (int i = 0; i < Main.maxNPCs; i++)
		{
			var npc = Main.npc[i];
			if (!npc.active || !RescuedForms.ContainsKey(npc.type))
				continue;
			float dist = Vector2.Distance(Bot.Center, npc.Center);
			if (dist < bestDist)
			{
				bestDist = dist;
				best = i;
			}
		}
		return best;
	}

	public override void Tick()
	{
		var npc = target >= 0 && target < Main.maxNPCs ? Main.npc[target] : null;
		if (npc == null || !npc.active || !RescuedForms.TryGetValue(npc.type, out int town))
		{
			IsFinished = true;
			return;
		}
		var at = npc.Center.ToTileCoordinates();
		if (Vector2.Distance(Bot.Center, npc.Center) > 16f * 2.5f)
		{
			Bot.Motor.MoveTo(npc.Center, 16f * 2f);
			if (Bot.Motor.IsStuck)
				IsFinished = true;
			return;
		}
		Bot.Motor.Stop();
		Bot.Motor.Face(npc.Center);
		npc.Transform(town);
		SoundEngine.PlaySound(SoundID.Item1, npc.Center);
		BotDiagnostics.Log(Bot, $"freed {Lang.GetNPCNameValue(town)} at {at}");
		IsFinished = true;
	}
}
