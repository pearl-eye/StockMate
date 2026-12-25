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
    IReadOnlyList<AcquisitionSourceType> EasiestHighSources)
{
    public string FormatBaseLabel() => this.Verdict switch
    {
        RuleVerdict.LowDifficulty => "可精简",
        RuleVerdict.HighDifficulty when this.DifficultyScore is double score =>
            $"建议保留（难度 {score.ToString("0.##", CultureInfo.InvariantCulture)}）",
        RuleVerdict.HighDifficulty => "建议保留",
        _ => "待确认",
    };
}
