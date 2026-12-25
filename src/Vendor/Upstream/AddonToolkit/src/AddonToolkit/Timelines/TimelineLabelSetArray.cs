using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Timelines;

/// <summary>
///     独占管理连续 <see cref="AtkTimelineLabelSet" /> 原生数组及其标签关键帧内存的托管包装。
/// </summary>
public sealed unsafe class TimelineLabelSetArray : IDisposable
{
    internal AtkTimelineLabelSet* InternalLabelSetArray;

    private List<TimelineLabelSet> labelSets = [];

    /// <summary>
    ///     获取当前标签集条目数量。
    /// </summary>
    public uint Count { get; private set; }

    /// <summary>
    ///     获取或设置标签集列表，赋值时重新构建连续的原生标签集与关键帧内存。
    /// </summary>
    public List<TimelineLabelSet> LabelSets
    {
        get => labelSets;
        set
        {
            labelSets = value;
            Resync();
        }
    }

    /// <summary>
    ///     释放连续原生标签集数组及其中全部分配的关键帧内存。
    /// </summary>
    public void Dispose()
    {
        FreeNativeArray();
        labelSets.Clear();
    }

    private void Resync()
    {
        FreeNativeArray();

        if (labelSets.Count is 0)
            return;

        Count                 = (uint)labelSets.Count;
        InternalLabelSetArray = IMemorySpace.GetUISpace()->AllocateZeroedArray<AtkTimelineLabelSet>(labelSets.Count);

        for (var index = 0; index < labelSets.Count; index++)
        {
            var     source = labelSets[index];
            ref var target = ref InternalLabelSetArray[index];

            target.StartFrameIdx      = (ushort)source.StartFrameID;
            target.EndFrameIdx        = (ushort)source.EndFrameID;
            target.LabelKeyGroup.Type = AtkTimelineKeyGroupType.Label;

            if (source.Labels.Count is 0)
                continue;

            target.LabelKeyGroup.KeyFrames     = IMemorySpace.GetUISpace()->AllocateZeroedArray<AtkTimelineKeyFrame>(source.Labels.Count);
            target.LabelKeyGroup.KeyFrameCount = (ushort)source.Labels.Count;

            for (var labelIndex = 0; labelIndex < source.Labels.Count; labelIndex++)
                target.LabelKeyGroup.KeyFrames[labelIndex] = source.Labels[labelIndex];
        }
    }

    private void FreeNativeArray()
    {
        if (InternalLabelSetArray is null)
        {
            Count = 0;
            return;
        }

        for (var index = 0; index < Count; index++)
        {
            ref var keyGroup = ref InternalLabelSetArray[index].LabelKeyGroup;
            if (keyGroup.KeyFrames is null)
                continue;

            IMemorySpace.Free(keyGroup.KeyFrames);
            keyGroup.KeyFrames     = null;
            keyGroup.KeyFrameCount = 0;
        }

        IMemorySpace.Free(InternalLabelSetArray);
        InternalLabelSetArray = null;
        Count                 = 0;
    }
}
