using System;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Market;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private void DrawMarketTab()
    {
        var config = this.plugin.Configuration.Market;
        var inventory = this.plugin.Inventory;
        var market = this.plugin.Market;
        var changed = false;

        void Toggle(string label, bool value, Action<bool> apply)
        {
            if (UiControls.ToggleSwitch(label, ref value))
            {
                apply(value);
                changed = true;
            }
        }

        void Amount(string label, long current, Action<long> apply)
        {
            var text = current.ToString();
            ImGui.SetNextItemWidth(UiTheme.Scaled(138f));
            if (ImGui.InputText(label, ref text, 20, ImGuiInputTextFlags.CharsDecimal)
                && long.TryParse(text, out var amount) && amount >= 0)
            {
                apply(amount);
                changed = true;
            }
        }

        UiFormat.DrawSectionHeader("跨服市场价格");
        ImGui.TextWrapped("数据来自 Universalis。查询仅发送查询范围与物品编号，角色、雇员与持有数量保存在本地。");
        Toggle("启用跨服市场价格查询", config.Enabled, x => config.Enabled = x);
        ImGui.BeginDisabled(!config.Enabled);
        ImGui.SetNextItemWidth(UiTheme.Scaled(200f));
        if (ImGui.BeginCombo("列表优先显示", config.PrimaryScope == MarketPrimaryScope.RegionChina ? "国服全服最低价" : "当前服务器最低价"))
        {
            foreach (var scope in Enum.GetValues<MarketPrimaryScope>())
            {
                if (ImGui.Selectable(scope == MarketPrimaryScope.RegionChina ? "国服全服最低价" : "当前服务器最低价", config.PrimaryScope == scope))
                {
                    config.PrimaryScope = scope;
                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "登录后一次查询即可取得本服与国服报价。优先范围暂无报价时，显示另一范围的价格。");
        Toggle("在库存列表显示市场最低价列", config.ShowMarketPriceColumn, x => config.ShowMarketPriceColumn = x);
        Toggle("自动在后台获取当前页面可见物品市价", config.AutoFetchVisibleItems, x => config.AutoFetchVisibleItems = x);
        if (!config.AutoFetchVisibleItems)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "仅在手动刷新或查看各服务器市价时查询。");
        }

        var hours = config.CacheTtlHours;
        var minutes = config.EmptyListingCacheMinutes;
        ImGui.SetNextItemWidth(UiTheme.Scaled(200f));
        if (ImGui.SliderInt("价格有效期（小时）", ref hours, 1, 72))
        {
            config.CacheTtlHours = hours;
            changed = true;
        }

        ImGui.SetNextItemWidth(UiTheme.Scaled(200f));
        if (ImGui.SliderInt("暂无在售记录时的有效期（分钟）", ref minutes, 10, 720))
        {
            config.EmptyListingCacheMinutes = minutes;
            changed = true;
        }

        UiFormat.DrawSectionHeader("整理建议与提醒", "金额单位为金币。");
        Toggle("高市价可精简材料自动升档为建议保留", config.EnableHighMarketPromote, x => config.EnableHighMarketPromote = x);
        Amount("最低单价", config.HighMarketPromoteMinUnitPrice, x => config.HighMarketPromoteMinUnitPrice = x);
        ImGui.SameLine();
        Amount("或最低估算总值", config.HighMarketPromoteMinTotalValue, x => config.HighMarketPromoteMinTotalValue = x);
        Toggle("高难度但低市价材料标出「市场廉价可直购」", config.EnableCheapMarketBadge, x => config.EnableCheapMarketBadge = x);
        Amount("单价上限", config.CheapMarketMaxUnitPrice, x => config.CheapMarketMaxUnitPrice = x);
        Toggle("npc商店售卖或丢弃前提示高市价物品", config.EnableDisposalHighValueWarning, x => config.EnableDisposalHighValueWarning = x);
        Amount("单价下限", config.DisposalWarningMinUnitPrice, x => config.DisposalWarningMinUnitPrice = x);
        ImGui.SameLine();
        Amount("且市场与回收差额下限", config.DisposalWarningMinProfitDiff, x => config.DisposalWarningMinProfitDiff = x);
        ImGui.EndDisabled();

        if (changed)
        {
            config.Normalize();
            this.plugin.SaveConfiguration();
        }

        UiFormat.DrawSectionHeader("查询状态");
        var status = market.GetStatus();
        var resume = status.IsCircuitOpen ? status.CircuitResumeUtc : status.RateLimitResumeUtc;
        UiFormat.DrawStatusPill(!config.Enabled ? "已关闭" : resume.HasValue
            ? $"{(status.IsCircuitOpen ? "连续查询失败" : "查询频繁")}，{resume.Value.ToLocalTime():HH:mm:ss} 恢复" : "已开启",
            !config.Enabled ? UiFormat.ColorMuted : resume.HasValue ? UiFormat.ColorWarning : UiFormat.ColorSuccess);
        ImGui.SameLine();
        ImGui.TextUnformatted($"本服  {(inventory.CurrentHomeWorldId == 0 ? "未登录" : inventory.CurrentHomeWorldName)}    已缓存 {status.CachedItemCount} 种    等待 {status.PendingCount}    查询中 {status.InFlightCount}");
        if (!string.IsNullOrEmpty(status.LastError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, $"最近查询提示：{status.LastError}");
        }

        ImGui.BeginDisabled(!config.Enabled || inventory.CurrentSnapshot == null);
        if (ImGui.Button("刷新当前库存全部可交易市价") && inventory.CurrentSnapshot is { } snapshot)
        {
            var ids = snapshot.Containers.SelectMany(x => x.Items).Where(x => x.Quantity > 0)
                .Select(x => x.ItemId).Distinct().Where(id => inventory.GetItemMetadata(id).IsMarketable);
            market.RequestFullRefresh(ids, inventory.CurrentHomeWorldId, true);
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        if (UiControls.HoldButton("清空市价缓存", new Vector2(UiTheme.Scaled(160f), 0f)))
        {
            market.CancelBackgroundQueue();
            market.ClearCache();
        }
    }
}
