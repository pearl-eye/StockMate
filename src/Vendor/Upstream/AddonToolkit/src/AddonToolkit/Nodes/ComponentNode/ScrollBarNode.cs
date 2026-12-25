using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using AddonToolkit.Internal.Parts;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

/// <summary>
///     游戏原生滚动条组件节点实现。
/// </summary>
public unsafe class ScrollBarNode : ComponentNode<AtkComponentScrollBar, AtkUldComponentDataScrollBar>
{
    /// <summary>
    ///     创建滚动条节点。
    /// </summary>
    public ScrollBarNode()
    {
        SetInternalComponentType(ComponentType.ScrollBar);
        NavigationPolicy = NavigationPolicy.Excluded;

        BackgroundButtonNode = new ScrollBarBackgroundButtonNode
        {
            Size = new Vector2(8.0f, 306.0f)
        };
        BackgroundButtonNode.AttachNode(this);

        ForegroundButtonNode = new ScrollBarForegroundButtonNode
        {
            Size = new Vector2(8.0f, 306.0f)
        };
        ForegroundButtonNode.AttachNode(this);

        Data->Nodes[0] = ForegroundButtonNode.NodeID;
        Data->Nodes[1] = 0;
        Data->Nodes[2] = 0;
        Data->Nodes[3] = BackgroundButtonNode.NodeID;

        Data->Vertical = 1;
        Data->Margin   = 0;

        InitializeComponentEvents();

        Component->MouseDownScreenPos = 0;
        Component->MouseWheelSpeed    = DEFAULT_SCROLL_SPEED;

        AddEvent(AtkEventType.ValueUpdate, UpdateHandler);
    }

    internal ScrollBarBackgroundButtonNode BackgroundButtonNode { get; }

    internal ScrollBarForegroundButtonNode ForegroundButtonNode { get; }

    /// <summary>
    ///     滚动位置发生变化时触发的回调。
    /// </summary>
    public Action<int>? OnValueChanged { get; set; }

    /// <summary>
    ///     获取当前内容可滚动的最大位置。
    /// </summary>
    public int ScrollMaxPosition =>
        Component->ScrollMaxPosition;

    /// <summary>
    ///     获取或设置当前滚动位置，并驱动原生组件同步内容与滑块位置。
    /// </summary>
    public float ScrollPosition
    {
        get => Component->ScrollPosition;
        set
        {
            var clamped = Math.Clamp((int)value, 0, Math.Max(Component->ScrollMaxPosition, 0));
            Component->SetScrollPosition(clamped);
        }
    }

    /// <summary>
    ///     获取或设置单次滚轮滚动的像素步长，默认为 24 像素。
    /// </summary>
    public int ScrollSpeed
    {
        get => Component->MouseWheelSpeed;
        set => Component->MouseWheelSpeed = (short)value;
    }

    /// <summary>
    ///     获取或设置是否为水平滚动模式。
    /// </summary>
    public bool IsHorizontalMode
    {
        get => !Component->IsVertical;
        set
        {
            if (IsHorizontalMode == value)
                return;

            Data->Vertical = (byte)(value ?
                                        0 :
                                        1);

            Component->IsVertical            = !value;
            Component->IsInputVertical       = !value;
            Component->IsThumbLengthVertical = !value;

            ForegroundButtonNode.IsHorizontalMode = value;
            UpdateScrollParams();
        }
    }

