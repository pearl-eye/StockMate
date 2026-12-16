namespace StockMate.Inventory;

/// <summary>
/// 仅驻留内存的雇员扫描目标，用于在自动扫描状态机中精确校验当前打开的雇员。
/// 原始 RetainerId 不写入磁盘也不输出到日志。
/// </summary>
internal sealed record AutoScanRetainerTarget(
    int SortOrder,
    ulong RetainerId,
    string RetainerKey,
    string Name,
    bool IsAvailable,
    int ExpectedItemCount);
