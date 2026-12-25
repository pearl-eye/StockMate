using System.Numerics;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

/// <summary>通用旋转加载指示器节点，基于原生时间轴逐帧切换条带纹理实现零每帧回调开销的旋转动画。</summary>
public class LoadingSpinnerNode : ImageNode
{
    private bool isSpinning = true;

    /// <summary>构造一个旋转加载指示器节点。</summary>
    public LoadingSpinnerNode()
    {
        WrapMode = WrapMode.Stretch;
        ApplySpinnerStyle(ResolvedStyle);
    }

    /// <summary>获取或设置是否正在播放旋转加载动画。</summary>
    public bool IsSpinning
    {
        get => isSpinning;
        set
        {
            if (isSpinning == value)
                return;

            isSpinning = value;
            SyncAnimationState();
        }
    }

    /// <summary>节点期望尺寸，默认与单帧纹理尺寸一致。</summary>
    public override Vector2 PreferredSize =>
        ResolvedStyle.LoadingSpinner.FrameSize;

    /// <inheritdoc />
    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ApplySpinnerStyle(style);
    }

    private void ApplySpinnerStyle(UIStyle style)
    {
        var spec       = style.LoadingSpinner;
        var frameCount = Math.Max(1, spec.FrameCount);
        var stepFrames = Math.Max(1, spec.FramesPerStep);

        var parts = new List<Part>(frameCount);

        for (var i = 0; i < frameCount; i++)
        {
            var u = spec.VerticalStrip ?
                        0.0f :
                        i * spec.FrameSize.X;
            var v = spec.VerticalStrip ?
                        i * spec.FrameSize.Y :
                        0.0f;

            parts.Add
            (
                new Part
                {
                    TexturePath        = spec.TexturePath,
                    TextureCoordinates = new Vector2(u, v),
                    Size               = spec.FrameSize
                }
            );
        }

        Parts = parts;
        Size  = spec.FrameSize;

        var totalFrames = frameCount * stepFrames;
        var builder     = new TimelineBuilder().BeginFrameSet(1, totalFrames);

        for (var i = 0; i < frameCount; i++)
        {
            var frameIndex = 1 + (i * stepFrames);
            builder.AddFrame(frameIndex, partID: (uint)i);
        }

        AddTimeline(builder.EndFrameSet().Build());
        SyncAnimationState();
    }

    private void SyncAnimationState() =>
        Timeline?.PlayAnimation
        (
            isSpinning ?
                AtkTimelineJumpBehavior.LoopForever :
                AtkTimelineJumpBehavior.PlayOnce,
            1
        );
}
