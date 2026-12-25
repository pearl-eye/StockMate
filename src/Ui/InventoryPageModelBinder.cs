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

        if (model.IsSourceCacheFresh(charKey, snapRev, policyRev, overrideRev, knowledgeRev, autoProtectSpecialWeapons))
        {
            return true;
        }

        var scopeContainers = snapshot.Containers
            .Where(container => container.Scope == model.Scope)
            .OrderBy(static container => container.RetainerOrder ?? int.MaxValue)
            .ThenBy(static container => container.RetainerName ?? string.Empty, StringComparer.CurrentCulture)
            .ThenBy(static container => container.Page)
            .ToList();

        var allRows = BuildRows(model.Scope, scopeContainers, plugin, out var totalStacks, out var totalQuantity);
        var freshContainers = scopeContainers.Count(c => c.LastScannedAtUtc >= inventory.SessionStartedAtUtc);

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
            autoProtectSpecialWeapons);
        return true;
    }

    private static List<InventoryRowViewModel> BuildRows(
        InventoryScope scope,
        IReadOnlyList<ContainerSnapshot> containers,
        Plugin plugin,
        out int totalStacks,
        out int totalQuantity)
    {
        var inventory = plugin.Inventory;
        totalStacks = 0;
        totalQuantity = 0;

        Dictionary<string, (int SortOrder, string Name)>? liveRetainerMap = null;
        if (scope == InventoryScope.Retainer)
        {
            liveRetainerMap = inventory.GetRetainers()
                .ToDictionary(
                    static r => r.RetainerKey,
                    static r => (r.SortOrder, r.Name),
                    StringComparer.Ordinal);
        }

        var auditReport = inventory.GetStackFragmentationReport();
        var map = new Dictionary<string, InventoryRowViewModel>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            var containerFresh = container.LastScannedAtUtc >= inventory.SessionStartedAtUtc;
            var retainerKey = container.RetainerKey;
            var retainerName = container.RetainerName ?? retainerKey ?? "未知雇员";
            var retainerOrder = container.RetainerOrder ?? int.MaxValue;

            if (liveRetainerMap is not null
                && !string.IsNullOrEmpty(retainerKey)
                && liveRetainerMap.TryGetValue(retainerKey, out var liveInfo))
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

                var key = InventoryRowViewModel.BuildSelectionKey(scope, retainerKey, stack.ItemId, stack.IsHq);
                if (!map.TryGetValue(key, out var row))
                {
                    var meta = inventory.GetItemMetadata(stack.ItemId);
                    var displayName = InventoryKeys.ResolveItemDisplayName(stack.ItemId, meta.Name, stack.ItemName);
                    var profile = plugin.Knowledge.GetProfile(stack.ItemId);
                    var evaluation = plugin.Knowledge.EvaluateItem(stack.ItemId, plugin.Policy);
                    var manualEntry = plugin.ManualOverrides.Get(stack.ItemId);
                    var specialLocations = profile.IsSpecialWeapon
                        ? plugin.SpecialWeapons.GetOwnershipLocations(stack.ItemId)
                        : null;
                    var applied = ManualOverrideEvaluator.Apply(
                        evaluation,
                        profile,
                        manualEntry,
                        displayName,
                        plugin.Configuration.AutoProtectSpecialWeapons,
                        specialLocations);

                    row = new InventoryRowViewModel
                    {
                        SelectionKey = key,
                        Scope = scope,
                        RetainerKey = retainerKey,
                        RetainerName = retainerName,
                        RetainerOrder = retainerOrder,
                        ItemId = stack.ItemId,
                        ItemName = displayName,
                        IconId = meta.IconId,
                        IsHq = stack.IsHq,
                        NpcSellPrice = meta.NpcSellPrice,
                        IsIndisposable = meta.IsIndisposable,
                        LastScannedAtUtc = container.LastScannedAtUtc,
                        IsFreshThisSession = containerFresh,
                        IsMaterialInScope = profile.IsMaterialInScope,
                        IsCraftable = profile.IsCraftable,
                        IsUnobtainable = profile.IsUnobtainable,
                        IsSpecialWeapon = profile.IsSpecialWeapon,
                        IsAutoProtectedBySpecialWeapon = applied.IsAutoProtectedBySpecialWeapon,
                        SpecialWeaponClassificationText = profile.SpecialWeapon?.FormatFullClassification(),
                        IsProtected = applied.IsProtected,
                        ManualVerdict = applied.ManualVerdict,
                        ManualNote = applied.ManualNote,
                        ResolvedViaSubRecipe = evaluation.ResolvedViaSubRecipe,
                        ExclusionReason = profile.ExclusionReason,
                        Evidences = profile.Evidences,
                        Verdict = applied.EffectiveVerdict,
                        CompactVerdictLabel = applied.CompactVerdictLabel,
                        SourceSummary = applied.DetailedTooltip,
                        Usage = profile.Usage,
                        UsageTooltip = profile.Usage.FormatUsageTooltip(),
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

                row.IsFreshThisSession |= containerFresh;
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
                    stack.Quantity));
            }
        }

        return map.Values.ToList();
    }
}
