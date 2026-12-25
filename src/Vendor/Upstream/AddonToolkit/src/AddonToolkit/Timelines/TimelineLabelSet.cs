namespace AddonToolkit.Timelines;

/// <summary>
///     描述原生 <c>AtkTimelineLabelSet</c> 的托管数据模型，不直接持有非托管内存。
/// </summary>
public sealed class TimelineLabelSet
{
    /// <summary>
    ///     获取或设置标签集的起始帧编号。
    /// </summary>
    public int StartFrameID { get; set; }

    /// <summary>
    ///     获取或设置标签集的结束帧编号。
    /// </summary>
    public int EndFrameID { get; set; }

    /// <summary>
    ///     获取或设置标签关键帧列表。
    /// </summary>
    public List<TimelineKeyFrame> Labels { get; set; } = [];
}
