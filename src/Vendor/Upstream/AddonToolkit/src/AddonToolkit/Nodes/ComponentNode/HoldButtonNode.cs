using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Timelines;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Action = System.Action;

namespace AddonToolkit.Nodes;

public unsafe class HoldButtonNode : ComponentNode<AtkComponentHoldButton, AtkUldComponentDataHoldButton>
{
    private readonly NineGridNode backgroundNode;
    private readonly NineGridNode frameNode;
    private readonly ResNode      progressContainer;
    private readonly NineGridNode progressImageNode;

    public HoldButtonNode()
    {
        SetInternalComponentType(ComponentType.HoldButton);

        backgroundNode = new NineGridNode
        {
            TexturePath        = HOLD_BUTTON_TEXTURE,
            TextureCoordinates = Vector2.Zero,
            TextureSize        = new Vector2(100.0f, 36.0f),
            Size               = new Vector2(100.0f, 36.0f),
            LeftOffset         = 16.0f,
            RightOffset        = 16.0f
        };
        backgroundNode.AttachNode(this);

        frameNode = new NineGridNode
        {
            TexturePath        = HOLD_BUTTON_TEXTURE,
            TextureCoordinates = new Vector2(0.0f,   72.0f),
            TextureSize        = new Vector2(100.0f, 36.0f),
            Size               = new Vector2(100.0f, 36.0f),
            LeftOffset         = 16.0f,
            RightOffset        = 16.0f
        };
        frameNode.AttachNode(this);

        progressContainer = new ResNode
        {
            Position = new Vector2(0.0f,   -1.0f),
            Size     = new Vector2(100.0f, 36.0f)
        };
        progressContainer.AttachNode(this);

        progressImageNode = new NineGridNode
        {
            NodeID             = 4,
            TexturePath        = HOLD_BUTTON_TEXTURE,
            TextureCoordinates = new Vector2(0.0f,   36.0f),
            TextureSize        = new Vector2(100.0f, 36.0f),
            Size               = new Vector2(0.0f,   36.0f),
            LeftOffset         = 16.0f,
            RightOffset        = 16.0f
        };
        progressImageNode.AttachNode(progressContainer);

        TextNode = new TextNode
        {
            Position      = new Vector2(16.0f, 8.0f),
            Size          = new Vector2(68.0f, 20.0f),
            AlignmentType = AlignmentType.Center,
            String        = IDataManager.Instance().GetExcelSheet<Addon>().GetRow(1).Text,
            TextColorID   = 50
        };
        TextNode.AttachNode(this);

        Data->Nodes[0] = TextNode.NodeID;
        Data->Nodes[1] = backgroundNode.NodeID;
        Data->Nodes[2] = progressContainer.NodeID;
        Data->Nodes[3] = progressImageNode.NodeID;

        BuildTimelines();
        InitializeComponentEvents();
        AddEvent(AtkEventType.ButtonClick, ClickHandler);
    }

    public TextNode TextNode { get; }

    public bool UnlockAfterClick { get; set; }

    public Action? OnClick { get; set; }

    public ReadOnlySeString String
    {
        get => TextNode.String;
        set => TextNode.String = value;
    }

    public override Vector2 PreferredSize => new(100.0f, 36.0f);

    public void Reset()
    {
        Component->IsTargetReached       = false;
        Component->IsEventFired          = false;
        Component->Progress.StartValue   = 0;
        Component->Progress.TargetValue  = 0;
        Component->Progress.CurrentValue = 0;
        Component->Progress.EndValue     = 0;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        backgroundNode.Size      = Size;
        frameNode.Size           = Size;
        progressContainer.Size   = Size;
        progressImageNode.Height = Height;
        TextNode.Size            = Vector2.Max(Vector2.Zero, new Vector2(Width - 32.0f, Height - 16.0f));
    }

    private void ClickHandler()
    {
        OnClick?.Invoke();

        if (UnlockAfterClick)
            Reset();
    }

