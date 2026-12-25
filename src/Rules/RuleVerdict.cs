namespace StockMate.Rules;

/// <summary>
/// 单个物品的获取难度结论。
/// </summary>
public enum RuleVerdict
{
    LowDifficulty = 0,
    HighDifficulty = 1,
    PendingReview = 2,
    PriorityKeep = 3,
}
