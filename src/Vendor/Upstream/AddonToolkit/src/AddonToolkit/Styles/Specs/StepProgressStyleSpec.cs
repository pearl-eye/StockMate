using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述步骤向导条目的指示图标、激活背景、条目高度与双态文字角色规格。</summary>
public sealed record StepProgressStyleSpec
(
    TextureSlice Indicator,
    NineGridSpec ActiveBackground,
    float        ItemHeight,
    Vector2      IndicatorSize,
    UITextRole   LabelRole,
    UITextRole   ActiveLabelRole
);
