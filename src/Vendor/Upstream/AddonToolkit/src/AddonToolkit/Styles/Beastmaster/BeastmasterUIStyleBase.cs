using System.Numerics;
using AddonToolkit.Styles.Specs;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Styles.Beastmaster;

/// <summary>驯兽师（XBM）界面风格基类，统一提供暖色描边文字色板，交互控件沿用标准皮肤。</summary>
public abstract class BeastmasterUIStyleBase : UIStyle
{
    /// <inheritdoc />
    public override bool UseThemeColor => false;

    public override Vector3 CircleIconAddColor => new(32.0f, 16.0f, 0.0f);

    public override TextStyleSpec GetTextStyle(UITextRole role) =>
        role switch
        {
            UITextRole.Title     => XBM_TITLE_TEXT,
            UITextRole.Subtitle  => XBM_SUBTITLE_TEXT,
            UITextRole.Heading   => XBM_HEADING_TEXT,
            UITextRole.Body      => XBM_BODY_TEXT,
            UITextRole.Secondary => XBM_SECONDARY_TEXT,
            UITextRole.Accent    => XBM_ACCENT_TEXT,
            _                    => base.GetTextStyle(role)
        };

    #region 常量

    private static readonly TextStyleSpec XBM_TITLE_TEXT = new
    (
        FontType.TrumpGothic,
        23,
        24,
        29,
        20,
        TextFlags.Ellipsis
    );

    private static readonly TextStyleSpec XBM_SUBTITLE_TEXT = new
    (
        FontType.Axis,
        12,
        20,
        54,
        20,
        TextFlags.Ellipsis | TextFlags.Edge
    );

    private static readonly TextStyleSpec XBM_HEADING_TEXT = new
    (
        FontType.Axis,
        14,
        22,
        29,
        20,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec XBM_BODY_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        30,
        20,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec XBM_SECONDARY_TEXT = new
    (
        FontType.Axis,
        12,
        18,
        54,
        20,
        TextFlags.Edge
    );

    private static readonly TextStyleSpec XBM_ACCENT_TEXT = new
    (
        FontType.Axis,
        14,
        20,
        50,
        37,
        TextFlags.Edge
    );

    #endregion
}
