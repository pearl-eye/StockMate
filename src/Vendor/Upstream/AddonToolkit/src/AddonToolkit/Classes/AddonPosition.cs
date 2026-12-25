using System.Numerics;
using AddonToolkit.Enums;

namespace AddonToolkit.Classes;

/// <summary>
///     描述原生界面初始打开时的屏幕坐标与对齐锚点。
/// </summary>
public record AddonPosition
(
    Vector2                Position,
    AddonPositionAlignment Alignment = AddonPositionAlignment.TopLeft
);
