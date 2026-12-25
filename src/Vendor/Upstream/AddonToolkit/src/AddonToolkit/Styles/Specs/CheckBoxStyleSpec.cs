using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述复选框的底框、勾选图标切片、框体尺寸与标签文字角色。</summary>
public readonly record struct CheckBoxStyleSpec
(
    TextureSlice BoxBackground,
    TextureSlice BoxForeground,
    float        BoxSize,
    UITextRole   LabelRole
);
