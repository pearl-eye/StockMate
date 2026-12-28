using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Presentation;

namespace StockMate.Windows;

/// <summary>
/// 侧边栏统一风格的单色线性矢量图标绘制器（零外部图标字体依赖，按主题缩放）。
/// </summary>
internal static class SidebarIcons
{
    internal static void Draw(ImDrawListPtr draw, NavPage page, Vector2 origin, float size, uint color)
    {
        var t = MathF.Max(1.1f, size * 0.095f);
        var r = MathF.Max(1.2f, size * 0.14f);

        switch (page)
        {
            case NavPage.RetainerInventory:
                DrawChest(draw, origin, size, color, t, r);
                break;

            case NavPage.PlayerBag:
                DrawBackpack(draw, origin, size, color, t, r);
                break;

            case NavPage.SaddleBag:
                DrawSaddleBag(draw, origin, size, color, t, r, premium: false);
                break;

            case NavPage.PremiumSaddleBag:
                DrawSaddleBag(draw, origin, size, color, t, r, premium: true);
                break;

            case NavPage.Features:
                DrawBolt(draw, origin, size, color, t);
                break;

            case NavPage.Whitelist:
                DrawShieldCheck(draw, origin, size, color, t);
                break;

            case NavPage.Organization:
                DrawGridBoxes(draw, origin, size, color, t, MathF.Max(1f, size * 0.10f));
                break;

            case NavPage.AchievementArmoire:
                DrawTrophy(draw, origin, size, color, t);
                break;

            case NavPage.SpecialWeapons:
                DrawSword(draw, origin, size, color, t);
                break;

            case NavPage.Settings:
                DrawGear(draw, origin, size, color, t);
                break;

            case NavPage.Commands:
                DrawTerminal(draw, origin, size, color, t, r);
                break;

            case NavPage.Intro:
                DrawInfo(draw, origin, size, color, t);
                break;
        }
    }

    private static Vector2 Pt(Vector2 o, float s, float x, float y) => new(o.X + (s * x), o.Y + (s * y));

    private static void DrawChest(ImDrawListPtr draw, Vector2 o, float s, uint col, float t, float r)
    {
        draw.AddRect(Pt(o, s, 0.10f, 0.22f), Pt(o, s, 0.90f, 0.86f), col, r, ImDrawFlags.None, t);
        draw.AddLine(Pt(o, s, 0.10f, 0.46f), Pt(o, s, 0.90f, 0.46f), col, t);
        draw.AddRect(Pt(o, s, 0.41f, 0.39f), Pt(o, s, 0.59f, 0.57f), col, MathF.Max(0.8f, r * 0.45f), ImDrawFlags.None, t);
    }

    private static void DrawBackpack(ImDrawListPtr draw, Vector2 o, float s, uint col, float t, float r)
    {
        draw.AddRect(Pt(o, s, 0.34f, 0.10f), Pt(o, s, 0.66f, 0.26f), col, MathF.Max(1f, r * 0.7f), ImDrawFlags.None, t);
        draw.AddRect(Pt(o, s, 0.18f, 0.24f), Pt(o, s, 0.82f, 0.88f), col, r, ImDrawFlags.None, t);
        draw.AddLine(Pt(o, s, 0.24f, 0.58f), Pt(o, s, 0.76f, 0.58f), col, t);
        draw.AddLine(Pt(o, s, 0.44f, 0.46f), Pt(o, s, 0.56f, 0.46f), col, t);
    }

