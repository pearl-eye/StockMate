using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述滚动条滑块及可选上下箭头按钮的视觉规格。</summary>
public sealed record ScrollBarStyleSpec
(
    NineGridSpec  Thumb,
    float         Width,
    TextureSlice? UpArrow   = null,
    TextureSlice? DownArrow = null
);
