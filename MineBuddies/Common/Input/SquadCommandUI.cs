using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MineBuddies.Common.Systems;
using Terraria;
using Terraria.GameContent;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.UI;

namespace MineBuddies.Common.Input;

// The Commander's Baton panel: a swing opens it, and the player clicks a job + direction (or
// the standing-order chips reused from the order bar). Drawn immediate-mode like the order
// bar — screen-pixel hit-testing, no retained UIState. Opening captures the player's tile as
// the job's origin, so the dig/run starts where they were standing.
public static class SquadCommandUI
{
	public static bool Open { get; private set; }
	static bool armed;

	static readonly Color Head = new(140, 200, 255);
	static readonly Color DigTone = new(220, 190, 120);
	static readonly Color BuildTone = new(150, 210, 150);
	static readonly Color CancelTone = new(230, 120, 120);

	const string Loc = "Mods.MineBuddies.Squad.UI.";

	public static void Toggle(Player player)
	{
		if (Open)
		{
			Open = false;
			return;
		}
		armed = false; // don't let the opening press fall straight through onto a chip
		Open = true;
	}

	public static void Close() => Open = false;

	static void CancelAndClose()
	{
		SquadDirectives.Cancel();
		Open = false;
	}

	static void Issue(SquadKind kind, SquadDir dir)
	{
		// Key off the player's current position. A 2-wide dig-down shaft straddles the
		// player's own two body columns (its left column is floor(position.X)); every other
		// job keys off the player's centre column so it lines up under them.
		var p = Main.LocalPlayer;
		bool shaft = dir == SquadDir.Down && kind is SquadKind.DigToCavity or SquadKind.DigToEdge;
		int originX = shaft ? (int)(p.position.X / 16f) : (int)(p.Center.X / 16f);
		int originY = (int)(p.Bottom.Y / 16f) - 1; // the lowest tile the player's body occupies
		SquadDirectives.Request(kind, dir, originX, originY);
		Open = false;
	}

	const int RowH = 26;
	const int Pad = 14;

	static string T(string key) => Language.GetTextValue(Loc + key);

	static float labelW;

	static float LabelMeasure(string text) => FontAssets.MouseText.Value.MeasureString(text).X * 0.75f;
	static float ChipW(string text) => FontAssets.MouseText.Value.MeasureString(text).X * ChipScale + ChipPadX * 2 + ChipGap;

	internal static void Draw()
	{
		var sb = Main.spriteBatch;

		// Arm clicks only once the press that opened the panel is released, so opening with the
		// cursor over the Close chip does not shut it again on that same press.
		if (!armed && !Main.mouseLeft)
			armed = true;

		// Size the label column and the whole panel to the (localized) text, so Chinese fits.
		labelW = 12f + Math.Max(Math.Max(LabelMeasure(T("DigToCavity")), LabelMeasure(T("DigToEdge"))),
			Math.Max(Math.Max(LabelMeasure(T("Platform")), LabelMeasure(T("Rope"))), LabelMeasure(T("Orders"))));
		float digW = labelW + ChipW(T("Left")) + ChipW(T("Right")) + ChipW(T("Down"));
		float platW = labelW + ChipW(T("Left")) + ChipW(T("Right"));
		float ropeW = labelW + ChipW(T("Up")) + ChipW(T("Down"));
		float ordersW = labelW + BuddyOrderBar.MeasureRow();
		float buttonsW = ChipW(T(SquadDirectives.Active ? "Cancel" : "NoJob")) + ChipW(T("Close"));
		float titleW = FontAssets.MouseText.Value.MeasureString(T("Title")).X * 0.9f;
		float contentW = Math.Max(digW, Math.Max(platW, Math.Max(ropeW, Math.Max(ordersW, Math.Max(buttonsW, titleW)))));
		int panelW = (int)contentW + Pad * 2;

		const int rows = 6; // title, cavity, edge, platform, rope, orders, buttons(+1 below)
		int panelH = Pad * 2 + RowH * (rows + 1) + 8;
		int x0 = (Main.screenWidth - panelW) / 2;
		int y0 = (Main.screenHeight - panelH) / 2;
		var panel = new Rectangle(x0, y0, panelW, panelH);

		var px = TextureAssets.MagicPixel.Value;
		sb.Draw(px, panel, new Color(14, 16, 32) * 0.95f);
		Border(sb, panel, Head * 0.7f);
		if (panel.Contains(Main.mouseX, Main.mouseY) && Main.LocalPlayer != null)
			Main.LocalPlayer.mouseInterface = true;

		float x = x0 + Pad, y = y0 + Pad;
		Label(sb, T("Title"), x, y, Head, 0.9f);
		y += RowH + 6;

		y = JobRow(sb, T("DigToCavity"), x, y, DigTone, SquadKind.DigToCavity, allowDown: true);
		y = JobRow(sb, T("DigToEdge"), x, y, DigTone, SquadKind.DigToEdge, allowDown: true);
		y = JobRow(sb, T("Platform"), x, y, BuildTone, SquadKind.PlatformRun, allowDown: false);
		y = RopeRow(sb, T("Rope"), x, y, BuildTone);

		// Reuse the order bar's chips (Work/Hold, no-dig, no-place).
		Label(sb, T("Orders"), x, y + 3, Head, 0.75f);
		BuddyOrderBar.DrawRow(sb, x + labelW, y + 3, armed);
		y += RowH;

		// Cancel the running job / close the panel.
		float bx = x;
		bx += Chip(sb, T(SquadDirectives.Active ? "Cancel" : "NoJob"), bx, y, SquadDirectives.Active ? CancelTone : Color.Gray, SquadDirectives.Active ? CancelAndClose : (Action)null);
		Chip(sb, T("Close"), bx, y, Head, Close);
	}

