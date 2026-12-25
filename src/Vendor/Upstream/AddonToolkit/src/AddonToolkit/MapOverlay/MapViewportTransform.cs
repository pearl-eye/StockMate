using System.Numerics;

namespace AddonToolkit.MapOverlay;

/// <summary>
///     封装大地图视口与世界、纹理及游戏内地图坐标之间的双向投影参数。
/// </summary>
/// <param name="MapID">当前大地图选中的地图 ID。</param>
/// <param name="TerritoryID">当前大地图选中的区域 ID。</param>
/// <param name="SizeFactor">当前地图的缩放系数（即 <c>Map.SizeFactor / 100f</c>）。</param>
/// <param name="MapOffset">当前地图在配置表中的偏移量（<c>OffsetX</c>、<c>OffsetY</c>）。</param>
/// <param name="ViewOffset">当前视口中心在居中纹理空间中的偏移量。</param>
/// <param name="MapScale">大地图当前的视口缩放倍率。</param>
/// <param name="ViewportSize">大地图视口区域的逻辑宽高。</param>
/// <param name="BaseMapLocalOrigin">底图节点在地图组件内的本地起点偏移。</param>
public readonly record struct MapViewportTransform
(
    uint    MapID,
    uint    TerritoryID,
    float   SizeFactor,
    Vector2 MapOffset,
    Vector2 ViewOffset,
    float   MapScale,
    Vector2 ViewportSize,
    Vector2 BaseMapLocalOrigin
)
{
    /// <summary>
    ///     将世界 XZ 坐标转换为以地图中心为原点的纹理空间坐标。
    /// </summary>
    /// <param name="worldPosition">世界 XZ 平面坐标。</param>
    /// <param name="sizeFactor">地图缩放系数。</param>
    /// <param name="mapOffset">地图表偏移量。</param>
    /// <returns>以地图中心为原点的纹理空间坐标。</returns>
    public static Vector2 WorldToCenteredTexture
    (
        Vector2 worldPosition,
        float   sizeFactor,
        Vector2 mapOffset
    ) =>
        (worldPosition + mapOffset) * sizeFactor;

    /// <summary>
    ///     将以地图中心为原点的纹理空间坐标转换为游戏内地图界面坐标。
    /// </summary>
    /// <param name="centeredTexture">居中纹理空间坐标。</param>
    /// <param name="sizeFactor">地图缩放系数。</param>
    /// <returns>游戏内地图界面坐标。</returns>
    public static Vector2 CenteredTextureToMapCoordinates
    (
        Vector2 centeredTexture,
        float   sizeFactor
    )
    {
        if (sizeFactor <= 0f)
            return Vector2.Zero;

        var texture = centeredTexture + new Vector2(TEXTURE_CENTER);
        return (texture / TEXTURE_SIZE * (PIXELS_PER_MAP_UNIT / sizeFactor)) + Vector2.One;
    }

    /// <summary>
    ///     将以地图中心为原点的纹理空间坐标投影为大地图视口内的本地像素坐标。
    /// </summary>
    /// <param name="centeredTexture">居中纹理空间坐标。</param>
    /// <returns>大地图裁剪容器内的本地像素坐标。</returns>
    public Vector2 CenteredTextureToViewport
    (
        Vector2 centeredTexture
    ) =>
        BaseMapLocalOrigin + (ViewportSize * 0.5f) + ((centeredTexture - ViewOffset) * MapScale);

    /// <summary>
    ///     将当前地图的世界 XZ 坐标投影为大地图视口内的本地像素坐标。
    /// </summary>
    /// <param name="worldPosition">世界 XZ 平面坐标。</param>
    /// <returns>大地图裁剪容器内的本地像素坐标。</returns>
    public Vector2 WorldToViewport
    (
        Vector2 worldPosition
    ) =>
        CenteredTextureToViewport(WorldToCenteredTexture(worldPosition, SizeFactor, MapOffset));

    /// <summary>
    ///     将大地图视口内的本地像素坐标反算为居中纹理空间坐标。
    /// </summary>
    /// <param name="viewportLocalPosition">大地图裁剪容器内的本地像素坐标。</param>
    /// <returns>居中纹理空间坐标。</returns>
    public Vector2 ViewportToCenteredTexture
    (
        Vector2 viewportLocalPosition
    )
    {
        if (MapScale <= 0f)
            return Vector2.Zero;

        return ((viewportLocalPosition - BaseMapLocalOrigin - (ViewportSize * 0.5f)) / MapScale) + ViewOffset;
    }

    /// <summary>
    ///     将大地图视口内的本地像素坐标反算为世界 XZ 坐标。
    /// </summary>
    /// <param name="viewportLocalPosition">大地图裁剪容器内的本地像素坐标。</param>
    /// <returns>世界 XZ 平面坐标。</returns>
    public Vector2 ViewportToWorld
    (
        Vector2 viewportLocalPosition
    )
    {
        if (SizeFactor <= 0f)
            return Vector2.Zero;

        return (ViewportToCenteredTexture(viewportLocalPosition) / SizeFactor) - MapOffset;
    }

    #region 常量

    private const float TEXTURE_CENTER      = 1024f;
    private const float TEXTURE_SIZE        = 2048f;
    private const float PIXELS_PER_MAP_UNIT = 40.96f;

    #endregion
}
