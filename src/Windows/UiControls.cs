using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace StockMate.Windows;

/// <summary>
/// 零依赖精简内联的交互控件（思路参考 OmenTools.ImGuiOm 的 ToggleButton 与 HoldButton），
/// 完全联动 StockMate 四套游戏主题与 DPI 缩放，并原生支持 BeginDisabled 置灰态。
/// </summary>
internal static class UiControls
{
    private const float ToggleAnimSpeed = 14f;
    private const float HoldFlashDuration = 0.22f;
    private const int MaxCachedStates = 128;

    private static readonly Dictionary<uint, float> ToggleAnimStates = [];
    private static readonly Dictionary<uint, (float Charge, float FlashTime)> HoldButtonStates = [];

    /// <summary>
    /// 胶囊开关（附带右侧文字标签，整行可点击，完整保留 IsItemHovered 悬停提示能力）。
    /// </summary>
    public static bool ToggleSwitch(string label, ref bool value, float pillHeight = 0f)
    {
        var displaySpan = GetDisplaySpan(label);
        var style = ImGui.GetStyle();
        var s = UiTheme.Scale;

        var resolvedPillH = pillHeight > 0f
            ? pillHeight
            : MathF.Max(ImGui.GetTextLineHeight() + (2f * s), 18f * s);
        var pillW = resolvedPillH * 1.85f;
        var textSize = displaySpan.IsEmpty ? Vector2.Zero : ImGui.CalcTextSize(displaySpan);
        var gap = displaySpan.IsEmpty ? 0f : style.ItemInnerSpacing.X + (3f * s);
        var rowH = MathF.Max(ImGui.GetFrameHeight(), resolvedPillH);
        var totalSize = new Vector2(pillW + gap + textSize.X, rowH);

        var pos = ImGui.GetCursorScreenPos();
        var changed = ImGui.InvisibleButton(label, totalSize);
        if (changed)
        {
            value = !value;
        }

        var itemId = ImGui.GetID(label);
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        // 平滑过渡动画值 t ∈ [0, 1]
        var target = value ? 1f : 0f;
        if (!ToggleAnimStates.TryGetValue(itemId, out var animT))
        {
            if (ToggleAnimStates.Count >= MaxCachedStates)
            {
                ToggleAnimStates.Clear();
            }

            animT = target;
        }
        else
        {
            var step = Math.Clamp(ImGui.GetIO().DeltaTime * ToggleAnimSpeed, 0.05f, 1f);
            animT += (target - animT) * step;
            if (MathF.Abs(target - animT) < 0.005f)
            {
                animT = target;
            }
        }

        ToggleAnimStates[itemId] = animT;

        var palette = UiTheme.Current;
        var offTrack = UiTheme.Rgb(palette.Field);
        var onTrack = UiTheme.Rgb(palette.Accent);
        var trackVec = Vector4.Lerp(offTrack, onTrack, animT);

        var inkVec = UiTheme.Rgb(palette.Ink);
        if (active)
        {
            trackVec = Vector4.Lerp(trackVec, inkVec, palette.IsLight ? 0.14f : 0.20f);
        }
        else if (hovered)
        {
            trackVec = Vector4.Lerp(trackVec, inkVec, palette.IsLight ? 0.08f : 0.12f);
        }

        var offBorder = UiTheme.Rgb(palette.Edge, palette.IsLight ? 0.85f : 0.82f);
        var onBorder = UiTheme.Rgb(UiTheme.GetBezelPalette().BrassHighlight, palette.IsLight ? 0.65f : 0.82f);
        var borderVec = Vector4.Lerp(offBorder, onBorder, animT);

        // 高对比度旋钮：深色主题开启时深岩色压住香槟金轨道，浅色羊皮纸保持象牙白
        var knobOff = UiTheme.Rgb(palette.IsLight ? 0xFFFBF2u : 0xD8D4C9u);
        var knobOn = UiTheme.Rgb(palette.IsLight ? 0xFFFBF2u : 0x181C24u);
        var knobVec = Vector4.Lerp(knobOff, knobOn, animT);

        var pillMin = new Vector2(pos.X, pos.Y + ((rowH - resolvedPillH) * 0.5f));
        var pillMax = pillMin + new Vector2(pillW, resolvedPillH);
        var radius = resolvedPillH * 0.5f;
        var knobRadius = MathF.Max(radius - (2.3f * s), 2f);
        var knobCenter = new Vector2(
            pillMin.X + radius + (animT * (pillW - resolvedPillH)),
            pillMin.Y + radius);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pillMin, pillMax, ImGui.GetColorU32(trackVec), radius);
        draw.AddRect(pillMin, pillMax, ImGui.GetColorU32(borderVec), radius, ImDrawFlags.None, 1f * s);
        draw.AddCircleFilled(knobCenter + new Vector2(0f, 0.8f * s), knobRadius,
            ImGui.GetColorU32(new Vector4(0f, 0f, 0f, palette.IsLight ? 0.20f : 0.30f)));
        draw.AddCircleFilled(knobCenter, knobRadius, ImGui.GetColorU32(knobVec));

