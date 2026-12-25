namespace StockMate.Rules;

/// <summary>
/// 单个来源类型的可配置规则。
/// </summary>
public sealed class SourceRule
{
    public AcquisitionSourceType Type { get; set; }

    public RuleTier Tier { get; set; }

    /// <summary>
    /// 来源的获取难度。设置为零时忽略该权重。
    /// </summary>
    public double Weight { get; set; } = RulePolicy.DefaultWeight;

    internal SourceRule Clone() => new()
    {
        Type = this.Type,
        Tier = this.Tier,
        Weight = this.Weight,
    };
}