    private static void DrawSaddleBag(ImDrawListPtr draw, Vector2 o, float s, uint col, float t, float r, bool premium)
    {
        var right = premium ? 0.78f : 0.86f;
        var mid = (0.14f + right) * 0.5f;
        draw.AddRect(Pt(o, s, 0.14f, 0.26f), Pt(o, s, right, 0.54f), col, r, ImDrawFlags.None, t);
        draw.AddRect(Pt(o, s, 0.18f, 0.48f), Pt(o, s, right - 0.04f, 0.88f), col, r, ImDrawFlags.None, t);
        draw.AddLine(Pt(o, s, mid, 0.48f), Pt(o, s, mid, 0.66f), col, t * 1.15f);

        if (premium)
        {
            var top = Pt(o, s, 0.84f, 0.08f);
            var rt = Pt(o, s, 0.96f, 0.20f);
            var bot = Pt(o, s, 0.84f, 0.32f);
            var lt = Pt(o, s, 0.72f, 0.20f);
            draw.AddLine(top, rt, col, t);
            draw.AddLine(rt, bot, col, t);
            draw.AddLine(bot, lt, col, t);
            draw.AddLine(lt, top, col, t);
        }
    }

    private static void DrawBolt(ImDrawListPtr draw, Vector2 o, float s, uint col, float t)
    {
        var p0 = Pt(o, s, 0.58f, 0.08f);
        var p1 = Pt(o, s, 0.22f, 0.54f);
        var p2 = Pt(o, s, 0.50f, 0.54f);
        var p3 = Pt(o, s, 0.42f, 0.92f);
        var p4 = Pt(o, s, 0.78f, 0.46f);
        var p5 = Pt(o, s, 0.50f, 0.46f);
        draw.AddLine(p0, p1, col, t);
        draw.AddLine(p1, p2, col, t);
        draw.AddLine(p2, p3, col, t);
        draw.AddLine(p3, p4, col, t);
        draw.AddLine(p4, p5, col, t);
        draw.AddLine(p5, p0, col, t);
    }

    private static void DrawShieldCheck(ImDrawListPtr draw, Vector2 o, float s, uint col, float t)
    {
        var p0 = Pt(o, s, 0.50f, 0.10f);
        var p1 = Pt(o, s, 0.84f, 0.22f);
        var p2 = Pt(o, s, 0.80f, 0.58f);
        var p3 = Pt(o, s, 0.50f, 0.90f);
        var p4 = Pt(o, s, 0.20f, 0.58f);
        var p5 = Pt(o, s, 0.16f, 0.22f);
        draw.AddLine(p0, p1, col, t);
        draw.AddLine(p1, p2, col, t);
        draw.AddLine(p2, p3, col, t);
        draw.AddLine(p3, p4, col, t);
        draw.AddLine(p4, p5, col, t);
        draw.AddLine(p5, p0, col, t);

        var c0 = Pt(o, s, 0.34f, 0.50f);
        var c1 = Pt(o, s, 0.46f, 0.62f);
        var c2 = Pt(o, s, 0.67f, 0.39f);
        draw.AddLine(c0, c1, col, t);
        draw.AddLine(c1, c2, col, t);
    }

    private static void DrawGridBoxes(ImDrawListPtr draw, Vector2 o, float s, uint col, float t, float r)
    {
        draw.AddRect(Pt(o, s, 0.12f, 0.14f), Pt(o, s, 0.45f, 0.47f), col, r, ImDrawFlags.None, t);
        draw.AddRect(Pt(o, s, 0.55f, 0.14f), Pt(o, s, 0.88f, 0.47f), col, r, ImDrawFlags.None, t);
        draw.AddRect(Pt(o, s, 0.12f, 0.55f), Pt(o, s, 0.45f, 0.88f), col, r, ImDrawFlags.None, t);
        draw.AddRect(Pt(o, s, 0.55f, 0.55f), Pt(o, s, 0.88f, 0.88f), col, r, ImDrawFlags.None, t);
    }

