using StockMate.Market;
using System.Text;
using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Inventory;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.Windows;

namespace StockMate.Ui;

/// <summary>
/// 将 Plugin 实时服务状态同步到纯 C# InventoryPageModel。
/// </summary>
internal static class InventoryPageModelBinder
{
    public static bool EnsureSynced(InventoryPageModel model, Plugin plugin)
    {
        var inventory = plugin.Inventory;
        var snapshot = inventory.CurrentSnapshot;
        if (snapshot is null)
        {
            model.ClearSnapshot();
            return false;
        }

        var charKey = snapshot.CharacterKey;
        var snapRev = inventory.SnapshotRevision;
        var policyRev = plugin.Policy.Revision;
        var overrideRev = plugin.ManualOverrides.Revision;
        var knowledgeRev = plugin.Knowledge.IndexRevision;
        var autoProtectSpecialWeapons = plugin.Configuration.AutoProtectSpecialWeapons;

        var liveContext = inventory.GetLiveContext();
        var liveContextHash = InventoryScanService.ComputeLiveContextSignature(liveContext);

        var config = plugin.Configuration.Market;
        var now = DateTimeOffset.UtcNow;
        var world = config.Enabled ? inventory.CurrentHomeWorldId : 0u;
        var signature = InventoryMarketRefresher.BuildSignature(config, plugin.Market.CacheRevision, world);
        if (model.IsSourceCacheFresh(charKey, snapRev, policyRev, overrideRev, knowledgeRev, autoProtectSpecialWeapons, liveContextHash))
        {
            if (model.MarketSignature != signature || now >= model.MarketExpiresAt)
            {
                InventoryMarketRefresher.RefreshExistingRows(model, plugin.Market, config, world, signature, now);
            }

            return true;
        }

        var scopeContainers = snapshot.Containers
            .Where(container => container.Scope == model.Scope
                && InventoryValidityEvaluator.CanIncludeInInventoryView(
                    InventoryValidityEvaluator.EvaluateAvailability(container.Scope, container.RetainerKey, liveContext)))
            .OrderBy(static container => container.RetainerOrder ?? int.MaxValue)
            .ThenBy(static container => container.RetainerName ?? string.Empty, StringComparer.CurrentCulture)
            .ThenBy(static container => container.Page)
            .ToList();

        var logicalStatuses = InventoryValidityEvaluator.EvaluateAllLogicalContainers(snapshot, liveContext);
        var allRows = BuildRows(model.Scope, scopeContainers, liveContext, logicalStatuses, plugin, out var totalStacks, out var totalQuantity);
        InventoryMarketRefresher.ApplyInitialMarket(allRows, model, plugin.Market, config, world, signature, now);

        var freshContainers = scopeContainers.Count(c =>
            InventoryValidityEvaluator.IsPageFresh(c, inventory.SessionStartedAtUtc)
            && InventoryValidityEvaluator.EvaluateAvailability(c.Scope, c.RetainerKey, liveContext) == InventoryContainerAvailability.Available);

        model.ApplyPreparedSnapshot(
            charKey,
            snapRev,
            policyRev,
            overrideRev,
            knowledgeRev,
            scopeContainers,
            allRows,
            totalStacks,
            totalQuantity,
            freshContainers,
            autoProtectSpecialWeapons,
            liveContextHash,
            inventory.SessionStartedAtUtc);
        return true;
    }

    // 行随规则、白名单和索引版本一同更新。长说明及特殊武器持有位置只在悬停时读取。
    public static string GetSourceSummary(InventoryRowViewModel row, Plugin plugin)
    {
        if (!row.IsKnowledgeReady)
        {
            return row.SourceSummary;
        }

        // 收藏柜和投影台的位置快照可独立刷新，同一份快照复用原有说明。
        var locations = row.IsSpecialWeapon ? plugin.SpecialWeapons.GetOwnershipLocations(row.ItemId) : null;
        if (row.SourceSummary.Length == 0 || !ReferenceEquals(row.SourceSummaryLocations, locations))
        {
            row.SourceSummary = ManualOverrideEvaluator.Apply(
                plugin.Knowledge.EvaluateItem(row.ItemId, plugin.Policy),
                plugin.Knowledge.GetProfile(row.ItemId),
                plugin.ManualOverrides.Get(row.ItemId),
                row.DisplayName,
                plugin.Configuration.AutoProtectSpecialWeapons,
                locations).DetailedTooltip;
            row.SourceSummaryLocations = locations;
        }

        return row.SourceSummary;
    }

