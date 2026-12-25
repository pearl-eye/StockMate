using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述按钮的背景九宫格、默认尺寸、内容内边距、前景偏移、文字语义角色与可选悬停叠层九宫格。</summary>
public sealed record ButtonStyleSpec
(
    NineGridSpec  Background,
    Vector2       DefaultSize,
    Vector2       ContentPadding,
    Vector2       ForegroundOffset,
    UITextRole    TextRole,
    NineGridSpec? HoverBackground = null
);
