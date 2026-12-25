using System.Numerics;

namespace AddonToolkit.MapOverlay;

/// <summary>
///     点击大地图空白区域时分发的事件参数。
/// </summary>
/// <param name="MapID">当前大地图显示的地图 ID。</param>
/// <param name="TerritoryID">当前大地图显示的区域 ID。</param>
/// <param name="WorldPosition">点击位置对应的世界 XZ 平面坐标。</param>
/// <param name="TexturePosition">点击位置对应的 2048×2048 地图纹理像素坐标。</param>
/// <param name="MapCoordinates">点击位置对应的游戏内界面地图坐标（1.0~42.0 区间）。</param>
/// <param name="IsRightClick">是否为鼠标右键点击。</param>
/// <param name="IsControlPressed">点击时是否按住了 Ctrl 键。</param>
public readonly record struct MapClickEventArgs
(
    uint    MapID,
    uint    TerritoryID,
    Vector2 WorldPosition,
    Vector2 TexturePosition,
    Vector2 MapCoordinates,
    bool    IsRightClick,
    bool    IsControlPressed
);
