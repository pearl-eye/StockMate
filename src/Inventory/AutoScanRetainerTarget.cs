namespace StockMate.Inventory;

/// <summary>
/// 仅驻留内存的雇员目标，供各类雇员自动化状态机校验当前打开的雇员。
/// 原始 RetainerId 不写入磁盘也不输出到日志。
/// </summary>
internal sealed record AutoScanRetainerTarget(
    int SortOrder,
    ulong RetainerId,
    string RetainerKey,
    string Name,
    bool IsAvailable,
    int ExpectedItemCount);
