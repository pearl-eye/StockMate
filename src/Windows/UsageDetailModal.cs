using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;

namespace StockMate.Windows;

/// <summary>
/// 材料反向制作用途完整清单弹窗，可从库存列表、白名单列表的「用途 / 版本」列或背包右键菜单打开。
/// </summary>
internal sealed class UsageDetailModal
{
    private const string PopupId = "材料用途与配方###StockMateUsageDetailModal";

    private static Vector2 TableSize => new(UiTheme.Scaled(760f), UiTheme.Scaled(340f));
    private static Vector2 CloseButtonSize => new(UiTheme.Scaled(120f), 0f);

    private readonly Plugin plugin;
    private bool requestOpen;
    private bool isOpen;
    private uint itemId;
    private uint itemIconId;
    private bool itemIsHq;
    private string itemName = string.Empty;
    private MaterialUsageSummary usage = MaterialUsageSummary.Empty;
    private bool pendingLookup;
    private string? usageSummary;
    private IReadOnlyList<RecipeUsageEntry> filtered = [];
    private string searchText = string.Empty;
    private bool onlyMasterOrExpert;

    public UsageDetailModal(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Open(uint id, uint iconId, bool isHq, string displayName, MaterialUsageSummary? summary = null)
    {
        this.itemId = id;
        this.itemIconId = iconId;
        this.itemIsHq = isHq;
        this.itemName = displayName;
        this.pendingLookup = summary is null;
        this.usage = summary ?? MaterialUsageSummary.Empty;
        this.usageSummary = null;
        this.filtered = this.usage.Usages;
        this.searchText = string.Empty;
        this.onlyMasterOrExpert = false;
        this.requestOpen = true;
        this.isOpen = true;
    }

    public void Draw()
    {
        if (this.requestOpen)
        {
            ImGui.OpenPopup(PopupId);
            this.requestOpen = false;
        }

        if (!ImGui.BeginPopupModal(PopupId, ref this.isOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        UiFormat.DrawGameIcon(this.plugin.TextureProvider, this.itemIconId, this.itemIsHq, 28f);
        UiFormat.TryCopyItemNameOnClick(this.itemName);
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.BeginGroup();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{this.itemName}（物品 ID：{this.itemId}）");
        UiFormat.TryCopyItemNameOnClick(this.itemName);
        if (this.pendingLookup && this.plugin.Knowledge.IsReady)
        {
            this.usage = this.plugin.Knowledge.GetProfile(this.itemId).Usage;
            this.filtered = this.usage.Usages;
            this.pendingLookup = false;
        }

        var hasUsages = this.usage.Usages.Count > 0;
        if (this.pendingLookup)
        {
            UiFormat.DrawKnowledgeStatus(this.plugin.Knowledge);
        }
        else if (hasUsages)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, this.usageSummary ??= this.FormatUsageSummary());
        }
        else
        {
            UiFormat.DrawColoredText(UiFormat.ColorTextSoft, "暂未找到直接使用该物品的配方。");
        }

        ImGui.EndGroup();
        ImGui.Separator();
        if (hasUsages)
        {
            ImGui.Spacing();
            this.DrawUsageTable();
        }

        ImGui.Spacing();
        if (ImGui.Button("关闭"u8, CloseButtonSize))
        {
            this.isOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        UiFormat.DrawCopyToastOverlay();
        ImGui.EndPopup();
    }

    private string FormatUsageSummary()
    {
        var bandLabel = MaterialUsageSummary.GetExpansionFullLabel(this.usage.MaxExpansionBand);
        var levelRange = this.usage.DirectMinLevel > 0 && this.usage.DirectMinLevel != this.usage.DirectMaxLevel
            ? $"Lv.{this.usage.DirectMinLevel}～Lv.{this.usage.DirectMaxLevel}"
            : this.usage.DirectMaxLevel > 0
                ? $"Lv.{this.usage.DirectMaxLevel}"
                : "等级未知";
        var summaryLine = $"可直接制作 {this.usage.DirectRecipeCount} 种成品（{levelRange}，最高等级配方来自 {bandLabel}）";
        if (this.usage.TransitiveMaxLevel > this.usage.DirectMaxLevel)
        {
            var transBand = MaterialUsageSummary.GetExpansionShortLabel(MaterialUsageSummary.GetExpansionBand(this.usage.TransitiveMaxLevel));
            summaryLine += $"  |  制成半成品后，最高可用于 Lv.{this.usage.TransitiveMaxLevel} 配方（{transBand}）";
        }

        return summaryLine;
    }

    private IReadOnlyList<RecipeUsageEntry> FilterUsages()
    {
        var term = this.searchText.Trim();
        if (term.Length == 0 && !this.onlyMasterOrExpert)
        {
            return this.usage.Usages;
        }

        return this.usage.Usages
            .Where(u =>
            {
                if (this.onlyMasterOrExpert && !u.RequiresMasterBook && !u.IsExpert)
                {
                    return false;
                }

                if (term.Length == 0)
                {
                    return true;
                }

                return u.ResultItemName.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || u.CraftJobSummary.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || u.ResultItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal);
            })
            .ToList();
    }

    private void DrawUsageTable()
    {
        ImGui.SetNextItemWidth(UiTheme.Scaled(260f));
        var changed = ImGui.InputTextWithHint("##usageSearch"u8, "成品名称、制作职业或成品 ID…"u8, ref this.searchText, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        changed |= ImGui.Checkbox("仅看秘籍或高难配方##onlyMasterExpert"u8, ref this.onlyMasterOrExpert);
        if (changed)
        {
            this.filtered = this.FilterUsages();
        }

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"显示 {this.filtered.Count} / {this.usage.Usages.Count} 种成品");
        ImGui.Spacing();

        if (ImGui.BeginTable(
                "StockMateUsageDetailTableV1"u8,
                5,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.PadOuterX
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.Resizable
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                TableSize))
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("成品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(250f));
            ImGui.TableSetupColumn("配方等级 / 版本"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(134f));
            ImGui.TableSetupColumn("制作职业"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(124f));
            ImGui.TableSetupColumn("每次消耗"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(80f));
            ImGui.TableSetupColumn("配方特征"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(140f));
            ImGui.TableHeadersRow();

            foreach (var entry in UiFormat.VisibleRows(this.filtered))
            {
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, entry.ResultIconId, false, 18f);
                UiFormat.TryCopyItemNameOnClick(entry.ResultItemName);
                var iconHovered = ImGui.IsItemHovered();
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                ImGui.TextUnformatted(entry.ResultItemName);
                UiFormat.TryCopyItemNameOnClick(entry.ResultItemName);
                if (iconHovered || ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"{entry.ResultItemName}\n物品 ID：{entry.ResultItemId}\n左键点击复制成品名称");
                }

                ImGui.TableNextColumn();
                var band = MaterialUsageSummary.GetExpansionBand(entry.RecipeLevel);
                var expShort = MaterialUsageSummary.GetExpansionShortLabel(band);
                UiFormat.DrawColoredText(
                    UiFormat.GetExpansionColor(band),
                    $"{entry.FormatLevelTag()} · {expShort}");

                ImGui.TableNextColumn();
                ImGui.TextUnformatted(string.IsNullOrEmpty(entry.CraftJobSummary) ? "-" : entry.CraftJobSummary);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"×{entry.AmountRequired.ToString(CultureInfo.InvariantCulture)}");

                ImGui.TableNextColumn();
                if (entry.IsExpert)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorDanger, entry.RequiresMasterBook ? "高难秘籍配方" : "高难配方");
                }
                else if (entry.RequiresMasterBook)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorWarning, "秘籍配方");
                }
                else if (entry.IsQuestExclusive)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "任务配方");
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "常规配方");
                }
            }

            ImGui.EndTable();
        }
    }
}
