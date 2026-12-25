using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述文本输入框的底板、焦点框、光标、候选列表及文字角色规格。</summary>
public sealed record TextInputStyleSpec
(
    NineGridSpec Background,
    NineGridSpec FocusBorder,
    TextureSlice Cursor,
    NineGridSpec SelectionListBackground,
    UITextRole   TextRole,
    UITextRole   PlaceholderRole,
    uint         FocusColorID
);
