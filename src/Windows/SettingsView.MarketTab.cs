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
        ImGui.TextWrapped("市价来自 Universalis。仅发送查询范围和物品编号，角色、雇员和库存数量保留在本地。");
        Toggle("启用跨服市场价格查询", config.Enabled, x => config.Enabled = x);
        ImGui.BeginDisabled(!config.Enabled);
        ImGui.SetNextItemWidth(UiTheme.Scaled(200f));
        if (ImGui.BeginCombo("列表优先显示", config.PrimaryScope == MarketPrimaryScope.RegionChina ? "国服全服最低价" : "本服最低价"))
        {
            foreach (var scope in Enum.GetValues<MarketPrimaryScope>())
            {
                if (ImGui.Selectable(scope == MarketPrimaryScope.RegionChina ? "国服全服最低价" : "本服最低价", config.PrimaryScope == scope))
                {
                    config.PrimaryScope = scope;
                    changed = true;
                }
            }

            ImGui.EndCombo();
        }

        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "所选范围暂无报价时，显示另一范围的最低价。");
        Toggle("在库存列表显示市场最低价", config.ShowMarketPriceColumn, x => config.ShowMarketPriceColumn = x);
        Toggle("自动查询当前可见物品的市价", config.AutoFetchVisibleItems, x => config.AutoFetchVisibleItems = x);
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
        if (ImGui.SliderInt("暂无在售记录时的查询间隔（分钟）", ref minutes, 10, 720))
        {
            config.EmptyListingCacheMinutes = minutes;
            changed = true;
        }

        UiFormat.DrawSectionHeader("整理建议与提醒", "金额单位为金币。");
        Toggle("高价建议保留（仅适用于「可精简」的材料）", config.EnableHighMarketPromote, x => config.EnableHighMarketPromote = x);
        Amount("最低单价", config.HighMarketPromoteMinUnitPrice, x => config.HighMarketPromoteMinUnitPrice = x);
        ImGui.SameLine(0f, UiTheme.Scaled(18f));
        Amount("或最低估算总值", config.HighMarketPromoteMinTotalValue, x => config.HighMarketPromoteMinTotalValue = x);
        Toggle("为可低价购买的高难度材料标注「市场低价」", config.EnableCheapMarketBadge, x => config.EnableCheapMarketBadge = x);
        Amount("单价上限", config.CheapMarketMaxUnitPrice, x => config.CheapMarketMaxUnitPrice = x);
        Toggle("npc商店售卖或丢弃前提示高市价物品", config.EnableDisposalHighValueWarning, x => config.EnableDisposalHighValueWarning = x);
        Amount("单价下限", config.DisposalWarningMinUnitPrice, x => config.DisposalWarningMinUnitPrice = x);
        ImGui.SameLine(0f, UiTheme.Scaled(18f));
        Amount("且总差价下限（市价减去商店回收价）", config.DisposalWarningMinProfitDiff, x => config.DisposalWarningMinProfitDiff = x);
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
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        var worldName = inventory.CurrentHomeWorldId == 0 ? "未登录" : inventory.CurrentHomeWorldName;
        UiFormat.DrawColoredText(
            UiFormat.ColorTextSoft,
            $"本服：{worldName}  ·  已缓存 {status.CachedItemCount} 种  ·  等待 {status.PendingCount}  ·  查询中 {status.InFlightCount}");
        if (!string.IsNullOrEmpty(status.LastError))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, status.LastError);
        }

        ImGui.Spacing();
        ImGui.BeginDisabled(!config.Enabled || inventory.CurrentSnapshot == null);
        if (ImGui.Button("刷新库存中所有可交易物品的市价") && inventory.CurrentSnapshot is { } snapshot)
        {
            var ids = snapshot.Containers.SelectMany(x => x.Items).Where(x => x.Quantity > 0)
                .Select(x => x.ItemId).Distinct().Where(id => inventory.GetItemMetadata(id).IsMarketable);
            market.RequestFullRefresh(ids, inventory.CurrentHomeWorldId, true);
        }

        ImGui.EndDisabled();
        ImGui.SameLine(0f, UiTheme.Scaled(12f));
        UiFormat.PushDangerButtonStyle();
        if (UiControls.HoldButton("长按清空市价缓存##clearMarketCache", new Vector2(UiTheme.Scaled(164f), 0f), duration: 0.8f, holdTooltip: "按住鼠标左键约 0.8 秒清空本地已缓存的市价数据。"))
        {
            market.CancelBackgroundQueue();
            market.ClearCache();
        }

        UiFormat.PopButtonStyle();
    }
}
