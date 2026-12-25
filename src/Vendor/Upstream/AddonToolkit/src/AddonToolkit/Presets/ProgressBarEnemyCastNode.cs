using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Presets;

/// <summary>
///     敌对列表咏唱进度条节点，支持复刻原版目标咏唱条的可打断序列帧脉冲动效。
/// </summary>
public sealed class ProgressBarEnemyCastNode : ResNode
{
    /// <summary>
    ///     初始化敌对列表咏唱进度条节点及其原生时间轴动画。
    /// </summary>
    public ProgressBarEnemyCastNode()
    {
        BackgroundNode = new ImageNode
        {
            WrapMode = WrapMode.Stretch
        };
        BackgroundNode.TryLoadULDPartList(TARGET_INFO_CAST_BAR_ULD, TARGET_INFO_CAST_BAR_GAUGE_PART_LIST, false);
        BackgroundNode.PartID = BACKGROUND_NORMAL_PART_ID;
        BackgroundNode.AttachNode(this);

        InterruptNode = new ImageNode
        {
            WrapMode  = WrapMode.Stretch,
            AddColor  = new Vector3(1.0f, 0.0f, -80.0f / 255.0f),
            Alpha     = 1.0f,
            IsVisible = false
        };
        InterruptNode.TryLoadULDPartList(TARGET_INFO_CAST_BAR_ULD, TARGET_INFO_CAST_BAR_INTERRUPT_PART_LIST, false);
        InterruptNode.AttachNode(this);

        InterruptNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(INTERRUPT_START_FRAME, INTERRUPT_END_FRAME)
                .AddFrame(INTERRUPT_START_FRAME, partID: 0,                      interpolation: AtkTimelineInterpolation.Linear)
                .AddFrame(INTERRUPT_END_FRAME,   partID: INTERRUPT_LAST_PART_ID, interpolation: AtkTimelineInterpolation.None)
                .EndFrameSet()
                .Build()
        );

        ProgressBarNode = new ImageNode
        {
            WrapMode = WrapMode.Stretch
        };
        ProgressBarNode.TryLoadULDPart(TARGET_INFO_CAST_BAR_ULD, TARGET_INFO_CAST_BAR_GAUGE_PART_LIST, PROGRESS_BAR_PART_ID, false);
        ProgressBarNode.AttachNode(this);

