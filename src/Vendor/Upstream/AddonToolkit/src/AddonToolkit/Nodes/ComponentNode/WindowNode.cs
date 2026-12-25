using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Internal.Parts;
using AddonToolkit.Styles;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

/// <summary>统一风格的原生窗口组件节点，由 UIStyle 与 WindowChrome 驱动分层外观、标题栏与状态时间轴。</summary>
public unsafe class WindowNode : ComponentNode<AtkComponentWindow, AtkUldComponentDataWindow>
{
    private readonly UIStyle windowStyle;
    private readonly bool    showHeader;

    public WindowNode
    (
        UIStyle? style      = null,
        bool     showHeader = true
    )
    {
        windowStyle      = style ?? UIStyles.Standard;
        this.showHeader  = showHeader;
        NavigationPolicy = NavigationPolicy.Excluded;

        SetInternalComponentType(ComponentType.Window);
        Style = windowStyle;

        var metrics = windowStyle.WindowMetrics;

        NodeFlags = NodeFlags.AnchorTop  |
                    NodeFlags.AnchorLeft |
                    NodeFlags.Visible    |
                    NodeFlags.Enabled    |
                    NodeFlags.EmitsEvents;

        CollisionNode.NodeID = 13;
        CollisionNode.NodeFlags = NodeFlags.AnchorTop    |
                                  NodeFlags.AnchorLeft   |
                                  NodeFlags.Visible      |
                                  NodeFlags.Enabled      |
                                  NodeFlags.Fill         |
                                  NodeFlags.HasCollision |
                                  NodeFlags.EmitsEvents;

        Component->ShowFlags = 1;

        HeaderCollisionNode = new CollisionNode
        {
            Uses     = 2,
            NodeID   = 12,
            Size     = new Vector2(0.0f, metrics.DragHeight),
            Position = Vector2.Zero,
            NodeFlags = NodeFlags.AnchorTop      |
                        NodeFlags.AnchorLeft     |
                        NodeFlags.AnchorRight    |
                        NodeFlags.Enabled        |
                        NodeFlags.HasCollision   |
                        NodeFlags.RespondToMouse |
                        NodeFlags.EmitsEvents,
            IsVisible = showHeader
        };
        HeaderCollisionNode.AttachNode(this);

        Chrome = windowStyle.CreateWindowChrome();
        Chrome.AttachUnderlay(this);

        HeaderContainerNode = new ResNode
        {
            NodeID   = 2,
            Position = metrics.HeaderPosition,
            Size     = new Vector2(0.0f, metrics.HeaderHeight),
            NodeFlags = NodeFlags.AnchorTop   |
                        NodeFlags.AnchorLeft  |
                        NodeFlags.AnchorRight |
                        NodeFlags.Enabled     |
                        NodeFlags.EmitsEvents,
            IsVisible = showHeader
        };
        HeaderContainerNode.AttachNode(this);

        DividingLineNode = new SeparatorNode(SeparatorKind.Header)
        {
            NodeID = 8,
            NodeFlags = NodeFlags.AnchorTop   |
                        NodeFlags.AnchorLeft  |
                        NodeFlags.AnchorRight |
                        NodeFlags.Visible     |
                        NodeFlags.Enabled     |
                        NodeFlags.EmitsEvents
        };
        DividingLineNode.AttachNode(HeaderContainerNode);

        CloseButtonNode = new WindowCloseButtonNode(windowStyle.CloseButton)
        {
            NodeID = 7,
            NodeFlags = NodeFlags.AnchorTop   |
                        NodeFlags.AnchorRight |
                        NodeFlags.Visible     |
                        NodeFlags.Enabled     |
                        NodeFlags.EmitsEvents
        };
        CloseButtonNode.AttachNode(HeaderContainerNode);

        ConfigurationButtonNode = new ButtonNode
        {
            ButtonStyle = ButtonStyle.None,
            NodeID      = 6,
            NodeFlags = NodeFlags.AnchorTop   |
                        NodeFlags.AnchorRight |
                        NodeFlags.Enabled     |
                        NodeFlags.EmitsEvents,
            Texture = windowStyle.ConfigButton,
            Size    = windowStyle.ConfigButton.Size
        };
        ConfigurationButtonNode.AttachNode(HeaderContainerNode);
        ApplyHeaderIconButtonTimelines(ConfigurationButtonNode, windowStyle.HeaderIconButtonAddColor);

        InformationButtonNode = new ButtonNode
        {
            ButtonStyle = ButtonStyle.None,
            NodeID      = 5,
            NodeFlags = NodeFlags.AnchorTop   |
                        NodeFlags.AnchorRight |
                        NodeFlags.Enabled     |
                        NodeFlags.EmitsEvents,
            Texture = windowStyle.HelpButton,
            Size    = windowStyle.HelpButton.Size
        };
        InformationButtonNode.AttachNode(HeaderContainerNode);
        ApplyHeaderIconButtonTimelines(InformationButtonNode, windowStyle.HeaderIconButtonAddColor);

        SubtitleNode = new TextNode
        {
            NodeID        = 4,
            Role          = UITextRole.Subtitle,
            AlignmentType = AlignmentType.Left,
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Visible    |
                        NodeFlags.Enabled    |
                        NodeFlags.EmitsEvents,
            BackgroundColor = Vector4.Zero,
            Size            = new Vector2(46.0f, 20.0f)
        };
        SubtitleNode.AttachNode(HeaderContainerNode);

        TitleNode = new TextNode
        {
            NodeID        = 3,
            Role          = UITextRole.Title,
            AlignmentType = AlignmentType.Left,
            NodeFlags = NodeFlags.AnchorTop  |
                        NodeFlags.AnchorLeft |
                        NodeFlags.Visible    |
                        NodeFlags.Enabled    |
                        NodeFlags.EmitsEvents,
            BackgroundColor = Vector4.Zero,
            Size            = new Vector2(86.0f, 31.0f),
            Position        = metrics.TitlePosition
        };
        TitleNode.AttachNode(HeaderContainerNode);

        Chrome.AttachOverlay(this);

        Data->ShowCloseButton = (byte)(showHeader ?
                                           1 :
                                           0);
        Data->ShowConfigButton = 0;
        Data->ShowHelpButton   = 0;
        Data->ShowHeader = (byte)(showHeader ?
                                      1 :
                                      0);
        Data->Nodes[0] = TitleNode.NodeID;
        Data->Nodes[1] = SubtitleNode.NodeID;
        Data->Nodes[2] = CloseButtonNode.NodeID;
        Data->Nodes[3] = ConfigurationButtonNode.NodeID;
        Data->Nodes[4] = InformationButtonNode.NodeID;
        Data->Nodes[5] = 0;
        Data->Nodes[6] = HeaderContainerNode.NodeID;
        Data->Nodes[7] = 0;

        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 29)
                .AddLabelPair(1,  9,  17)
                .AddLabelPair(10, 19, 18)
                .AddLabelPair(20, 29, 7)
                .EndFrameSet()
                .Build()
        );

        InitializeComponentEvents();
        Size = MinimumSize;
    }

    public WindowChrome Chrome { get; }

    public ButtonBase CloseButtonNode { get; }

    public ButtonNode ConfigurationButtonNode { get; }

    public SeparatorNode DividingLineNode { get; }

    public CollisionNode HeaderCollisionNode { get; }

    public ResNode HeaderContainerNode { get; }

    public ButtonNode InformationButtonNode { get; }

    public TextNode SubtitleNode { get; }

    public TextNode TitleNode { get; }

    public new AtkUnitBase* OwnerAddon
    {
        get => Component->OwnerUnitBase;
        set => Component->OwnerUnitBase = value;
    }

    public ReadOnlySeString Title
    {
        get => TitleNode.String;
        set
        {
            TitleNode.String    = value;
            TitleNode.IsVisible = true;
            UpdateHeaderTextLayout();
        }
    }

    public ReadOnlySeString Subtitle
    {
        get => SubtitleNode.String;
        set
        {
            SubtitleNode.String    = value;
            SubtitleNode.IsVisible = true;
            UpdateHeaderTextLayout();
        }
    }

    public bool ShowCloseButton
    {
        get => CloseButtonNode.IsVisible;
        set => CloseButtonNode.IsVisible = value;
    }

    public bool ShowConfigButton
    {
        get => ConfigurationButtonNode.IsVisible;
        set
        {
            ConfigurationButtonNode.IsVisible = value;
            UpdateHeaderTextLayout();
        }
    }

    public bool ShowHelpButton
    {
        get => InformationButtonNode.IsVisible;
        set
        {
            InformationButtonNode.IsVisible = value;
            UpdateHeaderTextLayout();
        }
    }

    public bool Focused
    {
        get => Chrome.IsFocused;
        set => Chrome.SetFocused(value);
    }

    public override Vector2 MinimumSize =>
        windowStyle.WindowMetrics.MinimumSize + new Vector2(0.0f, HeaderHeight);

    public float HeaderHeight =>
        showHeader ?
            windowStyle.WindowMetrics.HeaderHeight :
            0.0f;

    public Vector2 ContentStartPosition
    {
        get
        {
            var insets = windowStyle.WindowMetrics.ContentInsets;
            return new Vector2(insets.X, insets.Y + HeaderHeight);
        }
    }

    public Vector2 ContentSize
    {
        get
        {
            var insets = windowStyle.WindowMetrics.ContentInsets;
            return Vector2.Max
            (
                Vector2.Zero,
                Size - new Vector2(insets.X + insets.Z, insets.Y + insets.W + HeaderHeight)
            );
        }
    }

    public NodeBase WindowHeaderFocusNode =>
        showHeader ?
            HeaderContainerNode :
            this;

    public void SetTitle
    (
        string  title,
        string? subtitle = null
    )
    {
        Component->SetTitle(title, subtitle ?? string.Empty);
        UpdateHeaderTextLayout();
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        var metrics = windowStyle.WindowMetrics;
        Chrome.UpdateLayout(Size, showHeader);

        HeaderCollisionNode.Position = Vector2.Zero;
        HeaderCollisionNode.Size     = new Vector2(MathF.Max(0.0f, Width), metrics.DragHeight);

        HeaderContainerNode.Position = metrics.HeaderPosition;
        var headerWidth = MathF.Max(0.0f, Width - metrics.HeaderPosition.X);
        HeaderContainerNode.Size = new Vector2(headerWidth, metrics.HeaderHeight);

        CloseButtonNode.Position = new Vector2
        (
            Width                       - metrics.HeaderPosition.X - CloseButtonNode.Width - metrics.CloseButtonOffset.X,
            metrics.CloseButtonOffset.Y - metrics.HeaderPosition.Y
        );
        ConfigurationButtonNode.Position = new Vector2
        (
            Width                        - metrics.HeaderPosition.X - ConfigurationButtonNode.Width - metrics.ConfigButtonOffset.X,
            metrics.ConfigButtonOffset.Y - metrics.HeaderPosition.Y
        );
        InformationButtonNode.Position = new Vector2
        (
            Width                      - metrics.HeaderPosition.X - InformationButtonNode.Width - metrics.HelpButtonOffset.X,
            metrics.HelpButtonOffset.Y - metrics.HeaderPosition.Y
        );

        var lineLeft = metrics.TitlePosition.X > 0.0f ?
                           metrics.HeaderSeparatorRightInset :
                           0.0f;
        var lineWidth = MathF.Max(0.0f, headerWidth - lineLeft - metrics.HeaderSeparatorRightInset);
        DividingLineNode.Position = new Vector2(lineLeft, metrics.HeaderSeparatorOffsetY);
        DividingLineNode.Width    = lineWidth;

        UpdateHeaderTextLayout();
    }

    private void UpdateHeaderTextLayout()
    {
        var metrics   = windowStyle.WindowMetrics;
        var leftEdge  = metrics.TitlePosition.X;
        var rightEdge = CloseButtonNode.X;

        if (ConfigurationButtonNode.IsVisible)
            rightEdge = MathF.Min(rightEdge, ConfigurationButtonNode.X);

        if (InformationButtonNode.IsVisible)
            rightEdge = MathF.Min(rightEdge, InformationButtonNode.X);

        var rightLimit     = rightEdge - 8.0f;
        var availableWidth = MathF.Max(0.0f, rightLimit - leftEdge);
        var titleDrawWidth = TitleNode.GetTextDrawSize().X;
        var subtitleWidth  = MathF.Min(SubtitleNode.GetTextDrawSize().X, availableWidth * 0.5f);
        var titleWidth     = MathF.Max(0.0f, availableWidth - subtitleWidth);

        TitleNode.Position    = metrics.TitlePosition;
        TitleNode.Size        = new Vector2(MathF.Max(titleWidth, titleDrawWidth), MathF.Max(24.0f, metrics.HeaderHeight - metrics.TitlePosition.Y));
        SubtitleNode.Position = new Vector2(leftEdge + MathF.Min(titleDrawWidth + 8.0f, titleWidth), metrics.SubtitleOffsetY);
        SubtitleNode.Size     = new Vector2(MathF.Max(0.0f, rightLimit - SubtitleNode.X), 20.0f);
    }

    private static void ApplyHeaderIconButtonTimelines
    (
        ButtonNode button,
        Vector3    baseAddColor
    )
    {
        var hoverAddColor = Vector3.Min(baseAddColor + new Vector3(60.0f), new Vector3(255.0f));
        button.ImageNode.AddColor = baseAddColor / 255.0f;

        button.AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 59)
                .AddLabelPair(1,  9,  1)
                .AddLabelPair(10, 19, 2)
                .AddLabelPair(20, 29, 3)
                .AddLabelPair(30, 39, 7)
                .AddLabelPair(40, 49, 6)
                .AddLabelPair(50, 59, 4)
                .EndFrameSet()
                .Build()
        );

        button.ImageNode.AddTimeline
        (
            new TimelineBuilder()
                .AddFrameSetWithFrame(1, 9, 1, Vector2.Zero, 230, baseAddColor, new Vector3(100.0f))
                .BeginFrameSet(10, 19)
                .AddFrame(10, Vector2.Zero, 230, baseAddColor,  new Vector3(100.0f))
                .AddFrame(12, Vector2.Zero, 255, hoverAddColor, new Vector3(100.0f))
                .EndFrameSet()
                .AddFrameSetWithFrame(20, 29, 20, new Vector2(0.0f, 1.0f), 255, hoverAddColor, new Vector3(100.0f))
                .AddFrameSetWithFrame(30, 39, 30, Vector2.Zero,            150, baseAddColor,  new Vector3(60.0f))
                .AddFrameSetWithFrame(40, 49, 40, Vector2.Zero,            255, hoverAddColor, new Vector3(100.0f))
                .BeginFrameSet(50, 59)
                .AddFrame(50, Vector2.Zero, 255, hoverAddColor, new Vector3(100.0f))
                .AddFrame(52, Vector2.Zero, 230, baseAddColor,  new Vector3(100.0f))
                .EndFrameSet()
                .Build()
        );
    }
}
