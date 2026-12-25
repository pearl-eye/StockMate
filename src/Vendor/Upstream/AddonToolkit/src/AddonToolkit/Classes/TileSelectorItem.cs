using Lumina.Text.ReadOnly;

namespace AddonToolkit.Classes;

/// <summary>描述图块网格选择器中的单个图块条目数据。</summary>
public sealed record TileSelectorItem
(
    ReadOnlySeString? Label  = null,
    TextureSlice?     Icon   = null,
    uint?             IconID = null
);
