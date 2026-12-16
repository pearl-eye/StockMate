namespace StockMate.Rules;

/// <summary>
/// 单个来源类型的可配置规则。
/// </summary>
public sealed class SourceRule
{
    public AcquisitionSourceType Type { get; set; }

    public RuleTier Tier { get; set; }

    /// <summary>
    /// 高难度加权权重；低难度捷径档位下该值仅保留，不参与判定。
    /// 0 表示该高难度来源不参与判定。
    /// </summary>
    public double Weight { get; set; } = RulePolicy.DefaultWeight;

    internal SourceRule Clone() => new()
    {
        Type = this.Type,
        Tier = this.Tier,
        Weight = this.Weight,
    };
}