        if (!displaySpan.IsEmpty)
        {
            var textPos = new Vector2(
                pillMax.X + gap,
                pos.Y + ((rowH - textSize.Y) * 0.5f));
            draw.AddText(textPos, ImGui.GetColorU32(ImGuiCol.Text), displaySpan);
        }

        return changed;
    }

    /// <summary>
    /// 长按蓄力确认按钮：需持续按住鼠标左键至边框蓄满并闪光后才返回 true，松手则自动回退。
    /// 兼容 PushDangerButtonStyle / PushAmberButtonStyle / PushGoldButtonStyle 与 BeginDisabled。
    /// </summary>
    public static bool HoldButton(
        string label,
        Vector2 size = default,
        float duration = 0.9f,
        Vector4? chargeColor = null,
        string? holdTooltip = "按住鼠标左键确认，提前松开可取消。")
    {
        var displaySpan = GetDisplaySpan(label);
        var style = ImGui.GetStyle();
        var padding = style.FramePadding;
        var textSize = ImGui.CalcTextSize(displaySpan);
        var buttonSize = new Vector2(
            MathF.Max(size.X, textSize.X + (padding.X * 2f)),
            MathF.Max(size.Y, ImGui.GetFrameHeight()));

        ImGui.InvisibleButton(label, buttonSize);
        var stateId = ImGui.GetID(label);
        var held = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var (charge, flashTime) = HoldButtonStates.GetValueOrDefault(stateId);
        var isDisabled = (ImGuiP.GetItemFlags() & ImGuiItemFlags.Disabled) != 0;
        var effectiveDuration = duration > 0.1f ? duration : 0.9f;
        var dt = MathF.Min(ImGui.GetIO().DeltaTime, 0.1f);
        var chargeRate = 1f / effectiveDuration;
        var decayRate = chargeRate * 2.2f;
        var completed = false;

        if (isDisabled)
        {
            charge = 0f;
            flashTime = 0f;
        }
        else if (flashTime > 0f)
        {
            flashTime -= dt;
            charge = 1f;
            if (flashTime <= 0f)
            {
                flashTime = 0f;
                charge = 0f;
                completed = true;
            }
        }
        else if (held)
        {
            charge = MathF.Min(charge + (chargeRate * dt), 1f);
            if (charge >= 1f)
            {
                flashTime = HoldFlashDuration;
            }
        }
        else if (charge > 0f)
        {
            charge = MathF.Max(charge - (decayRate * dt), 0f);
        }

        if (charge > 0f || flashTime > 0f)
        {
            if (HoldButtonStates.Count >= MaxCachedStates && !HoldButtonStates.ContainsKey(stateId))
            {
                HoldButtonStates.Clear();
            }

            HoldButtonStates[stateId] = (charge, flashTime);
        }
        else
        {
            HoldButtonStates.Remove(stateId);
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        var colors = style.Colors;
        var rounding = style.FrameRounding;
        var s = UiTheme.Scale;

        var isFlashing = flashTime > 0f;
        var flashRatio = isFlashing ? Math.Clamp(flashTime / HoldFlashDuration, 0f, 1f) : 0f;

        var bgVec = colors[(int)ImGuiCol.Button];
        if (held || isFlashing)
        {
            bgVec = Vector4.Lerp(colors[(int)ImGuiCol.ButtonHovered], colors[(int)ImGuiCol.ButtonActive], 0.45f + (0.55f * charge));
        }
        else if (hovered)
        {
            bgVec = colors[(int)ImGuiCol.ButtonHovered];
        }

        draw.AddRectFilled(min, max, ImGui.GetColorU32(bgVec), rounding);

        // 内部柔和横向蓄力推进底色
        var activeVec = chargeColor ?? UiTheme.Rgb(UiTheme.Current.IsLight ? 0xFFF6D6u : 0xFFFBE6u);
        if (charge > 0f)
        {
            var fillWidth = MathF.Max(2f * s, (max.X - min.X) * charge);
            var washColor = activeVec with { W = activeVec.W * (isFlashing ? 0.38f * flashRatio + 0.14f : 0.24f) };
            draw.AddRectFilled(
                min,
                new Vector2(MathF.Min(max.X, min.X + fillWidth), max.Y),
                ImGui.GetColorU32(washColor),
                rounding);
        }

        var baseBorderThickness = style.FrameBorderSize > 0f ? style.FrameBorderSize : 1f * s;
        draw.AddRect(min, max, ImGui.GetColorU32(ImGuiCol.Border), rounding, ImDrawFlags.None, baseBorderThickness);

        if (charge > 0f)
        {
            var ringVec = activeVec;
            var ringThickness = MathF.Max(baseBorderThickness * 1.6f, 2.3f * s);
            if (isFlashing)
            {
                var highlight = MathF.Pow(flashRatio, 0.5f);
                ringVec = Vector4.Lerp(ringVec, Vector4.One, 0.70f * highlight);
                ringThickness += 1.4f * s * highlight;
                DrawHoldFlashGlow(draw, min, max, rounding, ringVec, 5.5f * s * highlight);
            }

            // 暗色衬边确保亮香槟蓄力边框在红/琥珀/金底色上都清晰锐利
            DrawHoldProgressBorder(draw, min, max, rounding, charge,
                ImGui.GetColorU32(new Vector4(0.05f, 0.05f, 0.06f, 0.52f)), ringThickness + (1.8f * s));
            DrawHoldProgressBorder(draw, min, max, rounding, charge, ImGui.GetColorU32(ringVec), ringThickness);
        }

        var textPos = min + ((max - min - textSize) * 0.5f);
        draw.AddText(textPos, ImGui.GetColorU32(ImGuiCol.Text), displaySpan);

        if (hovered && !string.IsNullOrEmpty(holdTooltip))
        {
            ImGui.SetTooltip(holdTooltip);
        }

        return completed;
    }

    private static ReadOnlySpan<char> GetDisplaySpan(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return default;
        }

        var span = text.AsSpan();
        var hashIdx = span.IndexOf("##", StringComparison.Ordinal);
        return hashIdx < 0 ? span : span[..hashIdx];
    }

    private static void DrawHoldFlashGlow(
        ImDrawListPtr draw, Vector2 min, Vector2 max, float rounding, Vector4 color, float maxSpread)
    {
        if (maxSpread <= 0.1f)
        {
            return;
        }

        const int steps = 3;
        for (var i = 0; i < steps; i++)
        {
            var t = (i + 1f) / steps;
            var expand = t * maxSpread;
            var falloff = 1f - t;
            var glowVec = color with { W = color.W * falloff * falloff * 0.45f };
            var pad = new Vector2(expand);
            draw.AddRect(min - pad, max + pad, ImGui.GetColorU32(glowVec), rounding + (expand * 0.6f), ImDrawFlags.None, 1.8f * UiTheme.Scale);
        }
    }

    /// <summary>
    /// 从左侧中点同步向上下两条路径沿圆角矩形外框蓄力包抄至右侧中点。
    /// </summary>
    private static void DrawHoldProgressBorder(
        ImDrawListPtr draw,
        Vector2 min,
        Vector2 max,
        float rounding,
        float charge,
        uint chargeColor,
        float thickness)
    {
        if (charge <= 0f)
        {
            return;
        }

        if (charge >= 1f)
        {
            draw.AddRect(min, max, chargeColor, rounding, ImDrawFlags.None, thickness);
            return;
        }

        var size = max - min;
        var r = Math.Clamp(rounding, 0f, MathF.Min(size.X * 0.5f, size.Y * 0.5f));
        var straightW = MathF.Max(0f, size.X - (2f * r));
        var straightH = MathF.Max(0f, size.Y - (2f * r));
        var verticalHalf = straightH * 0.5f;
        var arcLen = r * (MathF.PI * 0.5f);
        var branchTotal = verticalHalf + arcLen + straightW + arcLen + verticalHalf;
        if (branchTotal <= 0f)
        {
            return;
        }

        var progress = charge * branchTotal;
        var startPos = new Vector2(min.X, min.Y + (size.Y * 0.5f));

        DrawBranch(draw, min, max, r, straightW, verticalHalf, arcLen, startPos, progress, upper: true, chargeColor, thickness);
        DrawBranch(draw, min, max, r, straightW, verticalHalf, arcLen, startPos, progress, upper: false, chargeColor, thickness);
    }

    private static void DrawBranch(
        ImDrawListPtr draw,
        Vector2 min,
        Vector2 max,
        float r,
        float straightW,
        float verticalHalf,
        float arcLen,
        Vector2 startPos,
        float remaining,
        bool upper,
        uint chargeColor,
        float thickness)
    {
        var dirY = upper ? -1f : 1f;
        var edgeY = upper ? min.Y : max.Y;
        var leftCenterY = upper ? min.Y + r : max.Y - r;
        var leftEndAngle = upper ? MathF.PI * 1.5f : MathF.PI * 0.5f;
        var rightStartAngle = leftEndAngle;
        var rightEndAngle = upper ? MathF.PI * 2f : 0f;

        draw.PathClear();
        draw.PathLineTo(startPos);

        if (remaining <= verticalHalf)
        {
            draw.PathLineTo(new Vector2(min.X, startPos.Y + (dirY * remaining)));
            draw.PathStroke(chargeColor, ImDrawFlags.None, thickness);
            return;
        }

        remaining -= verticalHalf;

        if (r > 0f)
        {
            var leftCenter = new Vector2(min.X + r, leftCenterY);
            if (remaining <= arcLen)
            {
                var ratio = remaining / arcLen;
                var angle = MathF.PI + ((leftEndAngle - MathF.PI) * ratio);
                draw.PathArcTo(leftCenter, r, MathF.PI, angle, Math.Clamp((int)(14 * ratio), 4, 14));
                draw.PathStroke(chargeColor, ImDrawFlags.None, thickness);
                return;
            }

            draw.PathArcTo(leftCenter, r, MathF.PI, leftEndAngle, 14);
            remaining -= arcLen;
        }

        if (remaining <= straightW)
        {
            draw.PathLineTo(new Vector2(min.X + r + remaining, edgeY));
            draw.PathStroke(chargeColor, ImDrawFlags.None, thickness);
            return;
        }

        remaining -= straightW;

        if (r > 0f)
        {
            var rightCenter = new Vector2(max.X - r, leftCenterY);
            if (remaining <= arcLen)
            {
                var ratio = remaining / arcLen;
                var angle = rightStartAngle + ((rightEndAngle - rightStartAngle) * ratio);
                draw.PathArcTo(rightCenter, r, rightStartAngle, angle, Math.Clamp((int)(14 * ratio), 4, 14));
                draw.PathStroke(chargeColor, ImDrawFlags.None, thickness);
                return;
            }

            draw.PathArcTo(rightCenter, r, rightStartAngle, rightEndAngle, 14);
            remaining -= arcLen;
        }

        if (remaining > 0f)
        {
            var endY = upper
                ? min.Y + r + MathF.Min(remaining, verticalHalf)
                : max.Y - r - MathF.Min(remaining, verticalHalf);
            draw.PathLineTo(new Vector2(max.X, endY));
        }

        draw.PathStroke(chargeColor, ImDrawFlags.None, thickness);
    }
}
