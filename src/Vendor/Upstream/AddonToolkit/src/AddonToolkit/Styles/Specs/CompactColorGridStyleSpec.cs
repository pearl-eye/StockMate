using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述紧凑调色板网格的常态框、选中框、色块尺寸与间距规格。</summary>
public sealed record CompactColorGridStyleSpec
(
    TextureSlice NormalFrame,
    TextureSlice SelectedFrame,
    Vector2      SwatchSize,
    float        Gap
);
