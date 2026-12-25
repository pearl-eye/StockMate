using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述通用进度条的外框、填充条切片、默认高度与内边距规格。</summary>
public sealed record ProgressBarStyleSpec
(
    NineGridSpec Frame,
    TextureSlice Fill,
    float        DefaultHeight,
    Vector2      FillPadding
);