	static float JobRow(SpriteBatch sb, string label, float x, float y, Color tone, SquadKind kind, bool allowDown)
	{
		Label(sb, label, x, y + 3, tone, 0.75f);
		float cx = x + labelW;
		// Order the directions as they lie on screen: left, down, right.
		cx += Chip(sb, T("Left"), cx, y, tone, () => Issue(kind, SquadDir.Left));
		if (allowDown)
			cx += Chip(sb, T("Down"), cx, y, tone, () => Issue(kind, SquadDir.Down));
		Chip(sb, T("Right"), cx, y, tone, () => Issue(kind, SquadDir.Right));
		return y + RowH;
	}

	static float RopeRow(SpriteBatch sb, string label, float x, float y, Color tone)
	{
		Label(sb, label, x, y + 3, tone, 0.75f);
		float cx = x + labelW;
		cx += Chip(sb, T("Up"), cx, y, tone, () => Issue(SquadKind.RopeRun, SquadDir.Up));
		Chip(sb, T("Down"), cx, y, tone, () => Issue(SquadKind.RopeRun, SquadDir.Down));
		return y + RowH;
	}

	const float ChipScale = 0.8f;
	const int ChipPadX = 9;
	const int ChipGap = 6;

	static float Chip(SpriteBatch sb, string text, float x, float y, Color color, Action onClick)
	{
		var font = FontAssets.MouseText.Value;
		var size = font.MeasureString(text) * ChipScale;
		var box = new Rectangle((int)x, (int)y, (int)size.X + ChipPadX * 2, RowH - 2);
		bool over = box.Contains(Main.mouseX, Main.mouseY);
		sb.Draw(TextureAssets.MagicPixel.Value, box, new Color(22, 24, 44) * 0.95f);
		Border(sb, box, (over ? Color.White : color) * 0.85f);
		Utils.DrawBorderString(sb, text, new Vector2(x + ChipPadX, y + 3), over ? Color.White : color, ChipScale);
		if (over && onClick != null && Main.LocalPlayer != null)
		{
			Main.LocalPlayer.mouseInterface = true;
			if (armed && Main.mouseLeft && Main.mouseLeftRelease)
			{
				Main.mouseLeftRelease = false;
				onClick();
			}
		}
		return box.Width + ChipGap;
	}

	static void Label(SpriteBatch sb, string text, float x, float y, Color color, float scale) =>
		Utils.DrawBorderString(sb, text, new Vector2(x, y), color, scale);

	static void Border(SpriteBatch sb, Rectangle r, Color c)
	{
		var px = TextureAssets.MagicPixel.Value;
		sb.Draw(px, new Rectangle(r.X, r.Y, r.Width, 2), c);
		sb.Draw(px, new Rectangle(r.X, r.Bottom - 2, r.Width, 2), c);
		sb.Draw(px, new Rectangle(r.X, r.Y, 2, r.Height), c);
		sb.Draw(px, new Rectangle(r.Right - 2, r.Y, 2, r.Height), c);
	}
}

// Draws the command panel over the HUD while the Commander's Baton has it open.
public sealed class SquadCommandLayer : ModSystem
{
	public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
	{
		int anchor = layers.FindIndex(layer => layer.Name == "Vanilla: Mouse Text");
		if (anchor < 0)
			anchor = layers.Count - 1;
		layers.Insert(anchor, new LegacyGameInterfaceLayer("MineBuddies: Squad Commands", Render, InterfaceScaleType.None));
	}

	static bool Render()
	{
		if (SquadCommandUI.Open && !Main.gameMenu && !Main.dedServ)
		{
			if (Main.LocalPlayer is not { active: true })
				SquadCommandUI.Close();
			else
				SquadCommandUI.Draw();
		}
		return true;
	}
}
