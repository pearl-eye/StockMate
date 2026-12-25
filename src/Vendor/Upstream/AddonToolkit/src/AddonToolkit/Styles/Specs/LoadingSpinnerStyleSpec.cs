using System.Numerics;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述旋转加载指示器的纹理路径、单帧尺寸、帧数与步进节奏规格。</summary>
public sealed record LoadingSpinnerStyleSpec
(
    string  TexturePath,
    Vector2 FrameSize,
    int     FrameCount,
    int     FramesPerStep = 3,
    bool    VerticalStrip = true
);
