using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;
using StockMate.Market;
using StockMate.Presentation;
using StockMate.Ui;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private const long VisibleScrollSettleMs = 150;

    private readonly HashSet<uint> visibleIds = [];
    private readonly HashSet<uint> pendingVisibleIds = [];
    private readonly HashSet<uint> requestedIds = [];
    private long visibleChangedAtTick;
    private long nextVisibleCheck;
    private uint requestedWorld;
    private int requestedRevision = -1;
    private bool hasPendingVisibleChange;

    public void OnDeactivated()
    {
        this.transferDialog = null;
        this.followingTransfer = false;
        this.visibleIds.Clear();
        this.pendingVisibleIds.Clear();
        this.requestedIds.Clear();
        this.hasPendingVisibleChange = false;
        this.nextVisibleCheck = 0;
        this.requestedRevision = -1;
    }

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
        if (this.model.TransferOnly)
        {
            return;
        }

        this.RequestSelected();
        this.confirmModal.Open(
            this.scope,
            action,
            this.model.GetSelectionSummary().Rows,
            () => this.model.ClearSelection(),
            () =>
            {
                InventoryPageModelBinder.EnsureSynced(this.model, this.plugin);
                return this.model.GetSelectionSummary().Rows;
            },
            this.model.UnselectDisposalHighValueWarningItems,
            () => !this.model.TransferOnly);
    }

    private void RequestVisible()
    {
        var market = this.plugin.Market;
        var world = this.plugin.Inventory.CurrentHomeWorldId;
        var now = Environment.TickCount64;
        if (this.visibleIds.Count == 0)
        {
            if (this.requestedIds.Count > 0 || this.hasPendingVisibleChange)
            {
                this.requestedIds.Clear();
                this.pendingVisibleIds.Clear();
                this.hasPendingVisibleChange = false;
                market.CancelVisibleQueue();
            }

            return;
        }

        var worldChanged = this.requestedWorld != world;
        var itemsChanged = worldChanged || !this.requestedIds.SetEquals(this.visibleIds);
        if (itemsChanged)
        {
            if (!worldChanged && this.requestedIds.Count > 0)
            {
                if (!this.hasPendingVisibleChange || !this.pendingVisibleIds.SetEquals(this.visibleIds))
                {
                    this.pendingVisibleIds.Clear();
                    this.pendingVisibleIds.UnionWith(this.visibleIds);
                    this.visibleChangedAtTick = now;
                    this.hasPendingVisibleChange = true;
                    return;
                }

                if (now - this.visibleChangedAtTick < VisibleScrollSettleMs)
                {
                    return;
                }
            }

            this.hasPendingVisibleChange = false;
            this.pendingVisibleIds.Clear();
        }
        else
        {
            this.hasPendingVisibleChange = false;
            if (this.requestedRevision == market.CacheRevision && now < this.nextVisibleCheck)
            {
                return;
            }
        }

        this.nextVisibleCheck = now + 2000;
        this.requestedWorld = world;
        this.requestedRevision = market.CacheRevision;
        this.requestedIds.Clear();
        this.requestedIds.UnionWith(this.visibleIds);

        var config = this.plugin.Configuration.Market;
        var normalizedWorld = MarketWorldCatalog.Normalize(world);
        var utc = DateTimeOffset.UtcNow;
        var needsFetch = false;
        foreach (var id in this.visibleIds)
        {
            if (!market.TryGetPrice(id, world, out var price) || price == null
                || price.QueriedWorldId != normalizedWorld || price.IsExpired(utc, config))
            {
                needsFetch = true;
                break;
            }
        }

        if (needsFetch)
        {
            market.RequestVisiblePrices(this.visibleIds, world);
        }
        else
        {
            market.CancelVisibleQueue();
        }
    }
}
