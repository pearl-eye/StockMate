using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

namespace StockMate.Windows;

/// <summary>
/// 第一页：极简居中英雄卡片，展示插件图标、名称/版本/作者与三行精炼简介。
/// </summary>
internal sealed class IntroView
{
    private const string IconResourceName = "StockMate.icon.png";
    private const float IconSize = 152f;
    private const float CardPadX = 34f;
    private const float CardPadTop = 30f;
    private const float CardPadBottom = 26f;
    private const float TitleFontScale = 1.42f;

    private static readonly (string Label, string Detail)[] Highlights =
    [
        ("四类库存检索", "统一查看雇员仓库、背包与两类陆行鸟包中的制作材料"),
        ("来源与递归判定", "覆盖十类获取来源与半成品子配方递归，给出保留参考"),
        ("自动扫描与处置", "支持传唤铃全量扫描雇员，及四重保护npc商店售卖与丢弃"),
    ];

    private readonly Plugin plugin;
    private readonly ISharedImmediateTexture pluginIcon;
    private float lastCardHeight = 420f;

    public IntroView(Plugin plugin)
    {
        this.plugin = plugin;
        this.pluginIcon = plugin.TextureProvider.GetFromManifestResource(typeof(Plugin).Assembly, IconResourceName);
    }

    public void Draw()
    {
        var avail = ImGui.GetContentRegionAvail();
        var baseCursorX = ImGui.GetCursorPosX();

        var maxCardWidth = MathF.Max(320f, avail.X - 24f);
        var cardWidth = Math.Clamp(avail.X - 72f, MathF.Min(480f, maxCardWidth), MathF.Min(610f, maxCardWidth));
        var cardOffsetX = MathF.Max(0f, (avail.X - cardWidth) * 0.5f);

        // 光学居中（44% 处留白略少于底部，视觉上更稳重）。
        var topOffset = MathF.Max(12f, (avail.Y - this.lastCardHeight) * 0.44f);
        ImGui.Dummy(new Vector2(0f, topOffset));

        var cardTopLeft = ImGui.GetCursorScreenPos() + new Vector2(cardOffsetX, 0f);
        var drawList = ImGui.GetWindowDrawList();

        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        // 卡片顶部内边距
        ImGui.Dummy(new Vector2(0f, CardPadTop));

        // 1. 居中图标（附柔和阴影与细金光晕，自然融入深色背景）
        this.DrawCenteredHeroIcon(drawList, baseCursorX + cardOffsetX, cardWidth);

        ImGui.Dummy(new Vector2(0f, 14f));

        // 2. 放大主标题 + 圆角版本胶囊（整体居中）
        this.DrawCenteredTitleAndVersion(drawList, baseCursorX + cardOffsetX, cardWidth);

        ImGui.Dummy(new Vector2(0f, 4f));

        // 3. 居中作者
        DrawCenteredText(baseCursorX + cardOffsetX, cardWidth, UiFormat.ColorMuted, "作者：pearleye");

        ImGui.Dummy(new Vector2(0f, 10f));

        // 4. 一句话居中定位副标题
        DrawCenteredText(baseCursorX + cardOffsetX, cardWidth, UiFormat.ColorTextSoft, "国服制作材料库存评估与清理辅助插件");

        ImGui.Dummy(new Vector2(0f, 16f));

        // 5. 带中心小菱形的暖金细分割线
        DrawOrnamentalDivider(drawList, cardTopLeft.X + CardPadX, ImGui.GetCursorScreenPos().Y, cardWidth - (CardPadX * 2f));
        ImGui.Dummy(new Vector2(0f, 16f));

        // 6. 三条精炼核心简介（左齐标签 + 舒展说明，避免一大坨密文墙）
        DrawHighlights(drawList, baseCursorX + cardOffsetX + CardPadX, cardWidth - (CardPadX * 2f));

        // 卡片底部内边距
        ImGui.Dummy(new Vector2(0f, CardPadBottom));

        var cardBottomY = ImGui.GetCursorScreenPos().Y;
        var actualCardHeight = MathF.Max(120f, cardBottomY - cardTopLeft.Y);
        this.lastCardHeight = actualCardHeight;

        var cardBottomRight = new Vector2(cardTopLeft.X + cardWidth, cardBottomY);

        // 在背景通道绘制卡片阴影、暗色半透底板与暖金细边
        drawList.ChannelsSetCurrent(0);
        drawList.AddRectFilled(
            cardTopLeft + new Vector2(0f, 4f),
            cardBottomRight + new Vector2(0f, 6f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.00f, 0.00f, 0.00f, 0.28f)),
            14f);
        drawList.AddRectFilled(
            cardTopLeft,
            cardBottomRight,
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.11f, 0.10f, 0.10f, 0.56f)),
            12f);
        drawList.AddRect(
            cardTopLeft,
            cardBottomRight,
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.84f, 0.71f, 0.46f, 0.26f)),
            12f,
            ImDrawFlags.None,
            1.0f);
        drawList.AddLine(
            new Vector2(cardTopLeft.X + 24f, cardTopLeft.Y + 1f),
            new Vector2(cardBottomRight.X - 24f, cardTopLeft.Y + 1f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.92f, 0.80f, 0.56f, 0.18f)),
            1.0f);

        drawList.ChannelsMerge();
    }

    private void DrawCenteredHeroIcon(ImDrawListPtr drawList, float cardLocalX, float cardWidth)
    {
        var iconOffsetX = MathF.Max(0f, (cardWidth - IconSize) * 0.5f);
        ImGui.SetCursorPosX(cardLocalX + iconOffsetX);

        var pos = ImGui.GetCursorScreenPos();
        var drawSize = new Vector2(IconSize, IconSize);
        var max = pos + drawSize;

        // 图标背后的柔和底座阴影与极淡暖金描边
        drawList.AddRectFilled(
            pos + new Vector2(0f, 5f),
            max + new Vector2(0f, 7f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.00f, 0.00f, 0.00f, 0.42f)),
            15f);
        drawList.AddRect(
            pos - new Vector2(2f, 2f),
            max + new Vector2(2f, 2f),
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.89f, 0.76f, 0.49f, 0.22f)),
            15f,
            ImDrawFlags.None,
            1.2f);

        if (this.pluginIcon.TryGetWrap(out var wrap, out _))
        {
            ImGui.Image(wrap.Handle, drawSize);
            return;
        }

        // 首帧贴图尚未就绪时用柔和深色圆角框占位，避免版面跳动。
        ImGui.Dummy(drawSize);
        drawList.AddRectFilled(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.12f, 0.16f, 0.22f, 0.90f)), 13f);
        drawList.AddRect(pos, max, ImGui.ColorConvertFloat4ToU32(new Vector4(0.75f, 0.64f, 0.42f, 0.70f)), 13f, ImDrawFlags.None, 1.5f);
    }

    private void DrawCenteredTitleAndVersion(ImDrawListPtr drawList, float cardLocalX, float cardWidth)
    {
        const string title = "StockMate";
        var versionLabel = $"v{this.plugin.VersionText}";

        ImGui.SetWindowFontScale(TitleFontScale);
        var titleSize = ImGui.CalcTextSize(title);
        ImGui.SetWindowFontScale(1.0f);

        var verTextSize = ImGui.CalcTextSize(versionLabel);
        const float pillPadX = 8f;
        const float pillPadY = 2f;
        const float gap = 10f;
        var pillWidth = verTextSize.X + (pillPadX * 2f);
        var pillHeight = verTextSize.Y + (pillPadY * 2f);

        var totalWidth = titleSize.X + gap + pillWidth;
        var rowOffsetX = MathF.Max(0f, (cardWidth - totalWidth) * 0.5f);

        ImGui.SetCursorPosX(cardLocalX + rowOffsetX);
        var titleScreenPos = ImGui.GetCursorScreenPos();

        ImGui.SetWindowFontScale(TitleFontScale);
        UiFormat.DrawColoredText(UiFormat.ColorGold, title);
        ImGui.SetWindowFontScale(1.0f);

        // 版本胶囊与放大标题中线对齐
        var pillMin = new Vector2(
            titleScreenPos.X + titleSize.X + gap,
            titleScreenPos.Y + ((titleSize.Y - pillHeight) * 0.5f) + 1f);
        var pillMax = pillMin + new Vector2(pillWidth, pillHeight);

        drawList.AddRectFilled(
            pillMin,
            pillMax,
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.84f, 0.71f, 0.46f, 0.14f)),
            6f);
        drawList.AddRect(
            pillMin,
            pillMax,
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.84f, 0.71f, 0.46f, 0.42f)),
            6f,
            ImDrawFlags.None,
            1.0f);
        drawList.AddText(
            pillMin + new Vector2(pillPadX, pillPadY),
            ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGold),
            versionLabel);
    }

    private static void DrawCenteredText(float cardLocalX, float cardWidth, Vector4 color, string text)
    {
        var textWidth = ImGui.CalcTextSize(text).X;
        var offsetX = MathF.Max(0f, (cardWidth - textWidth) * 0.5f);
        ImGui.SetCursorPosX(cardLocalX + offsetX);
        UiFormat.DrawColoredText(color, text);
    }

    private static void DrawOrnamentalDivider(ImDrawListPtr drawList, float startX, float y, float width)
    {
        var centerX = startX + (width * 0.5f);
        var lineColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.82f, 0.69f, 0.45f, 0.30f));
        var diamondColor = ImGui.ColorConvertFloat4ToU32(new Vector4(0.89f, 0.76f, 0.49f, 0.72f));

        drawList.AddLine(new Vector2(startX, y), new Vector2(centerX - 10f, y), lineColor, 1.0f);
        drawList.AddLine(new Vector2(centerX + 10f, y), new Vector2(startX + width, y), lineColor, 1.0f);

        const float r = 3.5f;
        drawList.AddQuadFilled(
            new Vector2(centerX, y - r),
            new Vector2(centerX + r, y),
            new Vector2(centerX, y + r),
            new Vector2(centerX - r, y),
            diamondColor);
    }

    private static void DrawHighlights(ImDrawListPtr drawList, float innerLocalX, float innerWidth)
    {
        const float labelColWidth = 114f;
        const float bulletGap = 16f;
        var detailLocalX = innerLocalX + bulletGap + labelColWidth + 10f;
        var detailMaxWidth = MathF.Max(140f, innerWidth - bulletGap - labelColWidth - 10f);
        var bulletColor = ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGoldMuted);

        for (var i = 0; i < Highlights.Length; i++)
        {
            var (label, detail) = Highlights[i];

            ImGui.SetCursorPosX(innerLocalX + bulletGap);
            var rowScreenPos = ImGui.GetCursorScreenPos();
            var lineH = ImGui.GetTextLineHeight();

            // 精致小金菱形项目点（不依赖特殊字体字符）
            var cx = rowScreenPos.X - 10f;
            var cy = rowScreenPos.Y + (lineH * 0.52f);
            const float r = 2.6f;
            drawList.AddQuadFilled(
                new Vector2(cx, cy - r),
                new Vector2(cx + r, cy),
                new Vector2(cx, cy + r),
                new Vector2(cx - r, cy),
                bulletColor);

            UiFormat.DrawColoredText(UiFormat.ColorGold, label);

            ImGui.SameLine();
            ImGui.SetCursorPosX(detailLocalX);
            ImGui.BeginGroup();
            ImGui.PushTextWrapPos(detailLocalX + detailMaxWidth);
            UiFormat.DrawColoredText(UiFormat.ColorTextSoft, detail);
            ImGui.PopTextWrapPos();
            ImGui.EndGroup();

            if (i < Highlights.Length - 1)
            {
                ImGui.Dummy(new Vector2(0f, 7f));
            }
        }
    }
}