    private static void DrawTrophy(ImDrawListPtr draw, Vector2 o, float s, uint col, float t)
    {
        var tl = Pt(o, s, 0.26f, 0.14f);
        var tr = Pt(o, s, 0.74f, 0.14f);
        var br = Pt(o, s, 0.66f, 0.56f);
        var bl = Pt(o, s, 0.34f, 0.56f);
        draw.AddLine(tl, tr, col, t);
        draw.AddLine(tr, br, col, t);
        draw.AddLine(br, bl, col, t);
        draw.AddLine(bl, tl, col, t);
        // 两侧奖杯把手
        draw.AddLine(Pt(o, s, 0.26f, 0.24f), Pt(o, s, 0.12f, 0.24f), col, t);
        draw.AddLine(Pt(o, s, 0.12f, 0.24f), Pt(o, s, 0.16f, 0.44f), col, t);
        draw.AddLine(Pt(o, s, 0.16f, 0.44f), Pt(o, s, 0.31f, 0.44f), col, t);
        draw.AddLine(Pt(o, s, 0.74f, 0.24f), Pt(o, s, 0.88f, 0.24f), col, t);
        draw.AddLine(Pt(o, s, 0.88f, 0.24f), Pt(o, s, 0.84f, 0.44f), col, t);
        draw.AddLine(Pt(o, s, 0.84f, 0.44f), Pt(o, s, 0.69f, 0.44f), col, t);
        // 底座
        draw.AddLine(Pt(o, s, 0.50f, 0.56f), Pt(o, s, 0.50f, 0.82f), col, t);
        draw.AddLine(Pt(o, s, 0.28f, 0.84f), Pt(o, s, 0.72f, 0.84f), col, t);
    }

    private static void DrawSword(ImDrawListPtr draw, Vector2 o, float s, uint col, float t)
    {
        draw.AddLine(Pt(o, s, 0.84f, 0.16f), Pt(o, s, 0.34f, 0.66f), col, t * 1.15f);
        draw.AddLine(Pt(o, s, 0.84f, 0.16f), Pt(o, s, 0.68f, 0.18f), col, t);
        draw.AddLine(Pt(o, s, 0.84f, 0.16f), Pt(o, s, 0.82f, 0.32f), col, t);
        draw.AddLine(Pt(o, s, 0.26f, 0.50f), Pt(o, s, 0.50f, 0.74f), col, t * 1.1f);
        draw.AddLine(Pt(o, s, 0.34f, 0.66f), Pt(o, s, 0.16f, 0.84f), col, t * 1.1f);
        draw.AddCircleFilled(Pt(o, s, 0.15f, 0.85f), MathF.Max(1.2f, t * 0.9f), col, 8);
    }

    private static void DrawGear(ImDrawListPtr draw, Vector2 o, float s, uint col, float t)
    {
        var center = Pt(o, s, 0.50f, 0.50f);
        var outerR = s * 0.30f;
        var innerR = s * 0.13f;
        var toothStart = outerR;
        var toothEnd = s * 0.42f;
        draw.AddCircle(center, outerR, col, 14, t);
        draw.AddCircle(center, innerR, col, 10, t);
        for (var i = 0; i < 6; i++)
        {
            var angle = i * (MathF.PI / 3f);
            var dir = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            draw.AddLine(center + (dir * toothStart), center + (dir * toothEnd), col, t * 1.15f);
        }
    }

    private static void DrawTerminal(ImDrawListPtr draw, Vector2 o, float s, uint col, float t, float r)
    {
        draw.AddRect(Pt(o, s, 0.10f, 0.18f), Pt(o, s, 0.90f, 0.82f), col, r, ImDrawFlags.None, t);
        var p0 = Pt(o, s, 0.26f, 0.36f);
        var p1 = Pt(o, s, 0.44f, 0.50f);
        var p2 = Pt(o, s, 0.26f, 0.64f);
        draw.AddLine(p0, p1, col, t);
        draw.AddLine(p1, p2, col, t);
        draw.AddLine(Pt(o, s, 0.50f, 0.64f), Pt(o, s, 0.74f, 0.64f), col, t);
    }

    private static void DrawInfo(ImDrawListPtr draw, Vector2 o, float s, uint col, float t)
    {
        var center = Pt(o, s, 0.50f, 0.50f);
        draw.AddCircle(center, s * 0.38f, col, 16, t);
        draw.AddCircleFilled(Pt(o, s, 0.50f, 0.33f), MathF.Max(1.0f, t * 0.75f), col, 8);
        draw.AddLine(Pt(o, s, 0.50f, 0.47f), Pt(o, s, 0.50f, 0.71f), col, t * 1.1f);
    }
}