    /// <summary>
    ///     获取或设置滚动条的显示策略，默认为超出时自动显示。
    /// </summary>
    public ScrollBarVisibility Visibility
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            UpdateChildVisibility(Component->EmptyLength is not 0);
        }
    } = ScrollBarVisibility.Auto;

    /// <summary>
    ///     获取或设置滚动条是否响应鼠标滚轮事件。
    /// </summary>
    public bool IsAcceptingMouseWheelEvents
    {
        get => Component->IsAcceptingMouseWheelEvents;
        set => Component->IsAcceptingMouseWheelEvents = value;
    }

    /// <summary>
    ///     绑定滚动内容节点及其碰撞视口节点。
    /// </summary>
    public void SetContentNodes
    (
        NodeBase      contentNode,
        CollisionNode collisionNode
    )
    {
        Component->SetContentNode(contentNode, collisionNode);
        UpdateScrollParams();
    }

    /// <summary>
    ///     依据已绑定的内容节点与碰撞视口节点重新计算滚动参数。
    /// </summary>
    public void UpdateScrollParams()
    {
        if (Component->ContentNode is null ||
            Component->ContentCollisionNode is null)
            return;

        UpdateScrollParams
        (
            IsHorizontalMode ?
                Component->ContentCollisionNode->Width :
                Component->ContentCollisionNode->Height,
            IsHorizontalMode ?
                Component->ContentNode->Width :
                Component->ContentNode->Height
        );
    }

    /// <summary>
    ///     依据视口长度与内容总长度重新计算滚动参数。
    /// </summary>
    public void UpdateScrollParams
    (
        float barLength,
        float offScreenLength
    ) =>
        UpdateScrollParams((int)barLength, (int)offScreenLength);

    /// <summary>
    ///     依据视口长度与内容总长度重新计算滑块尺寸、范围与可见状态。
    /// </summary>
    public void UpdateScrollParams
    (
        int barLength,
        int offScreenLength
    )
    {
        if (barLength       <= 0 ||
            offScreenLength <= 0)
        {
            Component->ScrollbarLength            = (short)Math.Max(barLength, 0);
            Component->ScrollMaxPosition          = 0;
            Component->ContentNodeOffScreenLength = 0;
            Component->EmptyLength                = 0;
            Component->ScrollPosition             = 0;
            Component->PendingScrollPosition      = 0;
            ForegroundButtonNode.Position         = Vector2.Zero;
            ResetContentOffset();

            if (IsEnabled)
                Component->SetEnabledState(false);

            UpdateChildVisibility(false);
            return;
        }

        var distance = Math.Max(offScreenLength - barLength, 0);
        int thumbLength;

        if (distance > 0)
        {
            var minThumb = Math.Min(barLength, MIN_THUMB_LENGTH);
            var rawThumb = (int)((float)barLength / offScreenLength * barLength);
            thumbLength = Math.Clamp(rawThumb, minThumb, Math.Max(1, barLength - 1));
        }
        else
            thumbLength = barLength;

        var emptyLength = Math.Max(barLength - thumbLength, 0);

        Component->ScrollbarLength            = (short)barLength;
        Component->ScrollMaxPosition          = distance;
        Component->ContentNodeOffScreenLength = (short)Math.Min(distance, short.MaxValue);
        Component->EmptyLength                = emptyLength;

        if (IsHorizontalMode)
            ForegroundButtonNode.Width = thumbLength;
        else
            ForegroundButtonNode.Height = thumbLength;

        if (distance is 0 ||
            emptyLength is 0)
        {
            Component->ScrollPosition        = 0;
            Component->PendingScrollPosition = 0;
            ForegroundButtonNode.Position    = Vector2.Zero;
            ResetContentOffset();
        }
        else
        {
            var clamped = Math.Clamp(Component->ScrollPosition, 0, distance);

            Component->PendingScrollPosition = Math.Clamp(Component->PendingScrollPosition, 0, distance);

            if (Component->ScrollPosition != clamped)
                Component->SetScrollPosition(clamped);

            var thumbOffset = (float)clamped / distance * emptyLength;

            if (IsHorizontalMode)
                ForegroundButtonNode.X = thumbOffset;
            else
                ForegroundButtonNode.Y = thumbOffset;

            SetContentOffset(Component->ContentNodeOffset - clamped);
        }

        var enabledState = distance    > 0 &&
                           emptyLength > 0;

        if (IsEnabled != enabledState)
            Component->SetEnabledState(enabledState);

        UpdateChildVisibility(enabledState);
    }

    /// <inheritdoc />
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        BackgroundButtonNode.Size             = Size;
        ForegroundButtonNode.IsHorizontalMode = IsHorizontalMode;
        ForegroundButtonNode.Size             = Size;
        UpdateScrollParams();
    }

    private void UpdateHandler() =>
        OnValueChanged?.Invoke(Component->PendingScrollPosition);

    private void ResetContentOffset() =>
        SetContentOffset(Component->ContentNodeOffset);

    private void SetContentOffset(float offset)
    {
        if (Component->ContentNode is null)
            return;

        if (IsHorizontalMode)
            Component->ContentNode->SetPositionFloat(offset, Component->ContentNode->Y);
        else
            Component->ContentNode->SetPositionFloat(Component->ContentNode->X, offset);
    }

    private void UpdateChildVisibility(bool enabledState)
    {
        var isVisible = Visibility switch
        {
            ScrollBarVisibility.Always => true,
            ScrollBarVisibility.Hidden => false,
            _                          => enabledState
        };

        IsVisible                                    = isVisible;
        BackgroundButtonNode.IsVisible               = isVisible;
        ForegroundButtonNode.IsVisible               = isVisible;
        ForegroundButtonNode.ButtonTexture.IsVisible = isVisible;
    }

    #region 常量

    private const short DEFAULT_SCROLL_SPEED = 24;
    private const int   MIN_THUMB_LENGTH     = 16;

    #endregion
}