    private void BuildTimelines()
    {
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 20)
                .AddLabel(1,  17,  AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(10, 0,   AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(11, 101, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(20, 0,   AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .Build()
        );

        backgroundNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 10)
                .AddFrame(1, Vector2.Zero, 255, Vector3.Zero, new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(11, 17)
                .AddFrame(11, Vector2.Zero, 255, Vector3.Zero,       new Vector3(100.0f))
                .AddFrame(13, Vector2.Zero, 255, new Vector3(16.0f), new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(18, 26)
                .AddFrame(18, new Vector2(0.0f, 1.0f), 255, new Vector3(16.0f), new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(27, 36)
                .AddFrame(27, Vector2.Zero, 178, Vector3.Zero, new Vector3(50.0f))
                .EndFrameSet()
                .BeginFrameSet(37, 46)
                .AddFrame(37, Vector2.Zero, 255, new Vector3(16.0f), new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(47, 53)
                .AddFrame(47, Vector2.Zero, 255, new Vector3(16.0f), new Vector3(100.0f))
                .AddFrame(53, Vector2.Zero, 255, Vector3.Zero,       new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(54, 64)
                .AddFrame(54, Vector2.Zero, 255, new Vector3(16.0f), new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(65, 71)
                .AddFrame(65, Vector2.Zero, 255, new Vector3(16.0f), new Vector3(100.0f))
                .AddFrame(71, Vector2.Zero, 255, Vector3.Zero,       new Vector3(100.0f))
                .EndFrameSet()
                .Build()
        );

        progressContainer.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 83)
                .AddLabel(1,  29, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(60, 30, AtkTimelineJumpBehavior.PlayOnce, 0)
                .AddLabel(61, 31, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(73, 32, AtkTimelineJumpBehavior.PlayOnce, 31)
                .AddLabel(74, 33, AtkTimelineJumpBehavior.Start,    0)
                .AddLabel(83, 0,  AtkTimelineJumpBehavior.PlayOnce, 0)
                .EndFrameSet()
                .BeginFrameSet(18, 26)
                .AddEmptyFrame(18)
                .EndFrameSet()
                .BeginFrameSet(37, 53)
                .AddEmptyFrame(37)
                .EndFrameSet()
                .BeginFrameSet(54, 71)
                .AddEmptyFrame(54)
                .EndFrameSet()
                .Build()
        );

        progressImageNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 60)
                .AddFrame(1, addColor: Vector3.Zero, multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(61, 73)
                .AddFrame(61, addColor: Vector3.Zero, multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(74, 83)
                .AddFrame(74, addColor: Vector3.Zero,                        multiplyColor: new Vector3(100.0f))
                .AddFrame(76, addColor: new Vector3(150.0f, 150.0f, 100.0f), multiplyColor: new Vector3(100.0f))
                .AddFrame(83, addColor: new Vector3(20.0f),                  multiplyColor: new Vector3(100.0f))
                .EndFrameSet()
                .Build()
        );

        frameNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 10)
                .AddFrame(1, Vector2.Zero, 255, Vector3.Zero, new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(11, 17)
                .AddFrame(11, Vector2.Zero, 255, Vector3.Zero, new Vector3(100.0f))
                .AddFrame(13, Vector2.Zero, 255, Vector3.Zero, new Vector3(95.0f))
                .EndFrameSet()
                .BeginFrameSet(18, 26)
                .AddFrame(18, Vector2.Zero, 255, Vector3.Zero, new Vector3(95.0f))
                .EndFrameSet()
                .BeginFrameSet(27, 36)
                .AddFrame(27, Vector2.Zero, 178, Vector3.Zero, new Vector3(50.0f))
                .EndFrameSet()
                .BeginFrameSet(37, 46)
                .AddFrame(37, Vector2.Zero, 255, Vector3.Zero, new Vector3(95.0f))
                .EndFrameSet()
                .BeginFrameSet(47, 53)
                .AddFrame(47, Vector2.Zero, 255, Vector3.Zero, new Vector3(95.0f))
                .AddFrame(53, Vector2.Zero, 255, Vector3.Zero, new Vector3(100.0f))
                .EndFrameSet()
                .BeginFrameSet(54, 64)
                .AddFrame(54, Vector2.Zero, 255, Vector3.Zero, new Vector3(95.0f))
                .EndFrameSet()
                .BeginFrameSet(65, 71)
                .AddFrame(65, Vector2.Zero, 255, Vector3.Zero, new Vector3(95.0f))
                .AddFrame(71, Vector2.Zero, 255, Vector3.Zero, new Vector3(100.0f))
                .EndFrameSet()
                .Build()
        );

        TextNode.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1,  10).AddFrame(1, new Vector2(16.0f,  8.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .BeginFrameSet(11, 17).AddFrame(11, new Vector2(16.0f, 8.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .BeginFrameSet(18, 26).AddFrame(18, new Vector2(16.0f, 9.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .BeginFrameSet(27, 36).AddFrame(27, new Vector2(16.0f, 8.0f), 153, Vector3.Zero, new Vector3(80.0f)).EndFrameSet()
                .BeginFrameSet(37, 46).AddFrame(37, new Vector2(16.0f, 8.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .BeginFrameSet(47, 53).AddFrame(47, new Vector2(16.0f, 8.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .BeginFrameSet(54, 64).AddFrame(54, new Vector2(16.0f, 8.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .BeginFrameSet(65, 71).AddFrame(65, new Vector2(16.0f, 8.0f), 255, Vector3.Zero, new Vector3(100.0f)).EndFrameSet()
                .Build()
        );
    }

    #region 常量

    private const string HOLD_BUTTON_TEXTURE = "ui/uld/LongPressButtonA.tex";

    #endregion
}
