using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述数值输入框的底板、焦点框、光标、增减按钮与文字角色规格。</summary>
public sealed record NumericInputStyleSpec
(
    NineGridSpec Background,
    NineGridSpec FocusBorder,
    TextureSlice Cursor,
    TextureSlice AddButton,
    TextureSlice SubtractButton,
    UITextRole   ValueRole,
    uint         FocusColorID
);
