namespace StockMate.Rules;

/// <summary>
/// 来源类型在规则策略中的档位。
/// </summary>
public enum RuleTier
{
    /// <summary>
    /// 已启用的常规低难度来源分组：按获取难度数值参与最低分判定（权重为 0 时停用），用于默认排序与历史配置兼容。
    /// </summary>
    LowShortcut = 0,

    /// <summary>
    /// 已启用的常规高难度来源分组：按获取难度数值参与最低分判定（权重为 0 时停用），用于默认排序与历史配置兼容。
    /// </summary>
    HighWeighted = 1,

    /// <summary>
    /// 待启用来源：从早期版本升级且存在自定义策略时，新增来源先处于此状态，暂不参与判定；修改其难度数值或点击按默认规则启用后生效。
    /// </summary>
    Unconfigured = 2,
}
