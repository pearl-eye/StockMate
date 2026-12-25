using System.Numerics;
using AddonToolkit.Classes;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述窗口关闭按钮的尺寸、静态装饰底座、动态关闭图标切片及碰撞区域。</summary>
public sealed record CloseButtonStyleSpec
(
    Vector2       Size,
    TextureSlice  Glyph,
    Vector2       GlyphPosition,
    TextureSlice? BaseDecoration    = null,
    Vector2       CollisionPosition = default,
    Vector2?      CollisionSize     = null
);
