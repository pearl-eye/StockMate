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
    public static readonly Vector4 ColorAccent = new(0.45f, 0.78f, 1.00f, 1.00f);
    public static readonly Vector4 ColorGold = new(0.89f, 0.76f, 0.49f, 1.00f);
    public static readonly Vector4 ColorGoldMuted = new(0.72f, 0.61f, 0.40f, 0.88f);
    public static readonly Vector4 ColorTextSoft = new(0.88f, 0.86f, 0.82f, 1.00f);
    public static readonly Vector4 ColorSuccess = new(0.42f, 0.86f, 0.52f, 1.00f);
    public static readonly Vector4 ColorWarning = new(1.00f, 0.80f, 0.32f, 1.00f);
    public static readonly Vector4 ColorDanger = new(1.00f, 0.42f, 0.42f, 1.00f);
    public static readonly Vector4 ColorMuted = new(0.66f, 0.68f, 0.72f, 1.00f);
    public static readonly Vector4 ColorHq = new(0.98f, 0.84f, 0.42f, 1.00f);

    public static string FormatQualityTag(bool isHq) => isHq ? "[HQ]" : "[NQ]";

    public static string GetVerdictFilterLabel(VerdictFilter filter) => filter switch
    {
        VerdictFilter.LowDifficulty => "可精简",
        VerdictFilter.HighDifficulty => "建议保留",
        VerdictFilter.PendingReview => "待人工确认",
        _ => "全部",
    };

    public static string ResolveItemDisplayName(uint itemId, string? metadataName, string? fallbackName = null)
        => InventoryKeys.ResolveItemDisplayName(itemId, metadataName, fallbackName);

    public static Vector4 GetTaskStatusColor(AutoScanStatus status)
        => GetTaskStatusColor(status == AutoScanStatus.Completed, status == AutoScanStatus.Stopped, status == AutoScanStatus.Aborted);

    public static Vector4 GetTaskStatusColor(StackMergeStatus status)
        => GetTaskStatusColor(status == StackMergeStatus.Completed, status == StackMergeStatus.Stopped, status == StackMergeStatus.Aborted);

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
        var height = MathF.Min(maxHeight, (details.Count * 20f) + 14f);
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
            ? "尚未读取"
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
        InventoryScope.SaddleBag => "陆行鸟包",
        InventoryScope.PremiumSaddleBag => "高级陆行鸟包",
        _ => "库存",
    };

    public static string GetVerdictDisplayText(VerdictResult verdict) => verdict.FormatBaseLabel();

    public static Vector4 GetVerdictColor(RuleVerdict verdict) => verdict switch
    {
        RuleVerdict.LowDifficulty => ColorSuccess,
        RuleVerdict.HighDifficulty => ColorDanger,
        _ => ColorWarning,
    };

    public static Vector4 GetExpansionColor(UsageExpansionBand band) => band switch
    {
        UsageExpansionBand.Dt7x => ColorGold,
        UsageExpansionBand.Ew6x => ColorAccent,
        UsageExpansionBand.Shb5x or UsageExpansionBand.Sb4x => ColorTextSoft,
        _ => ColorMuted,
    };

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

    public static void PushGoldButtonStyle()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.42f, 0.34f, 0.16f, 0.88f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.54f, 0.44f, 0.21f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.62f, 0.50f, 0.24f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(0.99f, 0.95f, 0.84f, 1.00f));
    }

    public static void PushAmberButtonStyle()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.46f, 0.28f, 0.12f, 0.88f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.58f, 0.36f, 0.15f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.66f, 0.41f, 0.17f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.00f, 0.94f, 0.86f, 1.00f));
    }

    public static void PushDangerButtonStyle()
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.46f, 0.16f, 0.16f, 0.88f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.60f, 0.21f, 0.21f, 0.95f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(0.70f, 0.24f, 0.24f, 1.00f));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1.00f, 0.92f, 0.92f, 1.00f));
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
            ImGui.ColorConvertFloat4ToU32(new Vector4(0.52f, 0.50f, 0.48f, 0.55f)),
            1.0f);
        ImGui.SameLine(0f, spacing);
    }

    public static void DrawGameIcon(ITextureProvider textureProvider, uint iconId, bool isHq, float size = 22f)
    {
        var drawSize = new Vector2(size, size);
        if (iconId > 0)
        {
            var lookup = new GameIconLookup(iconId, isHq);
            if (textureProvider.GetFromGameIcon(lookup).TryGetWrap(out var wrap, out _))
            {
                ImGui.Image(wrap.Handle, drawSize);
                return;
            }
        }

        // 图标尚未就绪时用柔和占位框维持对齐，不抖动布局。
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(drawSize);
        var drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(pos, pos + drawSize, ImGui.ColorConvertFloat4ToU32(new Vector4(0.20f, 0.22f, 0.26f, 0.8f)), 3f);
        drawList.AddRect(pos, pos + drawSize, ImGui.ColorConvertFloat4ToU32(new Vector4(0.38f, 0.42f, 0.48f, 0.8f)), 3f);
    }
}
