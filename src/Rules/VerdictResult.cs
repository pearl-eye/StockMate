using System.Collections.Generic;

namespace StockMate.Rules;

/// <summary>
/// 一次判定的结果与依据。
/// </summary>
public sealed record VerdictResult(
    RuleVerdict Verdict,
    double? DifficultyScore,
    IReadOnlyList<AcquisitionSourceType> LowShortcutHits,
    IReadOnlyList<AcquisitionSourceType> HighWeightedHits,
    IReadOnlyList<AcquisitionSourceType> EasiestHighSources);
