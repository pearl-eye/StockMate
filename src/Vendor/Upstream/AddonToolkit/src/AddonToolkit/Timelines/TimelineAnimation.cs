namespace AddonToolkit.Timelines;

/// <summary>
///     描述原生 <c>AtkTimelineAnimation</c> 的托管数据模型，不直接持有非托管内存。
/// </summary>
public sealed class TimelineAnimation
{
    /// <summary>
    ///     获取或设置动画的起始帧编号（须小于 <see cref="EndFrameID" />）。
    /// </summary>
    public int StartFrameID { get; set; }

    /// <summary>
    ///     获取或设置动画的结束帧编号（须大于 <see cref="StartFrameID" />）。
    /// </summary>
    public int EndFrameID { get; set; }

    /// <summary>
    ///     获取或设置该动画包含的关键帧列表。
    /// </summary>
    public List<TimelineKeyFrame> KeyFrames { get; set; } = [];
}
