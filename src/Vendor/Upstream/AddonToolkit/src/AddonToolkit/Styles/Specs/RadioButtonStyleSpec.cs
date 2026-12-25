using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述单选框标准模式与页签模式的视觉规格。</summary>
public sealed record RadioButtonStyleSpec
(
    TextureSlice StandardUnselected,
    TextureSlice StandardSelected,
    NineGridSpec TabUnselected,
    NineGridSpec TabSelected,
    Vector2      TabPreferredSize,
    UITextRole   StandardLabelRole,
    UITextRole   TabLabelRole,
    Vector2?     StandardIconSize = null
);
