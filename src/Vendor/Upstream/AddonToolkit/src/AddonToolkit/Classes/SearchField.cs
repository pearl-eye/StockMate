namespace AddonToolkit.Classes;

/// <summary>
///     描述搜索候选项的单个可检索文本字段及其匹配权重。
/// </summary>
public readonly record struct SearchField
(
    string Text,
    int    Weight       = 1000,
    int    PinyinWeight = 0
);
