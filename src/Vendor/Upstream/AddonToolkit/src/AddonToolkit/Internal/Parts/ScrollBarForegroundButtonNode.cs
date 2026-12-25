using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Nodes;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Parts;

internal sealed unsafe class ScrollBarForegroundButtonNode : ComponentNode<AtkComponentButton, AtkUldComponentDataButton>
{
    public ScrollBarForegroundButtonNode()
    {
        SetInternalComponentType(ComponentType.Button);

        ButtonTexture = new NineGridNode
        {
            NineGrid = ResolvedStyle.ScrollBar.Thumb
        };
        ButtonTexture.AttachNode(this);

        Data->Nodes[0] = 0;
        Data->Nodes[1] = ButtonTexture.NodeID;

        BuildTimelines();
        InitializeComponentEvents();
    }

    public NineGridNode ButtonTexture { get; }

    protected override void OnStyleChanged(UIStyle style)
    {
        base.OnStyleChanged(style);
        ButtonTexture.NineGrid = style.ScrollBar.Thumb;
    }

    public bool IsHorizontalMode
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            ButtonTexture.RotationDegrees = value ?
                                                90.0f :
                                                0.0f;
            UpdateTextureBounds();
        }
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        UpdateTextureBounds();
    }

    private void UpdateTextureBounds()
    {
        if (IsHorizontalMode)
        {
            ButtonTexture.Size     = new Vector2(Height, Width);
            ButtonTexture.Position = new Vector2(Width,  0.0f);
        }
        else
        {
            ButtonTexture.Size     = Size;
            ButtonTexture.Position = Vector2.Zero;
        }
    }

    private void BuildTimelines()
    {
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 59)
                .AddLabel(1,  1, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(9,  0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(10, 2, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(19, 0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(20, 3, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(29, 0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(30, 7, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(39, 0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(40, 6, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(49, 0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(50, 4, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(59, 0, AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .Build()
        );

        ButtonTexture.AddTimeline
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
                .AddFrame(30, alpha: 178, addColor: Vector3.Zero, multiplyColor: new Vector3(50.0f))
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
}
