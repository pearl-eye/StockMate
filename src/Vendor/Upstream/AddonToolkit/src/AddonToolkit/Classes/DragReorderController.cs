using AddonToolkit.Internal.DragReorder;

namespace AddonToolkit.Classes;

/// <summary>
///     控制容器控件的鼠标拖拽排序配置、回调与运行状态。
/// </summary>
/// <typeparam name="TItem">被拖拽项的类型。</typeparam>
public class DragReorderController<TItem>
{
    private readonly IDragReorderHost  host;
    private readonly DragReorderEngine engine;

    internal DragReorderController
    (
        IDragReorderHost  host,
        DragReorderEngine engine
    )
    {
        this.host   = host;
        this.engine = engine;
    }

    /// <summary>
    ///     获取或设置是否启用鼠标拖拽排序。
    /// </summary>
    public bool Enabled
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;

            if (!value)
                engine.Cancel();

            host.OnEnabledChanged(value);
        }
    }

    /// <summary>
    ///     获取或设置拖拽释放后是否自动完成数据或节点重排；为 <see langword="false" /> 时仅触发 <see cref="OnReordered" />。
    /// </summary>
    public bool AutoReorderOnDrop { get; set; } = true;

    /// <summary>
    ///     获取或设置拖拽拾取、放下与取消时是否播放游戏原生音效。
    /// </summary>
    public bool PlaySoundEffects { get; set; } = true;

    /// <summary>
    ///     获取或设置拖拽悬浮预览的透明度（0.0 到 1.0）。
    /// </summary>
    public float PreviewAlpha { get; set; } = DEFAULT_PREVIEW_ALPHA;

    /// <summary>
    ///     获取或设置被拖拽项在原位置显示时的透明度（0.0 到 1.0）。
    /// </summary>
    public float SourceAlpha { get; set; } = DEFAULT_SOURCE_ALPHA;

    /// <summary>
    ///     获取或设置插入位置指示线的像素粗细。
    /// </summary>
    public float IndicatorThickness { get; set; } = DEFAULT_INDICATOR_THICKNESS;

    /// <summary>
    ///     判断指定项是否允许发起拖拽排序；未设置时默认全部允许。
    /// </summary>
    public Func<TItem, int, bool>? CanDrag { get; set; }

    /// <summary>
    ///     判断指定源索引是否允许移动到目标索引；未设置时默认全部允许。
    /// </summary>
    public Func<int, int, bool>? CanReorder { get; set; }

    /// <summary>
    ///     开始拖拽排序时触发的回调，参数依次为被拖拽项与源索引。
    /// </summary>
    public Action<TItem, int>? OnBegin { get; set; }

    /// <summary>
    ///     拖拽排序完成释放时触发的回调，参数依次为源索引与目标索引。
    /// </summary>
    public Action<int, int>? OnReordered { get; set; }

    /// <summary>
    ///     拖拽排序被取消时触发的回调，参数依次为被拖拽项与源索引。
    /// </summary>
    public Action<TItem, int>? OnCancel { get; set; }

    /// <summary>
    ///     获取当前是否正在进行拖拽排序。
    /// </summary>
    public bool IsDragging => engine.IsDragging;

    /// <summary>
    ///     主动取消当前正在进行的拖拽排序。
    /// </summary>
    public void Cancel() =>
        engine.Cancel();

    #region 常量

    private const float DEFAULT_PREVIEW_ALPHA       = 0.85f;
    private const float DEFAULT_SOURCE_ALPHA        = 0.35f;
    private const float DEFAULT_INDICATOR_THICKNESS = 4.0f;

    #endregion
}
