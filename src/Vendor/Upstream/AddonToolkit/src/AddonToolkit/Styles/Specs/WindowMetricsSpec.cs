using System.Numerics;

namespace AddonToolkit.Styles.Specs;

/// <summary>描述风格窗口的外框边距、最小尺寸、标题栏与按钮槽位度量。</summary>
public readonly record struct WindowMetricsSpec
(
    Vector4 ContentInsets,
    Vector2 MinimumSize,
    float   HeaderHeight,
    Vector2 HeaderPosition,
    float   DragHeight,
    Vector2 TitlePosition,
    float   SubtitleOffsetY,
    Vector2 CloseButtonOffset,
    Vector2 ConfigButtonOffset,
    Vector2 HelpButtonOffset,
    float   HeaderSeparatorOffsetY,
    float   HeaderSeparatorRightInset
);
