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
    private static float IconSize => UiTheme.Scaled(152f);
    private static float CardPadX => UiTheme.Scaled(34f);
    private static float CardPadTop => UiTheme.Scaled(30f);
    private static float CardPadBottom => UiTheme.Scaled(26f);
    private const float TitleFontScale = 1.42f;

    private static readonly (string Label, string Detail)[] Highlights =
    [
        ("四类库存检索", "统一查看雇员仓库、背包与两类陆行鸟包中的制作材料"),
        ("来源与递归判定", "右键查看制作用途，在设置中调整十类来源的判定规则"),
        ("自动扫描与处置", "一键扫描全部雇员，四重保护npc商店售卖与丢弃"),
    ];

    private readonly Plugin plugin;
    private readonly ISharedImmediateTexture pluginIcon;
    private float lastCardHeight = UiTheme.Scaled(420f);

    public IntroView(Plugin plugin)
    {
        this.plugin = plugin;
        this.pluginIcon = plugin.TextureProvider.GetFromManifestResource(typeof(Plugin).Assembly, IconResourceName);
    }

    public void Draw()
    {
        var avail = ImGui.GetContentRegionAvail();
        var baseCursorX = ImGui.GetCursorPosX();

        var maxCardWidth = MathF.Max(UiTheme.Scaled(320f), avail.X - UiTheme.Scaled(24f));
        var cardWidth = Math.Clamp(avail.X - UiTheme.Scaled(72f), MathF.Min(UiTheme.Scaled(480f), maxCardWidth), MathF.Min(UiTheme.Scaled(610f), maxCardWidth));
        var cardOffsetX = MathF.Max(0f, (avail.X - cardWidth) * 0.5f);

        // 光学居中（44% 处留白略少于底部，视觉上更稳重）。
        var topOffset = MathF.Max(UiTheme.Scaled(12f), (avail.Y - this.lastCardHeight) * 0.44f);
        ImGui.Dummy(new Vector2(0f, topOffset));

        var cardTopLeft = ImGui.GetCursorScreenPos() + new Vector2(cardOffsetX, 0f);
        var drawList = ImGui.GetWindowDrawList();

        drawList.ChannelsSplit(2);
        drawList.ChannelsSetCurrent(1);

        // 卡片顶部内边距
        ImGui.Dummy(new Vector2(0f, CardPadTop));

        // 1. 居中图标（附柔和阴影与细金光晕，自然融入深色背景）
        this.DrawCenteredHeroIcon(drawList, baseCursorX + cardOffsetX, cardWidth);

        ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(14f)));

        // 2. 放大主标题 + 圆角版本胶囊（整体居中）
        this.DrawCenteredTitleAndVersion(drawList, baseCursorX + cardOffsetX, cardWidth);

        ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(4f)));

        // 3. 居中作者
        DrawCenteredText(baseCursorX + cardOffsetX, cardWidth, UiFormat.ColorMuted, "作者：pearleye");

        ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(10f)));

        // 4. 一句话居中定位副标题
        DrawCenteredText(baseCursorX + cardOffsetX, cardWidth, UiFormat.ColorTextSoft, "国服制作材料库存评估与清理辅助插件");

        ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(16f)));

        // 5. 带中心小菱形的暖金细分割线
        DrawOrnamentalDivider(drawList, cardTopLeft.X + CardPadX, ImGui.GetCursorScreenPos().Y, cardWidth - (CardPadX * 2f));
        ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(16f)));

        // 6. 三条精炼核心简介（左齐标签 + 舒展说明，避免一大坨密文墙）
        DrawHighlights(drawList, baseCursorX + cardOffsetX + CardPadX, cardWidth - (CardPadX * 2f));

        // 卡片底部内边距
        ImGui.Dummy(new Vector2(0f, CardPadBottom));

        var cardBottomY = ImGui.GetCursorScreenPos().Y;
        var actualCardHeight = MathF.Max(UiTheme.Scaled(120f), cardBottomY - cardTopLeft.Y);
        this.lastCardHeight = actualCardHeight;

        var cardBottomRight = new Vector2(cardTopLeft.X + cardWidth, cardBottomY);

        // 在背景通道绘制卡片阴影、主题底板与细边
        drawList.ChannelsSetCurrent(0);
        drawList.AddRectFilled(
            cardTopLeft + new Vector2(0f, UiTheme.Scaled(4f)),
            cardBottomRight + new Vector2(0f, UiTheme.Scaled(6f)),
            UiTheme.RgbU32(0, 0.28f),
            UiTheme.Scaled(14f));
        drawList.AddRectFilled(
            cardTopLeft,
            cardBottomRight,
            UiTheme.RgbU32(UiTheme.Current.Panel, 1f),
            UiTheme.Scaled(12f));
        drawList.AddRect(
            cardTopLeft,
            cardBottomRight,
            UiTheme.RgbU32(UiTheme.Current.Edge, 0.7f),
            UiTheme.Scaled(12f),
            ImDrawFlags.None,
            UiTheme.Scaled(1.0f));
        drawList.AddLine(
            new Vector2(cardTopLeft.X + UiTheme.Scaled(24f), cardTopLeft.Y + UiTheme.Scaled(1f)),
            new Vector2(cardBottomRight.X - UiTheme.Scaled(24f), cardTopLeft.Y + UiTheme.Scaled(1f)),
            UiTheme.RgbU32(UiTheme.Current.Accent, 0.18f),
            UiTheme.Scaled(1.0f));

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
            pos + new Vector2(0f, UiTheme.Scaled(5f)),
            max + new Vector2(0f, UiTheme.Scaled(7f)),
            UiTheme.RgbU32(0, 0.42f),
            UiTheme.Scaled(15f));
        drawList.AddRect(
            pos - new Vector2(UiTheme.Scaled(2f), UiTheme.Scaled(2f)),
            max + new Vector2(UiTheme.Scaled(2f), UiTheme.Scaled(2f)),
            UiTheme.RgbU32(UiTheme.Current.Accent, 0.22f),
            UiTheme.Scaled(15f),
            ImDrawFlags.None,
            UiTheme.Scaled(1.2f));

        if (this.pluginIcon.TryGetWrap(out var wrap, out _))
        {
            ImGui.Image(wrap.Handle, drawSize);
            return;
        }

        // 首帧贴图尚未就绪时用柔和深色圆角框占位，避免版面跳动。
        ImGui.Dummy(drawSize);
        drawList.AddRectFilled(pos, max, UiTheme.RgbU32(UiTheme.Current.Field, 0.90f), UiTheme.Scaled(13f));
        drawList.AddRect(pos, max, UiTheme.RgbU32(UiTheme.Current.Edge, 0.70f), UiTheme.Scaled(13f), ImDrawFlags.None, UiTheme.Scaled(1.5f));
    }

    private void DrawCenteredTitleAndVersion(ImDrawListPtr drawList, float cardLocalX, float cardWidth)
    {
        const string title = "StockMate";
        var versionLabel = $"v{this.plugin.VersionText}";

        ImGui.SetWindowFontScale(TitleFontScale);
        var titleSize = ImGui.CalcTextSize(title);
        ImGui.SetWindowFontScale(1.0f);

        var verTextSize = ImGui.CalcTextSize(versionLabel);
        var pillPadX = UiTheme.Scaled(8f);
        var pillPadY = UiTheme.Scaled(2f);
        var gap = UiTheme.Scaled(10f);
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
            titleScreenPos.Y + ((titleSize.Y - pillHeight) * 0.5f) + UiTheme.Scaled(1f));
        var pillMax = pillMin + new Vector2(pillWidth, pillHeight);

        drawList.AddRectFilled(
            pillMin,
            pillMax,
            UiTheme.RgbU32(UiTheme.Current.Accent, 0.14f),
            UiTheme.Scaled(6f));
        drawList.AddRect(
            pillMin,
            pillMax,
            UiTheme.RgbU32(UiTheme.Current.Accent, 0.42f),
            UiTheme.Scaled(6f),
            ImDrawFlags.None,
            UiTheme.Scaled(1.0f));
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
        var lineColor = UiTheme.RgbU32(UiTheme.Current.Edge, 0.30f);
        var diamondColor = UiTheme.RgbU32(UiTheme.Current.Accent, 0.72f);

        drawList.AddLine(new Vector2(startX, y), new Vector2(centerX - UiTheme.Scaled(10f), y), lineColor, UiTheme.Scaled(1.0f));
        drawList.AddLine(new Vector2(centerX + UiTheme.Scaled(10f), y), new Vector2(startX + width, y), lineColor, UiTheme.Scaled(1.0f));

        var r = UiTheme.Scaled(3.5f);
        drawList.AddQuadFilled(
            new Vector2(centerX, y - r),
            new Vector2(centerX + r, y),
            new Vector2(centerX, y + r),
            new Vector2(centerX - r, y),
            diamondColor);
    }

    private static void DrawHighlights(ImDrawListPtr drawList, float innerLocalX, float innerWidth)
    {
        var labelColWidth = UiTheme.Scaled(114f);
        var bulletGap = UiTheme.Scaled(16f);
        var detailLocalX = innerLocalX + bulletGap + labelColWidth + UiTheme.Scaled(10f);
        var detailMaxWidth = MathF.Max(UiTheme.Scaled(140f), innerWidth - bulletGap - labelColWidth - UiTheme.Scaled(10f));
        var bulletColor = ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGoldMuted);

        for (var i = 0; i < Highlights.Length; i++)
        {
            var (label, detail) = Highlights[i];

            ImGui.SetCursorPosX(innerLocalX + bulletGap);
            var rowScreenPos = ImGui.GetCursorScreenPos();
            var lineH = ImGui.GetTextLineHeight();

            // 精致小金菱形项目点（不依赖特殊字体字符）
            var cx = rowScreenPos.X - UiTheme.Scaled(10f);
            var cy = rowScreenPos.Y + (lineH * 0.52f);
            var r = UiTheme.Scaled(2.6f);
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
                ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(7f)));
            }
        }
    }
}