    public static string PriceTooltip(InventoryRowViewModel row, Plugin plugin)
    {
        static string Gil(long? value) => value is long amount ? UiFormat.FormatGil(amount) : "—";

        var text = new StringBuilder();
        text.AppendLine($"持有数量  {row.TotalQuantity:N0} 件（{row.QualityLabel}）");
        text.AppendLine($"npc商店售卖单价  {(row.NpcSellPrice > 0 ? Gil(row.NpcSellPrice) : "无法售卖")}");
        if (row.NpcBuyUnitPrice > 0)
        {
            text.AppendLine($"NPC 商店购买单价  {Gil(row.NpcBuyUnitPrice)}{(row.NpcBuyHasGate ? "（需要解锁）" : "")}");
        }

        if (row.EstimatedNpcRebuyTotal.HasValue)
        {
            text.AppendLine($"NPC 商店购买总价  {Gil(row.EstimatedNpcRebuyTotal)}");
        }

        if (!plugin.Configuration.Market.Enabled || !row.IsMarketable || row.Market is not { } market)
        {
            return text.ToString();
        }

        text.AppendLine();
        text.AppendLine($"市场价格  {row.MarketPriceText}");
        if (!market.HasMarketData)
        {
            text.AppendLine("尚未取得报价");
            return text.ToString();
        }

        var server = market.RegionMinWorldId is uint id ? $"（{plugin.Inventory.GetWorldName(id)}）" : "";
        text.AppendLine($"本服最低价  {Gil(market.WorldMinUnitPrice)}");
        text.AppendLine($"国服最低价  {Gil(market.RegionMinUnitPrice)}{server}");
        if (market.UsedFallback)
        {
            text.AppendLine(plugin.Configuration.Market.PrimaryScope == MarketPrimaryScope.HomeWorld
                ? "本服暂无报价，采用国服最低价。" : "国服暂无报价，采用本服最低价。");
        }

        text.AppendLine($"近四天成交均价  {market.AverageSalePrice?.ToString("N2") ?? "—"}    日均销量  {market.DailySaleVelocity?.ToString("N2") ?? "—"}");
        text.AppendLine($"按最低价估算总值  {Gil(market.EstimatedMarketTotal)}");
        text.AppendLine($"预计购回单价  {Gil(market.RebuyUnitPrice)}    总成本  {Gil(market.RebuyTotalCost)}");
        text.AppendLine($"上传时间  {UiFormat.FormatRelativeTime(market.UploadedAtUtc)}    查询时间  {UiFormat.FormatRelativeTime(market.FetchedAtUtc)}{(market.IsPriceStale ? "（已过期）" : "")}");
        if (market.IsPromotedByHighMarketPrice)
        {
            var rule = plugin.Configuration.Market;
            text.AppendLine(market.PrimaryMinUnitPrice >= rule.HighMarketPromoteMinUnitPrice
                ? $"市场单价达到 {Gil(rule.HighMarketPromoteMinUnitPrice)}，建议保留。"
                : $"估算总值达到 {Gil(rule.HighMarketPromoteMinTotalValue)}，建议保留。");
        }

        if (market.IsCheapMarketAlternative)
        {
            text.AppendLine($"市场板可低价购买，单价不超过 {Gil(plugin.Configuration.Market.CheapMarketMaxUnitPrice)}。");
        }

        return text.ToString();
    }

