namespace StockMate.Rules;

/// <summary>
/// 单个来源类型的可配置规则。
/// </summary>
public sealed class SourceRule
{
    public AcquisitionSourceType Type { get; set; }

    public RuleTier Tier { get; set; }

    /// <summary>
    /// 来源的获取难度数值；设置为 0 时停用该来源，不参与判定。
    /// </summary>
    public double Weight { get; set; } = RulePolicy.DefaultWeight;

    internal SourceRule Clone() => new()
    {
        Type = this.Type,
        Tier = this.Tier,
        Weight = this.Weight,
    };
}
