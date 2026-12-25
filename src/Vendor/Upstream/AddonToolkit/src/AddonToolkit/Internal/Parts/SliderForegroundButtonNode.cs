using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Nodes;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Parts;

internal sealed class SliderForegroundButtonNode : ComponentNode<AtkComponentButton, AtkUldComponentDataButton>
{
    public SliderForegroundButtonNode()
    {
        SetInternalComponentType(ComponentType.Button);

        HandleNode = new ImageNode
        {
            Size     = new Vector2(14.0f, 15.0f),
            WrapMode = WrapMode.Stretch
        };
        HandleNode.TryLoadULDPart(SLIDER_ULD, SLIDER_PART_LIST, 0);
        HandleNode.AttachNode(this);

        BuildTimelines();
        InitializeComponentEvents();
    }

    public ImageNode HandleNode { get; }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        HandleNode.Size = Size;
    }

    private void BuildTimelines()
    {
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 20)
                .AddFrame(1, alpha: 255)
                .EndFrameSet()
                .BeginFrameSet(21, 30)
                .AddFrame(21, alpha: 178)
                .EndFrameSet()
                .Build()
        );

        HandleNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 9)
                .AddFrame(1, alpha: 255, addColor: Vector3.Zero, multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(10, 19)
                .AddFrame(10, alpha: 255, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
                .AddFrame(12, alpha: 255, addColor: new Vector3(16.0f), multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(20, 29)
                .AddFrame(20, alpha: 255, addColor: new Vector3(16.0f), multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(30, 39)
                .AddFrame(30, alpha: 255, addColor: Vector3.Zero, multiplyColor: new Vector3(70.0f))
                .EndFrameSet()
                .BeginFrameSet(40, 49)
                .AddFrame(40, alpha: 255, addColor: new Vector3(16.0f), multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(50, 59)
                .AddFrame(50, alpha: 255, addColor: new Vector3(16.0f), multiplyColor: new Vector3(100.0f))
                .AddFrame(52, alpha: 255, addColor: Vector3.Zero,       multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .Build()
        );
    }

    #region 常量

    private const string SLIDER_ULD       = "ui/uld/ConfigSystem.uld";
    private const uint   SLIDER_PART_LIST = 18;

    #endregion
}
