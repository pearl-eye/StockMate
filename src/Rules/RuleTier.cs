namespace StockMate.Rules;

/// <summary>
/// 来源类型在规则策略中的档位。
/// </summary>
public enum RuleTier
{
    /// <summary>
    /// 命中即判为低难度，忽略其他来源与权重。
    /// </summary>
    LowShortcut = 0,

    /// <summary>
    /// 参与高难度加权；权重为 0 时不参与判定。
    /// </summary>
    HighWeighted = 1,

    /// <summary>
    /// 待配置新来源：当老用户自定义过旧版本策略时，新引入的来源类型先进入此状态，
    /// 不静默改写旧策略；由用户拖入档位或一键启用后生效。
    /// </summary>
    Unconfigured = 2,
}
