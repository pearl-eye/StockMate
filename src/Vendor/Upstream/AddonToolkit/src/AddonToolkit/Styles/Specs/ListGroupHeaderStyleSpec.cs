using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述列表分组标题条的背景、默认高度、内边距与文字角色规格。</summary>
public sealed record ListGroupHeaderStyleSpec
(
    NineGridSpec Background,
    float        DefaultHeight,
    LayoutEdges  Padding,
    UITextRole   LabelRole
);
