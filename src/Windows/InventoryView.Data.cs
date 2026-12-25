using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;

namespace StockMate.Windows;

internal sealed partial class InventoryView
{
    private readonly HashSet<uint> visibleIds = [];
    private readonly HashSet<uint> requestedIds = [];
    private long nextVisibleCheck;
    private uint requestedWorld;
    private int requestedRevision = -1;

    private void DrawMarketActions(IReadOnlyList<InventoryRowViewModel> rows)
    {
        if (!this.plugin.Configuration.Market.Enabled)
        {
            return;
        }

        if (ImGui.SmallButton("刷新当前筛选市价"))
        {
            this.plugin.Market.RequestFullRefresh(rows.Where(r => r.IsMarketable).Select(r => r.ItemId).Distinct(),
                this.plugin.Inventory.CurrentHomeWorldId, true);
        }

        var status = this.plugin.Market.GetStatus();
        var count = status.PendingCount + status.InFlightCount;
        ImGui.SameLine();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, status.IsCircuitOpen || status.IsRateLimited
            ? $"市价查询暂停，等待 {count} 项" : count > 0 ? $"市价查询中，剩余 {count} 项"
            : $"高价升档 {this.model.PromotedByMarketCount} 项    市场廉价 {this.model.CheapMarketCount} 项");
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
