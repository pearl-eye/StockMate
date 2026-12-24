using System;

namespace StockMate.Inventory;

/// <summary>
/// 雇员列表与自动扫描展示用的单个雇员信息，不包含原始 RetainerId。
/// </summary>
public sealed record RetainerScanInfo(
    int SortOrder,
    string RetainerKey,
    string Name,
    bool IsAvailable,
    bool IsActive,
    bool IsScannedThisSession,
    DateTime? LastScannedAtUtc,
    int CachedItemCount,
    string Comment = "");
