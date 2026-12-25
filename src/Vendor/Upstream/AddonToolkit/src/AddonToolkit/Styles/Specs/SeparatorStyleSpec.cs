using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述水平、虚线、标题或垂直分隔线的视觉规格。</summary>
public sealed record SeparatorStyleSpec
(
    NineGridSpec? NineGrid,
    TextureSlice? TileTexture,
    float         DefaultThickness,
    bool          RotateVertical = false
)
{
    /// <summary>构造基于九宫格拉伸的分隔线规格。</summary>
    public static SeparatorStyleSpec FromNineGrid
    (
        NineGridSpec nineGrid,
        float        defaultThickness,
        bool         rotateVertical = false
    ) =>
        new(nineGrid, null, defaultThickness, rotateVertical);

    /// <summary>构造基于平铺贴图的分隔线规格。</summary>
    public static SeparatorStyleSpec FromTile
    (
        TextureSlice tileTexture,
        float        defaultThickness
    ) =>
        new(null, tileTexture, defaultThickness);
}
