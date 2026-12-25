using System.Collections.Generic;
using System.Globalization;

namespace StockMate.Rules;

/// <summary>
/// 一次判定的结果与依据。
/// </summary>
public sealed record VerdictResult(
    RuleVerdict Verdict,
    double? DifficultyScore,
    IReadOnlyList<AcquisitionSourceType> LowShortcutHits,
    IReadOnlyList<AcquisitionSourceType> HighWeightedHits,
    IReadOnlyList<AcquisitionSourceType> EasiestHighSources,
    bool IsExpensiveNpcPurchase = false)
{
    public IReadOnlyList<AcquisitionSourceType> EasiestSources => this.EasiestHighSources;

    public string FormatBaseLabel() => this.FormatBaseLabel(false);

    public string FormatBaseLabel(bool compact)
    {
        var label = this.Verdict switch
        {
            RuleVerdict.LowDifficulty => "可精简",
            RuleVerdict.HighDifficulty => "建议保留",
            RuleVerdict.PriorityKeep => "优先保留",
            _ => "待确认",
        };
        if (this.Verdict == RuleVerdict.PendingReview
            || this.DifficultyScore is not double score
            || !double.IsFinite(score)
            || score <= 0d
            || score >= double.MaxValue)
        {
            return label;
        }

        var value = score.ToString("0.##", CultureInfo.InvariantCulture);
        return compact ? $"{label} {value}" : $"{label}（难度 {value}）";
    }
}
