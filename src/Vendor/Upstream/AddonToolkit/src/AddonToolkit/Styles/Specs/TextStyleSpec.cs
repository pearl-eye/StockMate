using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述某类语义文字的字体、字号、行距、配色与绘制标记。</summary>
public readonly record struct TextStyleSpec
(
    FontType  FontType,
    byte      FontSize,
    uint      LineSpacing,
    uint      TextColorID,
    uint?     TextOutlineColorID,
    TextFlags TextFlags      = 0,
    bool      UseThemeEmboss = false
);
