using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace StockMate.Inventory;

public sealed partial class InventoryLifecycleCoordinator
{
    // 仅在所有容器已加载时提交，IPC 和持有查询可复用同一次遍历。
    internal void CommitArmoryAndEquipped(HashSet<uint> itemIds, DateTime nowUtc, bool forceTimestampUpdate = false)
    {
        if (this.currentSnapshot is not { } snapshot)
        {
            return;
        }

        this.ArmoryRefreshRequested = false;
        if (!forceTimestampUpdate && snapshot.ArmoryScannedAtUtc != default
            && snapshot.ArmoryScannedAtUtc >= this.SessionStartedAtUtc
            && itemIds.SetEquals(snapshot.ArmoryAndEquippedItemIds))
        {
            return;
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        var sortedIds = new List<uint>(itemIds);
        sortedIds.Sort();
        snapshot.ArmoryAndEquippedItemIds = sortedIds;
        snapshot.ArmoryScannedAtUtc = effectiveNow;
        snapshot.UpdatedAtUtc = effectiveNow;
        this.MarkDirty(effectiveNow);
    }

    /// <summary>
    /// 更新雇员装备栏快照：实时已加载时允许合法清空；回退模式下读到空集合时保留非空历史记录。
    /// </summary>
    public bool UpdateRetainerEquippedIfNeeded(
        string retainerKey,
        string retainerName,
        RetainerEquippedCapture capture,
        DateTime nowUtc)
    {
        if (this.currentSnapshot is null || string.IsNullOrWhiteSpace(retainerKey))
        {
            return false;
        }

        var hasExisting = this.currentSnapshot.RetainerEquippedByKey.TryGetValue(retainerKey, out var existing);
        if (!capture.IsLoaded && capture.ItemIds.Count == 0 && hasExisting && existing!.ItemIds.Count > 0)
        {
            return false;
        }

        var effectiveNow = this.EnsureSessionTimestamp(nowUtc);
        var normalizedIds = NormalizeSortedDistinctIds(capture.ItemIds);
        var needsUpdate = !hasExisting
            || existing!.ScannedAtUtc < this.SessionStartedAtUtc
            || !string.Equals(existing.RetainerName, retainerName, StringComparison.Ordinal)
            || !CollectionsMarshal.AsSpan(existing.ItemIds).SequenceEqual(CollectionsMarshal.AsSpan(normalizedIds));

        if (!needsUpdate)
        {
            return false;
        }

        this.currentSnapshot.RetainerEquippedByKey[retainerKey] = new RetainerEquippedSnapshot
        {
            RetainerName = retainerName,
            ScannedAtUtc = effectiveNow,
            ItemIds = normalizedIds,
        };
        return true;
    }

    private static List<uint> NormalizeSortedDistinctIds(List<uint> source)
    {
        var alreadyNormalized = true;
        uint previous = 0;
        for (var i = 0; i < source.Count; i++)
        {
            var id = source[i];
            if (id == 0 || (i > 0 && id <= previous))
            {
                alreadyNormalized = false;
                break;
            }

            previous = id;
        }

        if (alreadyNormalized)
        {
            return source;
        }

        var unique = new HashSet<uint>(source.Count);
        var result = new List<uint>(source.Count);
        for (var i = 0; i < source.Count; i++)
        {
            var id = source[i];
            if (id != 0 && unique.Add(id))
            {
                result.Add(id);
            }
        }

        result.Sort();
        return result;
    }
}
