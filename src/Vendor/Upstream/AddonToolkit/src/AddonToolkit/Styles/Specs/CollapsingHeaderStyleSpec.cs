using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述可折叠标题条背景、展开收起箭头及文字角色的视觉规格。</summary>
public sealed record CollapsingHeaderStyleSpec
(
    NineGridSpec Background,
    TextureSlice CollapsedArrow,
    TextureSlice ExpandedArrow,
    float        DefaultHeight,
    UITextRole   LabelRole
);