    private static List<InventoryRowViewModel> BuildRows(
        InventoryScope scope,
        IReadOnlyList<ContainerSnapshot> containers,
        InventoryLiveContext liveContext,
        IReadOnlyDictionary<(InventoryScope Scope, string? RetainerKey), LogicalContainerStatus> logicalStatuses,
        Plugin plugin,
        out int totalStacks,
        out int totalQuantity)
    {
        var inventory = plugin.Inventory;
        totalStacks = 0;
        totalQuantity = 0;

        var auditReport = inventory.GetStackFragmentationReport();
        // 本轮全部行采用同一就绪状态。若构建在遍历中完成，下一帧按索引版本重建。
        var knowledgeReady = plugin.Knowledge.IsReady;
        var map = new Dictionary<string, InventoryRowViewModel>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            var retainerKey = container.Scope == InventoryScope.Retainer ? container.RetainerKey : null;
            var logicalStatus = logicalStatuses.TryGetValue((container.Scope, retainerKey), out var foundStatus)
                ? foundStatus
                : InventoryValidityEvaluator.EvaluateLogicalContainerPages(container.Scope, retainerKey, [container], liveContext);
            var containerFresh = InventoryValidityEvaluator.IsPageFresh(container, inventory.SessionStartedAtUtc)
                && logicalStatus.Availability == InventoryContainerAvailability.Available;
            var rowFreshFromLogical = logicalStatus.Freshness == InventoryDataFreshness.Current && containerFresh;

            var retainerName = container.RetainerName ?? retainerKey ?? "未知雇员";
            var retainerOrder = container.RetainerOrder ?? int.MaxValue;

            if (scope == InventoryScope.Retainer
                && !string.IsNullOrEmpty(retainerKey)
                && liveContext.LiveRetainers is not null
                && liveContext.LiveRetainers.TryGetValue(retainerKey, out var liveInfo))
            {
                retainerOrder = liveInfo.SortOrder;
                if (!string.IsNullOrWhiteSpace(liveInfo.Name))
                {
                    retainerName = liveInfo.Name;
                }
            }

            foreach (var stack in container.Items)
            {
                if (stack.Quantity <= 0)
                {
                    continue;
                }

                totalStacks++;
                totalQuantity += stack.Quantity;

                var meta = inventory.GetItemMetadata(stack.ItemId);
                var unconfirmedCollectable = InventoryValidityEvaluator.IsCollectableUncertain(container, stack, meta);
                var key = InventoryRowViewModel.BuildSelectionKey(scope, retainerKey, stack.ItemId, stack.IsHq);
                if (!map.TryGetValue(key, out var row))
                {
                    var displayName = InventoryKeys.ResolveItemDisplayName(stack.ItemId, meta.Name, stack.ItemName);
                    var profile = plugin.Knowledge.GetProfile(stack.ItemId);
                    var evaluation = knowledgeReady ? plugin.Knowledge.EvaluateItem(stack.ItemId, plugin.Policy) : null;
                    var manualEntry = plugin.ManualOverrides.Get(stack.ItemId);
                    var autoProtect = plugin.Configuration.AutoProtectSpecialWeapons;
                    var applied = evaluation is null
                        ? ManualOverrideEvaluator.PendingReview(manualEntry, autoProtect && profile.IsSpecialWeapon)
                        : ManualOverrideEvaluator.Apply(evaluation, profile, manualEntry, displayName, autoProtect, includeTooltip: false);

                    row = new InventoryRowViewModel
                    {
                        SelectionKey = key,
                        Scope = scope,
                        RetainerKey = retainerKey,
                        RetainerName = retainerName,
                        RetainerOrder = retainerOrder,
                        ItemId = stack.ItemId,
                        UiCategoryId = plugin.Knowledge.GetItemUiCategoryId(stack.ItemId),
                        IsKnowledgeReady = knowledgeReady,
                        ItemName = displayName,
                        IconId = meta.IconId,
                        IsHq = stack.IsHq,
                        IsMarketable = meta.IsMarketable,
                        NpcBuyUnitPrice = profile.LowestNpcBuyPrice,
                        NpcBuyHasGate = profile.LowestNpcBuyPriceHasGate,
                        NpcSellPrice = meta.NpcSellPrice,
                        IsIndisposable = meta.IsIndisposable,
                        LastScannedAtUtc = container.LastScannedAtUtc,
                        IsFreshThisSession = rowFreshFromLogical,
                        Freshness = logicalStatus.Freshness,
                        Availability = logicalStatus.Availability,
                        HasUnconfirmedCollectable = unconfirmedCollectable,
                        IsMaterialInScope = profile.IsMaterialInScope,
                        IsCraftable = profile.IsCraftable,
                        IsUnobtainable = profile.IsUnobtainable,
                        IsSpecialWeapon = profile.IsSpecialWeapon,
                        IsAutoProtectedBySpecialWeapon = applied.IsAutoProtectedBySpecialWeapon,
                        SpecialWeaponClassificationText = profile.SpecialWeapon?.FormatFullClassification(),
                        IsProtected = applied.IsProtected,
                        ManualVerdict = applied.ManualVerdict,
                        ManualNote = applied.ManualNote,
                        ResolvedViaSubRecipe = evaluation?.ResolvedViaSubRecipe == true,
                        ExclusionReason = profile.ExclusionReason,
                        Evidences = profile.Evidences,
                        BaseVerdict = applied.EffectiveVerdict,
                        BaseCompactVerdictLabel = applied.CompactVerdictLabel,
                        Verdict = applied.EffectiveVerdict,
                        CompactVerdictLabel = applied.CompactVerdictLabel,
                        SourceSummary = applied.DetailedTooltip,
                        Usage = profile.Usage,
                        MergeGroup = auditReport.FindMergeGroup(stack.ItemId, stack.IsHq),
                        MixedQualityGroup = auditReport.FindMixedQualityGroup(stack.ItemId),
                    };
                    map.Add(key, row);
                }

                row.TotalQuantity += stack.Quantity;
                row.FirstPage = Math.Min(row.FirstPage, container.Page);
                if (container.LastScannedAtUtc > row.LastScannedAtUtc)
                {
                    row.LastScannedAtUtc = container.LastScannedAtUtc;
                }

                // 跨页聚合须所有相关页面及所属逻辑容器全部在本次会话确认后才标记为最新，禁止部分页面刷新把历史数量标为最新。
                row.IsFreshThisSession &= rowFreshFromLogical;
                if (!row.IsFreshThisSession && row.Freshness == InventoryDataFreshness.Current)
                {
                    row.Freshness = InventoryDataFreshness.Partial;
                }

                row.HasUnconfirmedCollectable |= unconfirmedCollectable;
                row.QuantityByPage.TryGetValue(container.Page, out var existingPageQty);
                row.QuantityByPage[container.Page] = existingPageQty + stack.Quantity;
                row.Slots.Add(new InventorySlotRef(
                    scope,
                    retainerKey,
                    retainerName,
                    container.Page,
                    stack.Slot,
                    stack.ItemId,
                    stack.IsHq,
                    stack.Quantity,
                    stack.IsCollectable));
            }
        }

        return map.Values.ToList();
    }
}
