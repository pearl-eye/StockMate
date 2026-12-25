using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Knowledge;

namespace StockMate.Windows;

/// <summary>
/// 材料反向制作用途完整清单弹窗：点击库存列表中的“用途 / 版本”列即可打开。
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
    private string searchText = string.Empty;
    private bool onlyMasterOrExpert;

    public UsageDetailModal(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Open(uint id, uint iconId, bool isHq, string displayName, MaterialUsageSummary summary)
    {
        this.itemId = id;
        this.itemIconId = iconId;
        this.itemIsHq = isHq;
        this.itemName = displayName;
        this.usage = summary;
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

        // 顶部材料信息概览
        UiFormat.DrawGameIcon(this.plugin.TextureProvider, this.itemIconId, this.itemIsHq, 28f);
        UiFormat.TryCopyItemNameOnClick(this.itemName);
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        ImGui.BeginGroup();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{this.itemName}（物品 ID：{this.itemId}）");
        UiFormat.TryCopyItemNameOnClick(this.itemName);
        var hasUsages = this.usage.Usages.Count > 0;
        if (hasUsages)
        {
            this.DrawUsageSummary();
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

    private void DrawUsageSummary()
    {
        var bandLabel = MaterialUsageSummary.GetExpansionFullLabel(this.usage.MaxExpansionBand);
        var levelRange = this.usage.DirectMinLevel > 0 && this.usage.DirectMinLevel != this.usage.DirectMaxLevel
            ? $"Lv.{this.usage.DirectMinLevel}～Lv.{this.usage.DirectMaxLevel}"
            : this.usage.DirectMaxLevel > 0
                ? $"Lv.{this.usage.DirectMaxLevel}"
                : "等级未知";
        var summaryLine = $"可直接制作 {this.usage.DirectRecipeCount} 种成品（{levelRange}，最高等级配方属于 {bandLabel}）";
        if (this.usage.TransitiveMaxLevel > this.usage.DirectMaxLevel)
        {
            var transBand = MaterialUsageSummary.GetExpansionShortLabel(MaterialUsageSummary.GetExpansionBand(this.usage.TransitiveMaxLevel));
            summaryLine += $"  |  制成半成品后，可用于最高 Lv.{this.usage.TransitiveMaxLevel} 的配方（{transBand}）";
        }

        UiFormat.DrawColoredText(UiFormat.ColorMuted, summaryLine);
    }

    private void DrawUsageTable()
    {
        // 弹窗内搜索与特殊配方筛选
        ImGui.SetNextItemWidth(UiTheme.Scaled(260f));
        ImGui.InputTextWithHint("##usageSearch"u8, "输入成品名称、制作职业或物品 ID…"u8, ref this.searchText, 128);

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        ImGui.Checkbox("仅看秘籍或高难配方##onlyMasterExpert"u8, ref this.onlyMasterOrExpert);

        var term = this.searchText.Trim();
        var filtered = this.usage.Usages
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

        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"显示 {filtered.Count} / {this.usage.Usages.Count} 种成品");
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

            foreach (var entry in filtered)
            {
                ImGui.TableNextRow();

                // 1. 成品图标与名称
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

                // 2. 等级 / 版本
                ImGui.TableNextColumn();
                var band = MaterialUsageSummary.GetExpansionBand(entry.RecipeLevel);
                var expShort = MaterialUsageSummary.GetExpansionShortLabel(band);
                UiFormat.DrawColoredText(
                    UiFormat.GetExpansionColor(band),
                    $"{entry.FormatLevelTag()} · {expShort}");

                // 3. 职业
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(string.IsNullOrEmpty(entry.CraftJobSummary) ? "-" : entry.CraftJobSummary);

                // 4. 每次消耗
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"×{entry.AmountRequired.ToString(CultureInfo.InvariantCulture)}");

                // 5. 特征标签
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
