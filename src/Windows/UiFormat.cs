using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal static class UiFormat
{
    private static string lastCopiedItemName = string.Empty;
    private static long lastCopiedAtTick;
    private static uint lastCopiedRootWindowId;
    private static int lastToastDrawnFrame = -1;

    public static Vector4 ColorAccent => UiTheme.Rgb(UiTheme.Current.Accent);
    public static Vector4 ColorGold => UiTheme.Rgb(UiTheme.Current.Accent);
    public static Vector4 ColorGoldMuted => UiTheme.Rgb(UiTheme.Current.Accent, 0.82f);
    public static Vector4 ColorTextSoft => UiTheme.Rgb(UiTheme.Current.Ink, 0.94f);
    public static Vector4 ColorSuccess => UiTheme.Rgb(UiTheme.Current.Gain);
    public static Vector4 ColorWarning => UiTheme.Rgb(UiTheme.Current.Loss);
    public static Vector4 ColorDanger => UiTheme.Rgb(UiTheme.Current.Danger);
    public static Vector4 ColorMuted => UiTheme.Rgb(UiTheme.Current.Muted);
    public static Vector4 ColorHq => UiTheme.Rgb(UiTheme.Current.Accent);

    public static string FormatQualityTag(bool isHq) => isHq ? "[HQ]" : "[NQ]";

    public static void DrawKnowledgeStatus(ItemKnowledgeService knowledge)
    {
        var failed = knowledge.HasFailed;
        DrawColoredText(failed ? ColorWarning : ColorMuted, failed
            ? "材料和配方加载失败，请重新加载插件。"
            : "正在加载材料和配方…");
    }

    /// <summary>只绘制表格可见范围内的等高行。</summary>
    public static IEnumerable<T> VisibleRows<T>(IReadOnlyList<T> rows)
    {
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(rows.Count);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    yield return rows[i];
                }
            }
        }
        finally
        {
            clipper.Destroy();
        }
    }

    public static string GetVerdictFilterLabel(VerdictFilter filter) => filter switch
    {
        VerdictFilter.LowDifficulty => "可精简",
        VerdictFilter.HighDifficulty => "建议保留",
        VerdictFilter.PriorityKeep => "优先保留",
        VerdictFilter.PendingReview => "待确认",
        _ => "全部",
    };

    public static string ResolveItemDisplayName(uint itemId, string? metadataName, string? fallbackName = null)
        => InventoryKeys.ResolveItemDisplayName(itemId, metadataName, fallbackName);

    public static Vector4 GetTaskStatusColor(AutoScanStatus status)
        => GetTaskStatusColor(status == AutoScanStatus.Completed, status == AutoScanStatus.Stopped, status == AutoScanStatus.Aborted);

    public static Vector4 GetTaskStatusColor(StackMergeStatus status)
        => GetTaskStatusColor(status == StackMergeStatus.Completed, status == StackMergeStatus.Stopped, status == StackMergeStatus.Aborted);

    public static Vector4 GetTaskStatusColor(RecipeRestockStatus status)
        => GetTaskStatusColor(status == RecipeRestockStatus.Completed, status == RecipeRestockStatus.Stopped, status == RecipeRestockStatus.Aborted);

    public static Vector4 GetTaskStatusColor(RetainerSwapStatus status)
        => GetTaskStatusColor(status == RetainerSwapStatus.Completed, status == RetainerSwapStatus.Stopped, status == RetainerSwapStatus.Aborted);

    public static Vector4 GetTaskStatusColor(OrganizationExecStatus status)
        => GetTaskStatusColor(status == OrganizationExecStatus.Completed, status == OrganizationExecStatus.Stopped, status == OrganizationExecStatus.Aborted);

    private static Vector4 GetTaskStatusColor(bool completed, bool stopped, bool aborted)
        => completed ? ColorSuccess : stopped ? ColorWarning : aborted ? ColorDanger : ColorMuted;

    public static void DrawSkippedDetailsPanel(
        string title, IReadOnlyList<string> details, string childId, Vector4 titleColor, float maxHeight = 110f)
    {
        if (details.Count == 0)
        {
            return;
        }

        ImGui.Spacing();
        ImGui.Separator();
        DrawColoredText(titleColor, $"{title}（{details.Count} 项）");
        var height = MathF.Min(UiTheme.Scaled(maxHeight), details.Count * ImGui.GetTextLineHeightWithSpacing() + UiTheme.Scaled(24f));
        if (ImGui.BeginChild(childId, new Vector2(0f, height), true, ImGuiWindowFlags.None))
        {
            for (var i = 0; i < details.Count; i++)
            {
                ImGui.Bullet();
                ImGui.SameLine();
                ImGui.TextWrapped(details[i]);
            }
        }

        ImGui.EndChild();
    }

    public static string FormatLocalTime(DateTime utc)
    {
        return utc == default
            ? "暂无读取记录"
            : utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public static string FormatGil(long gil)
    {
        return $"{gil.ToString("N0", CultureInfo.InvariantCulture)} Gil";
    }

    public static string GetScopeTitle(InventoryScope scope) => scope switch
    {
        InventoryScope.Retainer => "雇员库存",
        InventoryScope.PlayerBag => "背包",
        InventoryScope.SaddleBag => "陆行鸟鞍囊",
        InventoryScope.PremiumSaddleBag => "高级陆行鸟鞍囊",
        _ => "库存",
    };

    public static string GetVerdictDisplayText(VerdictResult verdict) => verdict.FormatBaseLabel();

    public static Vector4 GetVerdictColor(RuleVerdict verdict) => verdict switch
    {
        RuleVerdict.LowDifficulty => ColorSuccess,
        RuleVerdict.HighDifficulty => ColorWarning,
        RuleVerdict.PriorityKeep => ColorDanger,
        _ => ColorMuted,
    };

    public static string FormatRelativeTime(DateTimeOffset? utc)
    {
        if (utc is null)
        {
            return "未知";
        }

        var elapsed = DateTimeOffset.UtcNow - utc.Value;
        return elapsed.TotalMinutes < 1 ? "刚刚"
            : elapsed.TotalHours < 1 ? $"{elapsed.Minutes} 分钟前"
            : elapsed.TotalDays < 1 ? $"{elapsed.Hours} 小时前"
            : $"{elapsed.Days} 天前";
    }

    public static Vector4 GetExpansionColor(UsageExpansionBand band) => band switch
    {
        UsageExpansionBand.Dt7x => ColorGold,
        UsageExpansionBand.Ew6x => ColorAccent,
        UsageExpansionBand.Shb5x or UsageExpansionBand.Sb4x => ColorTextSoft,
        _ => ColorMuted,
    };

    public static void DrawOrnateGoldWindowFrame(bool compact = false, bool drawTitleDivider = false)
        => UiEmblemFrame.DrawWindowBezel(compact, drawTitleDivider);

    public static void CopyItemName(string itemName)
    {
        if (string.IsNullOrWhiteSpace(itemName))
            return;

        var trimmed = itemName.Trim();
        ImGui.SetClipboardText(trimmed);
        lastCopiedItemName = trimmed;
        lastCopiedAtTick = Environment.TickCount64;
        lastCopiedRootWindowId = GetCurrentRootWindowId();
    }

    public static bool TryCopyItemNameOnClick(string itemName)
    {
        if (string.IsNullOrWhiteSpace(itemName))
            return false;
        if (ImGui.IsItemHovered())
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (!ImGui.IsItemClicked(ImGuiMouseButton.Left))
            return false;

        CopyItemName(itemName);
        return true;
    }

    public static bool DrawCopyableItemName(string itemName, Vector4? textColor = null, bool alignToFrame = true)
    {
        if (alignToFrame)
            ImGui.AlignTextToFramePadding();
        if (textColor.HasValue)
            DrawColoredText(textColor.Value, itemName);
        else
            ImGui.TextUnformatted(itemName);
        return TryCopyItemNameOnClick(itemName);
    }

    public static void DrawCopyToastOverlay()
    {
        var elapsed = Environment.TickCount64 - lastCopiedAtTick;
        if (lastCopiedItemName.Length == 0 || elapsed >= 1800)
            return;

        var currentRootId = GetCurrentRootWindowId();
        if (lastCopiedRootWindowId != 0 && currentRootId != lastCopiedRootWindowId)
            return;

        var frame = ImGui.GetFrameCount();
        if (lastCopiedRootWindowId == 0 && lastToastDrawnFrame == frame)
            return;
        lastToastDrawnFrame = frame;

        var t = MathF.Min(1f, (1800 - elapsed) / 400f);
        var alpha = t * t * (3f - 2f * t);
        var label = $"已复制物品名称：{lastCopiedItemName}";
        var pad = new Vector2(12f, 5f) * UiTheme.Scale;
        var size = ImGui.CalcTextSize(label) + (2f * pad);
        var origin = ImGui.GetWindowPos();
        var windowSize = ImGui.GetWindowSize();
        var desiredMargin = new Vector2(
            windowSize.X >= UiTheme.Scaled(420f) ? 28f : 14f,
            windowSize.Y >= UiTheme.Scaled(160f) ? 24f : 10f) * UiTheme.Scale;
        var margin = Vector2.Min(desiredMargin, Vector2.Max(Vector2.Zero, (windowSize - size) * 0.5f));
        var max = origin + windowSize - margin;
        var min = Vector2.Max(origin + margin, max - size);
        var theme = UiTheme.Current;
        var viewport = ImGui.GetWindowViewport();
        var draw = !viewport.IsNull ? ImGui.GetForegroundDrawList(viewport) : ImGui.GetForegroundDrawList();
        draw.PushClipRect(origin, origin + windowSize, false);
        var radius = size.Y * 0.5f;
        var shadowOffset = new Vector2(0f, UiTheme.Scaled(2f));
        var shadowExpand = new Vector2(UiTheme.Scaled(1f));
        draw.AddRectFilled(
            min + shadowOffset - shadowExpand,
            max + shadowOffset + shadowExpand,
            UiTheme.RgbU32(0x000000u, (theme.IsLight ? 0.22f : 0.42f) * alpha),
            radius + UiTheme.Scaled(1f));
        draw.AddRectFilled(min, max, UiTheme.RgbU32(theme.Panel, 0.98f * alpha), radius);
        draw.AddRect(min, max, UiTheme.RgbU32(UiTheme.GetBezelPalette().BrassMid, 0.92f * alpha),
            radius, ImDrawFlags.None, UiTheme.Scaled(1.2f));
        draw.AddText(min + pad, UiTheme.RgbU32(theme.Ink, alpha), label);
        draw.PopClipRect();
    }

    private static uint GetCurrentRootWindowId()
    {
        var context = ImGui.GetCurrentContext();
        if (context.IsNull)
            return 0;

        var window = context.CurrentWindow;
        if (window.IsNull)
            return 0;

        var root = window.RootWindow;
        return !root.IsNull ? root.ID : window.ID;
    }

    public static void DrawColoredText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(text);
        ImGui.PopStyleColor();
    }

    public static void DrawColoredTextWrapped(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    public static void PushGoldButtonStyle() => PushButtonStyle(ColorGold);

    public static void PushSuccessButtonStyle() => PushButtonStyle(ColorSuccess);

    public static void PushAmberButtonStyle() => PushButtonStyle(ColorWarning);

    public static void PushDangerButtonStyle() => PushButtonStyle(ColorDanger);

    public static void PushMutedButtonStyle()
    {
        var p = UiTheme.Current;
        var baseColor = UiTheme.Rgb(p.Field);
        var hoverColor = Vector4.Lerp(baseColor, UiTheme.Rgb(p.Edge), 0.25f);
        ImGui.PushStyleColor(ImGuiCol.Button, baseColor);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, hoverColor);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, baseColor);
        ImGui.PushStyleColor(ImGuiCol.Text, UiTheme.Rgb(p.Muted));
    }

    private static void PushButtonStyle(Vector4 tint)
    {
        var surface = UiTheme.Rgb(UiTheme.Current.Base);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Lerp(tint, surface, 0.04f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, tint);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Lerp(tint, surface, 0.12f));
        ImGui.PushStyleColor(ImGuiCol.Text, UiTheme.Rgb(UiTheme.Current.IsLight ? 0xFFFFFFu : 0x101010u));
    }

    public static bool BeginCardPanel(string id, Vector2 size, bool border = true)
    {
        var p = UiTheme.Current;
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Vector4.Lerp(UiTheme.Rgb(p.Base), UiTheme.Rgb(p.Panel), 0.35f));
        var visible = ImGui.BeginChild(id, size, border, ImGuiWindowFlags.None);
        ImGui.PopStyleColor();
        return visible;
    }

    public static void EndCardPanel() => ImGui.EndChild();

    public static bool BeginToolbarPanel(string id, float height = 0f)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, UiTheme.Rgb(UiTheme.Current.Field, 0.64f));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(9, 6) * UiTheme.Scale);
        var visible = ImGui.BeginChild(id, new Vector2(0, height > 0 ? height : ImGui.GetFrameHeight() + UiTheme.Scaled(14)), true, ImGuiWindowFlags.None);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        return visible;
    }

    public static void EndToolbarPanel() => EndCardPanel();

    public static void DrawCapacityBar(int current, int max, int projected = -1, float height = 5f)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X), UiTheme.Scaled(height));
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        var p = UiTheme.Current;
        draw.AddRectFilled(pos, pos + size, UiTheme.RgbU32(p.Field), size.Y / 2);
        if (max <= 0)
        {
            return;
        }

        float Width(int count) => size.X * Math.Clamp((float)count / max, 0f, 1f);
        var used = Width(current);
        draw.AddRectFilled(pos, pos + new Vector2(used, size.Y), UiTheme.RgbU32(current > max ? p.Danger : p.Accent), size.Y / 2);
        if (projected < 0 || projected == current)
        {
            return;
        }

        var target = Width(projected);
        var start = MathF.Min(used, target);
        if (projected > max)
        {
            start = MathF.Min(start, MathF.Max(0, size.X - UiTheme.Scaled(5)));
        }

        var delta = projected > max ? p.Danger : projected < current ? p.Gain : p.Loss;
        draw.AddRectFilled(pos + new Vector2(start, 0), pos + new Vector2(MathF.Max(used, target), size.Y), UiTheme.RgbU32(delta));
    }

    public static void DrawSectionHeader(string title, string? subtitle = null)
    {
        DrawColoredText(ColorGold, title);
        if (!string.IsNullOrEmpty(subtitle))
        {
            DrawColoredTextWrapped(ColorMuted, subtitle);
        }

        ImGui.Separator();
    }

    public static void DrawStatusPill(string label, Vector4 accentColor)
    {
        var pos = ImGui.GetCursorScreenPos();
        var pad = new Vector2(8, 3) * UiTheme.Scale;
        var size = ImGui.CalcTextSize(label) + 2 * pad;
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        var tint = accentColor;
        tint.W *= 0.12f;
        draw.AddRectFilled(pos, pos + size, ImGui.ColorConvertFloat4ToU32(tint), size.Y / 2);
        draw.AddText(pos + pad, ImGui.ColorConvertFloat4ToU32(accentColor), label);
    }

    public static bool DrawFilterPill(string id, string label, Vector4 accentColor, bool active)
    {
        var pos = ImGui.GetCursorScreenPos();
        var pad = new Vector2(8, 3) * UiTheme.Scale;
        var size = ImGui.CalcTextSize(label) + 2 * pad;
        var clicked = ImGui.InvisibleButton(id, size);
        var hovered = ImGui.IsItemHovered();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var draw = ImGui.GetWindowDrawList();
        var tint = accentColor;
        tint.W *= active ? 0.26f : hovered ? 0.20f : 0.12f;
        var radius = size.Y / 2;
        draw.AddRectFilled(pos, pos + size, ImGui.ColorConvertFloat4ToU32(tint), radius);
        if (active)
        {
            var border = accentColor;
            border.W *= 0.85f;
            draw.AddRect(pos, pos + size, ImGui.ColorConvertFloat4ToU32(border), radius, ImDrawFlags.None, 1.2f * UiTheme.Scale);
        }

        draw.AddText(pos + pad, ImGui.ColorConvertFloat4ToU32(accentColor), label);
        return clicked;
    }

    public static void DrawColorDotLegend(string label, Vector4 dotColor)
    {
        var pos = ImGui.GetCursorScreenPos();
        var radius = UiTheme.Scaled(3.5f);
        var dotSlot = UiTheme.Scaled(12f);
        var lineHeight = ImGui.GetTextLineHeight();
        var textSize = ImGui.CalcTextSize(label);
        var totalSize = new Vector2(dotSlot + textSize.X, lineHeight);
        ImGui.Dummy(totalSize);
        var draw = ImGui.GetWindowDrawList();
        var center = new Vector2(pos.X + radius + UiTheme.Scaled(1f), pos.Y + (lineHeight * 0.5f));
        draw.AddCircleFilled(center, radius, ImGui.ColorConvertFloat4ToU32(dotColor));
        draw.AddText(new Vector2(pos.X + dotSlot, pos.Y), ImGui.ColorConvertFloat4ToU32(ColorTextSoft), label);
    }

    public static void DrawStripeCardFrame(Vector2 min, Vector2 max, Vector4 stripeColor, Vector4? borderOverride = null)
    {
        var draw = ImGui.GetWindowDrawList();
        var radius = UiTheme.Scaled(7);
        var border = borderOverride ?? UiTheme.Rgb(UiTheme.Current.Edge, 0.65f);
        draw.AddRectFilled(min, max, UiTheme.RgbU32(UiTheme.Current.Panel), radius);
        draw.AddRect(min, max, ImGui.ColorConvertFloat4ToU32(border), radius);
        draw.AddRectFilled(min + new Vector2(0, radius), new Vector2(min.X + UiTheme.Scaled(3), max.Y - radius),
            ImGui.ColorConvertFloat4ToU32(stripeColor), UiTheme.Scaled(1.5f));
    }

    public static void PopButtonStyle()
    {
        ImGui.PopStyleColor(4);
    }

    public static void DrawInlineVerticalDivider(float spacing = 10f)
    {
        ImGui.SameLine(0f, spacing);
        var pos = ImGui.GetCursorScreenPos();
        var height = ImGui.GetFrameHeight();
        ImGui.Dummy(new Vector2(1f, height));
        ImGui.GetWindowDrawList().AddLine(
            new Vector2(pos.X, pos.Y + 3f),
            new Vector2(pos.X, pos.Y + height - 3f),
            UiTheme.RgbU32(UiTheme.Current.Edge),
            1.0f);
        ImGui.SameLine(0f, spacing);
    }

    public static void DrawGameIcon(ITextureProvider textureProvider, uint iconId, bool isHq, float size = 22f)
    {
        var drawSize = new Vector2(UiTheme.Scaled(size));
        if (iconId > 0)
        {
            var lookup = new GameIconLookup(iconId, isHq);
            if (textureProvider.GetFromGameIcon(lookup).TryGetWrap(out var wrap, out _))
            {
                ImGui.Image(wrap.Handle, drawSize);
                return;
            }
        }

        // 图标尚未就绪时用柔和占位框维持排列整齐，不抖动布局。
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(drawSize);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + drawSize, UiTheme.RgbU32(UiTheme.Current.Field), UiTheme.Scaled(3f));
        drawList.AddRect(pos, pos + drawSize, UiTheme.RgbU32(UiTheme.Current.Edge), UiTheme.Scaled(3f));
    }
}
