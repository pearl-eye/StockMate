namespace AddonToolkit.MapOverlay;

/// <summary>
///     地图覆盖节点随地图缩放的行为模式。
/// </summary>
public enum MapMarkerScaleMode
{
    /// <summary>
    ///     保持固定屏幕像素尺寸，不随地图缩放倍率改变大小。
    /// </summary>
    FixedScreenSize,

    /// <summary>
    ///     随地图缩放倍率等比缩放，适用于区域范围或覆盖图形。
    /// </summary>
    ScaleWithMap
}
