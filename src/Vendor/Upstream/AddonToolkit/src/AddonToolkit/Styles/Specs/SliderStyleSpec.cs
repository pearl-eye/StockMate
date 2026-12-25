using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述水平滑动条轨道、填充条、滑块切片与数值文字角色的视觉规格。</summary>
public sealed record SliderStyleSpec
(
    NineGridSpec Track,
    NineGridSpec Fill,
    TextureSlice Handle,
    Vector2      HandleSize,
    float        FillHeight,
    float        FillOffsetY,
    UITextRole   ValueRole = UITextRole.Body
);
