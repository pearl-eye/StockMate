using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Timelines;

/// <summary>
///     独占管理连续 <see cref="AtkTimelineAnimation" /> 原生数组及其关键帧内存的托管包装。
/// </summary>
public sealed unsafe class TimelineAnimationArray : IDisposable
{
    internal AtkTimelineAnimation* InternalTimelineArray;

    private List<TimelineAnimation> timelineAnimations = [];

    /// <summary>
    ///     获取当前动画条目数量。
    /// </summary>
    public uint Count { get; private set; }

    /// <summary>
    ///     获取或设置动画列表，赋值时重新构建连续的原生动画与关键帧内存。
    /// </summary>
    public List<TimelineAnimation> Animations
    {
        get => timelineAnimations;
        set
        {
            timelineAnimations = value;
            Resync();
        }
    }

    /// <summary>
    ///     释放连续原生动画数组及其中全部分配的关键帧内存。
    /// </summary>
    public void Dispose()
    {
        FreeNativeArray();
        timelineAnimations.Clear();
    }

    private void Resync()
    {
        FreeNativeArray();

        if (timelineAnimations.Count is 0)
            return;

        Count                 = (uint)timelineAnimations.Count;
        InternalTimelineArray = IMemorySpace.GetUISpace()->AllocateZeroedArray<AtkTimelineAnimation>(timelineAnimations.Count);

        for (var index = 0; index < timelineAnimations.Count; index++)
        {
            var     source = timelineAnimations[index];
            ref var target = ref InternalTimelineArray[index];

            target.StartFrameIdx = (ushort)source.StartFrameID;
            target.EndFrameIdx   = (ushort)source.EndFrameID;

            foreach (ref var group in target.KeyGroups)
                group.Type = AtkTimelineKeyGroupType.None;

            if (source.KeyFrames.Count is 0)
                continue;

            foreach (var keyFrameSet in source.KeyFrames.GroupBy(static frame => frame.GroupSelector))
            {
                var     keyFrames     = keyFrameSet.ToArray();
                ref var keyFrameGroup = ref target.KeyGroups[(int)keyFrameSet.Key];

                keyFrameGroup.Type          = keyFrames[0].GroupType;
                keyFrameGroup.KeyFrames     = IMemorySpace.GetUISpace()->AllocateZeroedArray<AtkTimelineKeyFrame>(keyFrames.Length);
                keyFrameGroup.KeyFrameCount = (ushort)keyFrames.Length;

                for (var frameIndex = 0; frameIndex < keyFrames.Length; frameIndex++)
                    keyFrameGroup.KeyFrames[frameIndex] = keyFrames[frameIndex];
            }
        }
    }

    private void FreeNativeArray()
    {
        if (InternalTimelineArray is null)
        {
            Count = 0;
            return;
        }

        for (var index = 0; index < Count; index++)
        {
            foreach (ref var keyGroup in InternalTimelineArray[index].KeyGroups)
            {
                if (keyGroup.KeyFrames is null)
                    continue;

                IMemorySpace.Free(keyGroup.KeyFrames);
                keyGroup.KeyFrames     = null;
                keyGroup.KeyFrameCount = 0;
            }
        }

        IMemorySpace.Free(InternalTimelineArray);
        InternalTimelineArray = null;
        Count                 = 0;
    }
}
