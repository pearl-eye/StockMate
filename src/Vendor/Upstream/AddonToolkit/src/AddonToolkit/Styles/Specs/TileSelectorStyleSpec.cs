using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述图块网格选择器的常态框、选中框、默认图块尺寸与间距规格。</summary>
public sealed record TileSelectorStyleSpec
(
    TextureSlice NormalFrame,
    TextureSlice SelectedFrame,
    Vector2      DefaultTileSize,
    float        TileGap
);
