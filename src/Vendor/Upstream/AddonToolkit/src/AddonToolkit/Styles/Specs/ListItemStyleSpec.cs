using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述列表项悬停与选中背景及文字角色的视觉规格。</summary>
public sealed record ListItemStyleSpec
(
    NineGridSpec HoveredBackground,
    NineGridSpec SelectedBackground,
    float        DefaultHeight,
    UITextRole   LabelRole
);
