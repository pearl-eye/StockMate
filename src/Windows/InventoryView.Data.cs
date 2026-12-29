using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Presentation;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private readonly HashSet<uint> visibleIds = [];
    private readonly HashSet<uint> requestedIds = [];
    private long nextVisibleCheck;
    private uint requestedWorld;
    private int requestedRevision = -1;

    private void DrawMarketActions()
    {
        if (!this.plugin.Configuration.Market.Enabled)
        {
            return;
        }

        if (ImGui.SmallButton("刷新全部库存市价"u8))
        {
            var inventory = this.plugin.Inventory;
            var snapshot = inventory.CurrentSnapshot;
            var liveContext = inventory.GetLiveContext();
            var snapshotItems = snapshot is null
                ? Enumerable.Empty<(uint ItemId, int Quantity)>()
                : snapshot.Containers
                    .Where(c => InventoryValidityEvaluator.CanIncludeInActiveStock(
                        InventoryValidityEvaluator.EvaluateAvailability(c.Scope, c.RetainerKey, liveContext)))
                    .SelectMany(static c => c.Items)
                    .Select(static item => (item.ItemId, item.Quantity));
            var fallbackItems = this.model.AllRows.Select(static r => (r.ItemId, r.IsMarketable));
            var ids = InventoryUiHelpers.CollectDistinctMarketableIds(
                snapshotItems,
                fallbackItems,
                hasSnapshot: snapshot is not null,
                id => inventory.GetItemMetadata(id).IsMarketable);
            this.plugin.Market.RequestFullRefresh(ids, inventory.CurrentHomeWorldId, true);
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("从 Universalis 查询当前角色背包、雇员仓库和陆行鸟鞍囊中所有可交易物品的市价。");
        }

        var status = this.plugin.Market.GetStatus();
        var count = status.PendingCount + status.InFlightCount;
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, status.IsCircuitOpen || status.IsRateLimited
            ? $"市价查询暂停，等待 {count} 项" : count > 0 ? $"市价查询中，剩余 {count} 项"
            : $"高价建议保留 {this.model.PromotedByMarketCount} 项 · 市场低价 {this.model.CheapMarketCount} 项");
    }

    private void RequestSelected()
    {
        var config = this.plugin.Configuration.Market;
        if (config.Enabled && config.AutoFetchVisibleItems)
        {
            this.plugin.Market.RequestImmediatePrices(this.model.GetSelectionSummary().Rows
                .Where(r => r.IsMarketable).Select(r => r.ItemId).Distinct(), this.plugin.Inventory.CurrentHomeWorldId);
        }
    }

    private void OpenConfirmation(DisposalActionKind action)
    {
        this.RequestSelected();
        this.confirmModal.Open(this.scope, action, this.model.GetSelectionSummary().Rows,
            () => this.model.ClearSelection(), () => this.model.GetSelectionSummary().Rows,
            this.model.UnselectDisposalHighValueWarningItems);
    }

    private void RequestVisible()
    {
        var market = this.plugin.Market;
        var world = this.plugin.Inventory.CurrentHomeWorldId;
        var now = Environment.TickCount64;
        var changed = this.requestedWorld != world || !this.requestedIds.SetEquals(this.visibleIds);
        if (!changed && this.requestedRevision == market.CacheRevision && now < this.nextVisibleCheck)
        {
            return;
        }

        this.nextVisibleCheck = now + 2000;
        this.requestedWorld = world;
        this.requestedRevision = market.CacheRevision;
        this.requestedIds.Clear();
        this.requestedIds.UnionWith(this.visibleIds);
        var config = this.plugin.Configuration.Market;
        var utc = DateTimeOffset.UtcNow;
        foreach (var id in this.visibleIds)
        {
            if (!market.TryGetPrice(id, world, out var price) || price == null
                || price.QueriedWorldId.GetValueOrDefault() != world || price.IsExpired(utc, config))
            {
                market.RequestVisiblePrices(this.visibleIds, world);
                break;
            }
        }
    }
}