        LoadTimelines();
        Size     = PreferredSize;
        Progress = 0.0f;
    }

    /// <summary>
    ///     进度条背景图像节点。
    /// </summary>
    public ImageNode BackgroundNode { get; }

    /// <summary>
    ///     可打断咏唱脉冲动效图像节点。
    /// </summary>
    public ImageNode InterruptNode { get; }

    /// <summary>
    ///     进度条前景填充图像节点。
    /// </summary>
    public ImageNode ProgressBarNode { get; }

    /// <summary>
    ///     是否处于可打断咏唱状态并播放原生循环脉冲动画。
    /// </summary>
    public bool IsInterruptible
    {
        get;
        set
        {
            if (field == value) return;
            field = value;

            BackgroundNode.PartID = value ?
                                        BACKGROUND_INTERRUPT_PART_ID :
                                        BACKGROUND_NORMAL_PART_ID;
            InterruptNode.IsVisible = value;

            if (value)
                Timeline?.PlayAnimation(AtkTimelineJumpBehavior.LoopForever, INTERRUPT_LABEL_ID);
            else
                Timeline?.PlayAnimation(AtkTimelineJumpBehavior.PlayOnce, NORMAL_LABEL_ID);
        }
    }

    /// <summary>
    ///     进度条背景颜色。
    /// </summary>
    public Vector4 BackgroundColor
    {
        get => BackgroundNode.Color;
        set => BackgroundNode.Color = value;
    }

    /// <summary>
    ///     进度条前景填充颜色。
    /// </summary>
    public Vector4 BarColor
    {
        get => ProgressBarNode.Color;
        set => ProgressBarNode.Color = value;
    }

    /// <summary>
    ///     当前咏唱进度，取值范围为 0.0 至 1.0。
    /// </summary>
    public float Progress
    {
        get;
        set
        {
            field                  = Math.Clamp(value, 0.0f, 1.0f);
            ProgressBarNode.ScaleX = field;
        }
    }

    /// <summary>
    ///     节点默认推荐尺寸。
    /// </summary>
    public override Vector2 PreferredSize => new(120.0f, 16.0f);

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        BackgroundNode.Position = Vector2.Zero;
        BackgroundNode.Size     = Size;

        ProgressBarNode.Position = new Vector2
        (
            Size.X * (NATIVE_PROGRESS_OFFSET_X / NATIVE_CAST_BAR_WIDTH),
            Size.Y * (NATIVE_PROGRESS_OFFSET_Y / NATIVE_CAST_BAR_HEIGHT)
        );
        ProgressBarNode.Size = new Vector2
        (
            Size.X * (NATIVE_PROGRESS_WIDTH  / NATIVE_CAST_BAR_WIDTH),
            Size.Y * (NATIVE_PROGRESS_HEIGHT / NATIVE_CAST_BAR_HEIGHT)
        );

        var interruptSize = new Vector2
        (
            Size.X * (NATIVE_INTERRUPT_WIDTH  / NATIVE_CAST_BAR_WIDTH),
            Size.Y * (NATIVE_INTERRUPT_HEIGHT / NATIVE_CAST_BAR_HEIGHT)
        );
        InterruptNode.Size = interruptSize;
        InterruptNode.Position = new Vector2
        (
            Size.X * (NATIVE_INTERRUPT_OFFSET_X / NATIVE_CAST_BAR_WIDTH),
            Size.Y * (NATIVE_INTERRUPT_OFFSET_Y / NATIVE_CAST_BAR_HEIGHT)
        );
        InterruptNode.Origin = interruptSize * 0.5f;
    }

    private void LoadTimelines() =>
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(NORMAL_FRAME, INTERRUPT_END_FRAME)
                .AddLabel(NORMAL_FRAME,          NORMAL_LABEL_ID,    AtkTimelineJumpBehavior.PlayOnce,    0)
                .AddLabel(INTERRUPT_START_FRAME, INTERRUPT_LABEL_ID, AtkTimelineJumpBehavior.Start,       0)
                .AddLabel(INTERRUPT_END_FRAME,   0,                  AtkTimelineJumpBehavior.LoopForever, INTERRUPT_LABEL_ID)
                .EndFrameSet()
                .Build()
        );

    #region 常量

    private const string TARGET_INFO_CAST_BAR_ULD                 = "ui/uld/TargetInfoCastBar.uld";
    private const uint   TARGET_INFO_CAST_BAR_INTERRUPT_PART_LIST = 1;
    private const uint   TARGET_INFO_CAST_BAR_GAUGE_PART_LIST     = 2;
    private const uint   PROGRESS_BAR_PART_ID                     = 0;
    private const uint   BACKGROUND_NORMAL_PART_ID                = 1;
    private const uint   BACKGROUND_INTERRUPT_PART_ID             = 2;

    private const int  NORMAL_FRAME           = 1;
    private const int  NORMAL_LABEL_ID        = 1;
    private const int  INTERRUPT_LABEL_ID     = 2;
    private const int  INTERRUPT_START_FRAME  = 2;
    private const int  INTERRUPT_END_FRAME    = 26;
    private const uint INTERRUPT_LAST_PART_ID = 13;

    private const float NATIVE_CAST_BAR_WIDTH     = 204.0f;
    private const float NATIVE_CAST_BAR_HEIGHT    = 20.0f;
    private const float NATIVE_PROGRESS_WIDTH     = 188.0f;
    private const float NATIVE_PROGRESS_HEIGHT    = 7.0f;
    private const float NATIVE_PROGRESS_OFFSET_X  = 8.0f;
    private const float NATIVE_PROGRESS_OFFSET_Y  = 7.0f;
    private const float NATIVE_INTERRUPT_WIDTH    = 232.0f;
    private const float NATIVE_INTERRUPT_HEIGHT   = 32.0f;
    private const float NATIVE_INTERRUPT_OFFSET_X = -12.0f;
    private const float NATIVE_INTERRUPT_OFFSET_Y = -6.0f;

    #endregion
}
