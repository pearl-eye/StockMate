using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述下拉框触发器、箭头、弹出层背景与文字角色规格。</summary>
public sealed record DropDownStyleSpec
(
    NineGridSpec Background,
    TextureSlice Arrow,
    NineGridSpec PopupBackground,
    float        DefaultHeight,
    UITextRole   LabelRole
);
