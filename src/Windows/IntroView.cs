using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

namespace StockMate.Windows;

/// <summary>
/// 第一页：极简居中英雄卡片，展示插件图标、名称/版本/作者与一句简介。
/// </summary>
internal sealed class IntroView
{
    private const string IconResourceName = "StockMate.icon.png";
    private static float IconSize => UiTheme.Scaled(152f);
    private static float CardPadTop => UiTheme.Scaled(34f);
    private static float CardPadBottom => UiTheme.Scaled(30f);
    private const float TitleFontScale = 1.42f;

    private readonly Plugin plugin;
    private readonly ISharedImmediateTexture pluginIcon;
    private float lastCardHeight = UiTheme.Scaled(300f);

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
        DrawCenteredText(baseCursorX + cardOffsetX, cardWidth, UiFormat.ColorMuted, "作者：pearl-eye");

        ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(10f)));

        // 4. 一句话居中定位副标题
        DrawCenteredText(baseCursorX + cardOffsetX, cardWidth, UiFormat.ColorTextSoft, "使用传唤铃后，在“功能”页点击“一键扫描全部雇员”。");

        // 卡片底部内边距
        ImGui.Dummy(new Vector2(0f, CardPadBottom));

        var cardBottomY = ImGui.GetCursorScreenPos().Y;
        var actualCardHeight = MathF.Max(UiTheme.Scaled(120f), cardBottomY - cardTopLeft.Y);
        this.lastCardHeight = actualCardHeight;

        var cardBottomRight = new Vector2(cardTopLeft.X + cardWidth, cardBottomY);

        // 在背景通道绘制与 icon_c_emblem.png 同源的深岩金属内嵌徽章牌面
        drawList.ChannelsSetCurrent(0);
        UiEmblemFrame.DrawPlaqueCard(drawList, cardTopLeft, cardBottomRight, UiTheme.Scaled(16f));
        drawList.ChannelsMerge();
    }

    private void DrawCenteredHeroIcon(ImDrawListPtr drawList, float cardLocalX, float cardWidth)
    {
        var iconOffsetX = MathF.Max(0f, (cardWidth - IconSize) * 0.5f);
        ImGui.SetCursorPosX(cardLocalX + iconOffsetX);

        var pos = ImGui.GetCursorScreenPos();
        var drawSize = new Vector2(IconSize, IconSize);
        var max = pos + drawSize;

        // 图标背后的柔和底座阴影与极淡暖金描边（贴合徽章圆角弧度）
        drawList.AddRectFilled(
            pos + new Vector2(0f, UiTheme.Scaled(5f)),
            max + new Vector2(0f, UiTheme.Scaled(7f)),
            UiTheme.RgbU32(0, 0.42f),
            UiTheme.Scaled(23f));
        drawList.AddRect(
            pos - new Vector2(UiTheme.Scaled(2f), UiTheme.Scaled(2f)),
            max + new Vector2(UiTheme.Scaled(2f), UiTheme.Scaled(2f)),
            UiTheme.RgbU32(UiTheme.Current.Accent, 0.22f),
            UiTheme.Scaled(24f),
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
}
