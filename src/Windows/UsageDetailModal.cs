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
    private const string PopupId = "材料制作用途反查###StockMateUsageDetailModal";

    private static readonly Vector2 TableSize = new(760f, 340f);
    private static readonly Vector2 CloseButtonSize = new(120f, 0f);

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
        ImGui.SameLine(0f, 10f);
        ImGui.BeginGroup();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{this.itemName}（物品 ID：{this.itemId}）");

        var bandLabel = MaterialUsageSummary.GetExpansionFullLabel(this.usage.MaxExpansionBand);
        var levelRange = this.usage.DirectMinLevel > 0 && this.usage.DirectMinLevel != this.usage.DirectMaxLevel
            ? $"Lv.{this.usage.DirectMinLevel}～Lv.{this.usage.DirectMaxLevel}"
            : this.usage.DirectMaxLevel > 0
                ? $"Lv.{this.usage.DirectMaxLevel}"
                : "未知等级";
        var summaryLine = $"共直接用于 {this.usage.DirectRecipeCount} 种成品（{levelRange}，最高属 {bandLabel}）";
        if (this.usage.TransitiveMaxLevel > this.usage.DirectMaxLevel)
        {
            var transBand = MaterialUsageSummary.GetExpansionShortLabel(MaterialUsageSummary.GetExpansionBand(this.usage.TransitiveMaxLevel));
            summaryLine += $"  |  经半成品最高延伸至 Lv.{this.usage.TransitiveMaxLevel}（{transBand}）";
        }

        UiFormat.DrawColoredText(UiFormat.ColorMuted, summaryLine);
        ImGui.EndGroup();

        ImGui.Separator();
        ImGui.Spacing();

        // 弹窗内搜索与特殊配方筛选
        ImGui.SetNextItemWidth(260f);
        ImGui.InputTextWithHint("##usageSearch"u8, "搜索成品名称、职业或 ID..."u8, ref this.searchText, 128);

        ImGui.SameLine(0f, 12f);
        ImGui.Checkbox("仅看秘籍 / 高难配方##onlyMasterExpert"u8, ref this.onlyMasterOrExpert);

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

        ImGui.SameLine(0f, 12f);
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
            ImGui.TableSetupColumn("成品"u8, ImGuiTableColumnFlags.WidthFixed, 250f);
            ImGui.TableSetupColumn("配方等级 / 版本"u8, ImGuiTableColumnFlags.WidthFixed, 134f);
            ImGui.TableSetupColumn("制作职业"u8, ImGuiTableColumnFlags.WidthFixed, 124f);
            ImGui.TableSetupColumn("每次消耗"u8, ImGuiTableColumnFlags.WidthFixed, 80f);
            ImGui.TableSetupColumn("配方特征"u8, ImGuiTableColumnFlags.WidthFixed, 140f);
            ImGui.TableHeadersRow();

            foreach (var entry in filtered)
            {
                ImGui.TableNextRow();

                // 1. 成品图标与名称
                ImGui.TableNextColumn();
                UiFormat.DrawGameIcon(this.plugin.TextureProvider, entry.ResultIconId, false, 18f);
                ImGui.SameLine(0f, 6f);
                ImGui.TextUnformatted(entry.ResultItemName);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"{entry.ResultItemName}\n成品物品 ID：{entry.ResultItemId}");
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
                    UiFormat.DrawColoredText(UiFormat.ColorDanger, entry.RequiresMasterBook ? "高难 · 秘籍" : "高难配方");
                }
                else if (entry.RequiresMasterBook)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorWarning, "秘籍配方");
                }
                else if (entry.IsQuestExclusive)
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "任务专属");
                }
                else
                {
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "常规配方");
                }
            }

            ImGui.EndTable();
        }

        ImGui.Spacing();
        if (ImGui.Button("关闭"u8, CloseButtonSize))
        {
            this.isOpen = false;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }
}
