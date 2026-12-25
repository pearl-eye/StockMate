using System.Numerics;
using AddonToolkit.Enums;

namespace AddonToolkit.Classes;

/// <summary>
///     描述附着界面相对宿主界面的摆放方式，包含所处的边、对齐方式、间距与越界处理策略。
/// </summary>
public readonly record struct AttachmentPlacement()
{
    /// <summary>
    ///     越界钳制时与屏幕边缘保留的安全距离。
    /// </summary>
    public float ViewportPadding { get; init; } = 8.0f;

    /// <summary>
    ///     附着界面所处的边，默认贴靠宿主左侧。
    /// </summary>
    public AttachSide Side { get; init; } = AttachSide.Left;

    /// <summary>
    ///     沿所处边的对齐方式，默认贴靠该边起点。
    /// </summary>
    public AttachAlignment Alignment { get; init; } = AttachAlignment.Start;

    /// <summary>
    ///     附着界面与宿主界面之间的间距。
    /// </summary>
    public float Gap { get; init; }

    /// <summary>
    ///     在间距之外追加的位移，正值方向与屏幕坐标一致。
    /// </summary>
    public Vector2 Offset { get; init; }

    /// <summary>
    ///     间距与位移是否随宿主缩放一同放大，默认为屏幕像素。
    /// </summary>
    public bool ScaleOffset { get; init; }

    /// <summary>
    ///     越出屏幕时的处理策略，默认先尝试翻转再钳制。
    /// </summary>
    public AttachmentOverflow Overflow { get; init; } = AttachmentOverflow.FlipAndClamp;

    /// <summary>
    ///     当前边相对的边。
    /// </summary>
    public AttachSide OppositeSide =>
        OppositeOf(Side);

    /// <summary>
    ///     贴靠宿主左侧顶部。
    /// </summary>
    public static AttachmentPlacement LeftTop =>
        new()
        {
            Side      = AttachSide.Left,
            Alignment = AttachAlignment.Start
        };

    /// <summary>
    ///     贴靠宿主左侧中部。
    /// </summary>
    public static AttachmentPlacement LeftCenter =>
        new()
        {
            Side      = AttachSide.Left,
            Alignment = AttachAlignment.Center
        };

    /// <summary>
    ///     贴靠宿主左侧底部。
    /// </summary>
    public static AttachmentPlacement LeftBottom =>
        new()
        {
            Side      = AttachSide.Left,
            Alignment = AttachAlignment.End
        };

    /// <summary>
    ///     贴靠宿主右侧顶部。
    /// </summary>
    public static AttachmentPlacement RightTop =>
        new()
        {
            Side      = AttachSide.Right,
            Alignment = AttachAlignment.Start
        };

    /// <summary>
    ///     贴靠宿主右侧中部。
    /// </summary>
    public static AttachmentPlacement RightCenter =>
        new()
        {
            Side      = AttachSide.Right,
            Alignment = AttachAlignment.Center
        };

    /// <summary>
    ///     贴靠宿主右侧底部。
    /// </summary>
    public static AttachmentPlacement RightBottom =>
        new()
        {
            Side      = AttachSide.Right,
            Alignment = AttachAlignment.End
        };

    /// <summary>
    ///     贴靠宿主上方左端。
    /// </summary>
    public static AttachmentPlacement TopLeft =>
        new()
        {
            Side      = AttachSide.Top,
            Alignment = AttachAlignment.Start
        };

    /// <summary>
    ///     贴靠宿主上方居中。
    /// </summary>
    public static AttachmentPlacement TopCenter =>
        new()
        {
            Side      = AttachSide.Top,
            Alignment = AttachAlignment.Center
        };

    /// <summary>
    ///     贴靠宿主上方右端。
    /// </summary>
    public static AttachmentPlacement TopRight =>
        new()
        {
            Side      = AttachSide.Top,
            Alignment = AttachAlignment.End
        };

    /// <summary>
    ///     贴靠宿主下方左端。
    /// </summary>
    public static AttachmentPlacement BottomLeft =>
        new()
        {
            Side      = AttachSide.Bottom,
            Alignment = AttachAlignment.Start
        };

    /// <summary>
    ///     贴靠宿主下方居中。
    /// </summary>
    public static AttachmentPlacement BottomCenter =>
        new()
        {
            Side      = AttachSide.Bottom,
            Alignment = AttachAlignment.Center
        };

    /// <summary>
    ///     贴靠宿主下方右端。
    /// </summary>
    public static AttachmentPlacement BottomRight =>
        new()
        {
            Side      = AttachSide.Bottom,
            Alignment = AttachAlignment.End
        };

    /// <summary>
    ///     计算附着界面在屏幕坐标中的位置，并返回实际使用的边。
    /// </summary>
    /// <param name="hostPosition">宿主界面在屏幕坐标中的左上角。</param>
    /// <param name="hostSize">宿主界面在屏幕坐标中的尺寸。</param>
    /// <param name="addonSize">附着界面在屏幕坐标中的尺寸。</param>
    /// <param name="scale">宿主界面当前缩放，用于换算随缩放变化的间距与位移。</param>
    /// <param name="viewportSize">屏幕尺寸，任一轴非正数时跳过越界处理。</param>
    public (Vector2 Position, AttachSide ResolvedSide) Compute
    (
        Vector2 hostPosition,
        Vector2 hostSize,
        Vector2 addonSize,
        float   scale,
        Vector2 viewportSize
    )
    {
        var gap = ScaleOffset ?
                      Gap * scale :
                      Gap;
        var offset = ScaleOffset ?
                         Offset * scale :
                         Offset;

        var side     = Side;
        var position = ComputePosition(side, hostPosition, hostSize, addonSize, gap, offset);

        if (viewportSize is { X: > 0.0f, Y: > 0.0f })
        {
            if (Overflow.HasFlag(AttachmentOverflow.Flip))
            {
                var currentOverflow = MeasureOverflow(side, position, addonSize, viewportSize);

                if (currentOverflow > 0.0f)
                {
                    var opposite         = OppositeSide;
                    var oppositePosition = ComputePosition(opposite, hostPosition, hostSize, addonSize, gap, offset);
                    var oppositeOverflow = MeasureOverflow(opposite, oppositePosition, addonSize, viewportSize);

                    if (oppositeOverflow < currentOverflow)
                    {
                        side     = opposite;
                        position = oppositePosition;
                    }
                }
            }

            if (Overflow.HasFlag(AttachmentOverflow.Clamp))
                position = ClampToViewport(position, addonSize, viewportSize);
        }

        return (position, side);
    }

    private Vector2 ComputePosition
    (
        AttachSide side,
        Vector2    hostPosition,
        Vector2    hostSize,
        Vector2    addonSize,
        float      gap,
        Vector2    offset
    )
    {
        var position = side switch
        {
            AttachSide.Left => new Vector2
            (
                hostPosition.X - addonSize.X - gap,
                hostPosition.Y + AlignOffset(hostSize.Y, addonSize.Y)
            ),
            AttachSide.Right => new Vector2
            (
                hostPosition.X + hostSize.X + gap,
                hostPosition.Y + AlignOffset(hostSize.Y, addonSize.Y)
            ),
            AttachSide.Top => new Vector2
            (
                hostPosition.X + AlignOffset(hostSize.X, addonSize.X),
                hostPosition.Y - addonSize.Y - gap
            ),
            AttachSide.Bottom => new Vector2
            (
                hostPosition.X + AlignOffset(hostSize.X, addonSize.X),
                hostPosition.Y + hostSize.Y + gap
            ),
            _ => hostPosition
        };

        return position + offset;
    }

    private float AlignOffset
    (
        float hostLength,
        float addonLength
    ) =>
        Alignment switch
        {
            AttachAlignment.Center => (hostLength - addonLength) / 2.0f,
            AttachAlignment.End    => hostLength - addonLength,
            _                      => 0.0f
        };

    private float MeasureOverflow
    (
        AttachSide side,
        Vector2    position,
        Vector2    addonSize,
        Vector2    viewportSize
    ) =>
        side switch
        {
            AttachSide.Left   => MathF.Max(0.0f, ViewportPadding          - position.X),
            AttachSide.Right  => MathF.Max(0.0f, position.X + addonSize.X - (viewportSize.X - ViewportPadding)),
            AttachSide.Top    => MathF.Max(0.0f, ViewportPadding          - position.Y),
            AttachSide.Bottom => MathF.Max(0.0f, position.Y + addonSize.Y - (viewportSize.Y - ViewportPadding)),
            _                 => 0.0f
        };

    private Vector2 ClampToViewport
    (
        Vector2 position,
        Vector2 addonSize,
        Vector2 viewportSize
    ) =>
        new()
        {
            X = Math.Clamp
            (
                position.X,
                ViewportPadding,
                MathF.Max(ViewportPadding, viewportSize.X - addonSize.X - ViewportPadding)
            ),
            Y = Math.Clamp
            (
                position.Y,
                ViewportPadding,
                MathF.Max(ViewportPadding, viewportSize.Y - addonSize.Y - ViewportPadding)
            )
        };

    private static AttachSide OppositeOf
    (
        AttachSide side
    ) =>
        side switch
        {
            AttachSide.Left   => AttachSide.Right,
            AttachSide.Right  => AttachSide.Left,
            AttachSide.Top    => AttachSide.Bottom,
            AttachSide.Bottom => AttachSide.Top,
            _                 => side
        };
}
