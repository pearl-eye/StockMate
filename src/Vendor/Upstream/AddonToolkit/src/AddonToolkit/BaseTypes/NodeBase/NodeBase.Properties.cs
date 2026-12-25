using Dalamud.Interface;
using FFXIVClientStructs.FFXIV.Common.Math;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Interfaces;
using FFXIVClientStructs.Expansion.FFXIV.Component.GUI;
using Bounds = AddonToolkit.Classes.Bounds;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    private bool isInsideSizeChanged;

    private bool? hasRespondToMouse;

    internal bool SuppressParentLayoutNotification { get; set; }

    /// <summary>
    ///     Gets or sets the nodes X position relative to its parent node.
    /// </summary>
    public virtual float X
    {
        get => ResNode->GetXFloat();
        set => ResNode->SetXFloat(value);
    }

    /// <summary>
    ///     Gets or sets the nodes Y position relative to its parent node.
    /// </summary>
    public virtual float Y
    {
        get => ResNode->GetYFloat();
        set => ResNode->SetYFloat(value);
    }

    /// <summary>
    ///     Gets or sets the nodes position relative to its parent node.
    /// </summary>
    public virtual Vector2 Position
    {
        get => ResNode->Position;
        set => ResNode->Position = value;
    }

    /// <summary>
    ///     Gets or sets the nodes ScreenX position.
    /// </summary>
    /// <remarks>
    ///     Setting this doesn't seem to do anything.
    /// </remarks>
    public virtual float ScreenX
    {
        get => ResNode->ScreenX;
        set => ResNode->ScreenX = value;
    }

    /// <summary>
    ///     Gets or sets the nodes ScreenY position.
    /// </summary>
    /// <remarks>
    ///     Setting this doesn't seem to do anything.
    /// </remarks>
    public virtual float ScreenY
    {
        get => ResNode->ScreenY;
        set => ResNode->ScreenY = value;
    }

    /// <summary>
    ///     Gets the nodes screen position.
    /// </summary>
    public virtual Vector2 ScreenPosition
        => ResNode->ScreenPosition;

    /// <summary>
    ///     Gets or sets this nodes Width.
    /// </summary>
    /// <remarks>
    ///     Triggers <see cref="OnSizeChanged" />.
    /// </remarks>
    public virtual float Width
    {
        get => ResNode->GetWidth();
        set
        {
            if (value < 0)
                return;

            var newWidth = (ushort)value;

            if (ResNode->GetWidth() == newWidth)
                return;

            ResNode->SetWidth(newWidth);
            NotifySizeChanged();
        }
    }

    /// <summary>
    ///     Gets or sets this nodes Height.
    /// </summary>
    /// <remarks>
    ///     Triggers <see cref="OnSizeChanged" />
    /// </remarks>
    public virtual float Height
    {
        get => ResNode->GetHeight();
        set
        {
            if (value < 0)
                return;

            var newHeight = (ushort)value;

            if (ResNode->GetHeight() == newHeight)
                return;

            ResNode->SetHeight(newHeight);
            NotifySizeChanged();
        }
    }

    /// <summary>
    ///     Gets or sets this nodes Size.
    /// </summary>
    /// <remarks>
    ///     Triggers <see cref="OnSizeChanged" />
    /// </remarks>
    public virtual Vector2 Size
    {
        get => ResNode->Size;
        set
        {
            if (value.X < 0 ||
                value.Y < 0)
                return;

            var newWidth  = (ushort)value.X;
            var newHeight = (ushort)value.Y;

            if (ResNode->GetWidth()  == newWidth &&
                ResNode->GetHeight() == newHeight)
                return;

            ResNode->SetWidth(newWidth);
            ResNode->SetHeight(newHeight);
            NotifySizeChanged();
        }
    }

    public virtual Vector2 PreferredSize => Size;

    public virtual Vector2 MinimumSize => Vector2.Zero;

    /// <summary>
    ///     Gets this node's bounds.
    /// </summary>
    public Bounds Bounds => new()
    {
        TopLeft     = ResNode->Position,
        BottomRight = ResNode->Position + ResNode->Size
    };

    /// <summary>
    ///     Gets this node's center point.
    /// </summary>
    public Vector2 Center
        => ResNode->Center;

    /// <summary>
    ///     Gets or sets this node's scale in the X direction.
    /// </summary>
    public virtual float ScaleX
    {
        get => ResNode->GetScaleX();
        set
        {
            if (ResNode->GetScaleX().Equals(value))
                return;

            ResNode->SetScaleX(value);
            NotifyParentLayoutInvalidated();
        }
    }

    /// <summary>
    ///     Gets or sets this node's scale in the Y direction.
    /// </summary>
    public virtual float ScaleY
    {
        get => ResNode->GetScaleY();
        set
        {
            if (ResNode->GetScaleY().Equals(value))
                return;

            ResNode->SetScaleY(value);
            NotifyParentLayoutInvalidated();
        }
    }

    /// <summary>
    ///     Gets or sets this node's scale.
    /// </summary>
    public virtual Vector2 Scale
    {
        get => ResNode->Scale;
        set
        {
            if (ResNode->Scale == value)
                return;

            ResNode->Scale = value;
            NotifyParentLayoutInvalidated();
        }
    }

    /// <summary>
    ///     Gets or sets this nodes rotation <em>in Radians</em>.
    /// </summary>
    public virtual float Rotation
    {
        get => ResNode->GetRotation();
        set => ResNode->SetRotation(value);
    }

    /// <summary>
    ///     Gets or sets this nodes rotation in degrees.
    /// </summary>
    public virtual float RotationDegrees
    {
        get => ResNode->RotationDegrees;
        set => ResNode->RotationDegrees = value;
    }

    /// <summary>
    ///     Gets or sets this node's origin's X position.
    /// </summary>
    /// <remarks>
    ///     This is used as the reference position for animations.
    /// </remarks>
    public virtual float OriginX
    {
        get => ResNode->OriginX;
        set => ResNode->OriginX = value;
    }

    /// <summary>
    ///     Gets or sets this node's origin's Y position.
    /// </summary>
    /// <remarks>
    ///     This is used as the reference position for animations.
    /// </remarks>
    public virtual float OriginY
    {
        get => ResNode->OriginY;
        set => ResNode->OriginY = value;
    }

    /// <summary>
    ///     Gets or sets this node's origin.
    /// </summary>
    /// <remarks>
    ///     This is used as the reference position for animations.
    /// </remarks>
    public virtual Vector2 Origin
    {
        get => ResNode->Origin;
        set => ResNode->Origin = value;
    }

    /// <summary>
    ///     获取或设置节点是否可见；隐藏时自动屏蔽鼠标响应标志并在显示时恢复。
    /// </summary>
    public virtual bool IsVisible
    {
        get => ResNode->NodeFlags.HasFlag(NodeFlags.Visible);
        set
        {
            var previousVisible = ResNode->NodeFlags.HasFlag(NodeFlags.Visible);
            ResNode->ToggleVisibility(value);

            if (!value &&
                AtkStage.Instance()->TooltipManager.TargetNode == ResNode)
                HideTooltip();

            if (previousVisible != value)
            {
                if (!value)
                {
                    hasRespondToMouse  ??= ResNode->NodeFlags.HasFlag(NodeFlags.RespondToMouse);
                    ResNode->NodeFlags &=  ~NodeFlags.RespondToMouse;
                }
                else
                {
                    if (hasRespondToMouse == true)
                        ResNode->NodeFlags |= NodeFlags.RespondToMouse;

                    hasRespondToMouse = null;
                }

                NotifyParentLayoutInvalidated();
                NotifyNavigationDirty();
            }
        }
    }

    /// <summary>
    ///     Gets or sets the nodes flags.
    /// </summary>
    public NodeFlags NodeFlags
    {
        get
        {
            var flags = ResNode->NodeFlags;

            if (!flags.HasFlag(NodeFlags.Visible) &&
                hasRespondToMouse is { } shouldRespond)
            {
                flags = shouldRespond ?
                            flags | NodeFlags.RespondToMouse :
                            flags & ~NodeFlags.RespondToMouse;
            }

            return flags;
        }
        set
        {
            if (!value.HasFlag(NodeFlags.Visible))
            {
                hasRespondToMouse  = value.HasFlag(NodeFlags.RespondToMouse);
                ResNode->NodeFlags = value & ~NodeFlags.RespondToMouse;
                return;
            }

            hasRespondToMouse  = null;
            ResNode->NodeFlags = value;
        }
    }

    /// <summary>
    ///     Gets or sets this nodes Color.
    /// </summary>
    /// <remarks>
    ///     Expected value ranges are from 0.0f to 1.0f.
    /// </remarks>
    public virtual Vector4 Color
    {
        get => ResNode->ColorVector;
        set
        {
            ColorID              = null;
            ResNode->ColorVector = value;
        }
    }

    /// <summary>
    ///     Gets or sets this nodes Color via HSVA.
    /// </summary>
    /// <remarks>
    ///     Due to converting to and from HSVA there may be some error.
    /// </remarks>
    public virtual ColorHelpers.HsvaColor ColorHsva
    {
        get => ResNode->ColorHsva;
        set
        {
            ColorID            = null;
            ResNode->ColorHsva = value;
        }
    }

    /// <summary>
    ///     Gets or sets this nodes Alpha value.
    /// </summary>
    /// <remarks>
    ///     Expected value ranges are from 0.0f to 1.0f.
    /// </remarks>
    public virtual float Alpha
    {
        get => ResNode->Color.A / 255.0f;
        set => ResNode->SetAlpha((byte)(Math.Clamp(value, 0.0f, 1.0f) * 255.0f));
    }

    /// <summary>
    ///     Gets or sets this node's AddColor.
    /// </summary>
    /// <remarks>
    ///     Expected value ranges from 0.0f to 1.0f.
    /// </remarks>
    public virtual Vector3 AddColor
    {
        get => ResNode->AddColor;
        set => ResNode->AddColor = value;
    }

    /// <summary>
    ///     Gets or sets this node's AddColor via HSVA.
    /// </summary>
    /// <remarks>
    ///     Due to converting to and from HSVA there may be some error.
    /// </remarks>
    public virtual ColorHelpers.HsvaColor AddColorHsva
    {
        get => ResNode->AddColorHsva;
        set => ResNode->AddColorHsva = value;
    }

    /// <summary>
    ///     Gets or sets this node's MultiplyColor.
    /// </summary>
    /// <remarks>
    ///     Expected value ranges from 0.0f to 1.0f.
    /// </remarks>
    public virtual Vector3 MultiplyColor
    {
        get => ResNode->MultiplyColor;
        set => ResNode->MultiplyColor = value;
    }

    /// <summary>
    ///     Gets or sets this node's MultiplyColor via HSVA.
    /// </summary>
    /// <remarks>
    ///     Due to converting to and from HSVA there may be some error.
    /// </remarks>
    public virtual ColorHelpers.HsvaColor MultiplyColorHsva
    {
        get => ResNode->MultiplyColorHsva;
        set => ResNode->MultiplyColorHsva = value;
    }

    /// <summary>
    ///     Gets or sets this nodes id.
    /// </summary>
    public uint NodeID
    {
        get => ResNode->NodeId;
        set => ResNode->NodeId = value;
    }

    /// <summary>
    ///     Gets or sets this node's DrawFlags.
    /// </summary>
    public virtual DrawFlags DrawFlags
    {
        get => (DrawFlags)ResNode->DrawFlags;
        set => ResNode->DrawFlags = ((uint)value        & 0b1111_1111_1111_1100_0000_0011_1111_1111) |
                                    (ResNode->DrawFlags & 0b0000_0000_0000_0011_1111_1100_0000_0000);
    }

    /// <summary>
    ///     Gets or sets this node's ClipCount.
    /// </summary>
    public virtual int ClipCount
    {
        get => (int)((ResNode->DrawFlags & 0b0000_0000_0000_0011_1111_1100_0000_0000) >> 10);
        set => ResNode->DrawFlags = (uint)((value << 10) & 0b0000_0000_0000_0011_1111_1100_0000_0000) |
                                    (ResNode->DrawFlags & 0b1111_1111_1111_1100_0000_0011_1111_1111);
    }

    /// <summary>
    ///     Gets or sets this nodes Priority.
    /// </summary>
    public int Priority
    {
        get => ResNode->GetPriority();
        set => ResNode->SetPriority((ushort)value);
    }

    /// <summary>
    ///     Gets this nodes child count.
    /// </summary>
    public virtual int ChildCount
        => ResNode->ChildCount;

    /// <summary>
    ///     Gets or sets this nodes transform value.
    /// </summary>
    public Matrix2x2 Transform
    {
        get => ResNode->Transform;
        set => ResNode->Transform = value;
    }

    internal void SyncHiddenRespondToMouse()
    {
        if (IsVisible || !ResNode->NodeFlags.HasFlag(NodeFlags.RespondToMouse))
            return;

        hasRespondToMouse  =  true;
        ResNode->NodeFlags &= ~NodeFlags.RespondToMouse;
    }

    /// <summary>
    ///     Add the specified draw flags to this node's DrawFlags.
    /// </summary>
    public void AddDrawFlags
    (
        params DrawFlags[] flags
    )
    {
        foreach (var flag in flags)
            DrawFlags |= flag;
    }

    /// <summary>
    ///     Removes the specified draw flags from this node's DrawFlags.
    /// </summary>
    public void RemoveDrawFlags
    (
        params DrawFlags[] flags
    )
    {
        foreach (var flag in flags)
            DrawFlags &= ~flag;
    }

    /// <summary>
    ///     Add the specified node flags to this node's NodeFlags.
    /// </summary>
    /// <param name="flags"></param>
    public void AddNodeFlags
    (
        params NodeFlags[] flags
    )
    {
        foreach (var flag in flags)
            NodeFlags |= flag;
    }

    /// <summary>
    ///     Remove the specified node flags from this node's NodeFlags.
    /// </summary>
    public void RemoveNodeFlags
    (
        params NodeFlags[] flags
    )
    {
        foreach (var flag in flags)
            NodeFlags &= ~flag;
    }

    /// <summary>
    ///     Marks this node and all of its children as dirty causing the game to update them next frame.
    /// </summary>
    public void MarkDirty()
    {
        foreach (var child in GetAllChildren(this))
            child.ResNode->AddDrawFlag(DrawFlags.IsDirty);
        ResNode->AddDrawFlag(DrawFlags.IsDirty);
    }

    /// <summary>
    ///     Check collision with this node using short-value coords.
    /// </summary>
    public bool CheckCollision
    (
        short x,
        short y,
        bool  inclusive = true
    )
        => ResNode->CheckCollision(x, y, inclusive);

    /// <summary>
    ///     Check collision with this node using short-value coords.
    /// </summary>
    public bool CheckCollision
    (
        Vector2 position,
        bool    inclusive = true
    )
        => ResNode->CheckCollision((short)position.X, (short)position.Y, inclusive);

    /// <summary>
    ///     Check collision with this node using coords read from a AtkEventData object.
    /// </summary>
    public bool CheckCollision
    (
        AtkEventData* eventData,
        bool          inclusive = true
    )
        => ResNode->CheckCollision(eventData, inclusive);

    /// <summary>
    ///     Action that is invoked whenever this node's size is changed.
    /// </summary>
    public Action? OnSizeUpdated { get; set; }

    /// <summary>
    ///     Overridable function that is called whenever this node's size is changed.
    /// </summary>
    protected virtual void OnSizeChanged() { }

    private void NotifySizeChanged()
    {
        if (isInsideSizeChanged)
            return;

        isInsideSizeChanged = true;

        try
        {
            OnSizeChanged();
            OnSizeUpdated?.Invoke();
        }
        finally
        {
            isInsideSizeChanged = false;
        }

        NotifyParentLayoutInvalidated();
    }

    internal void NotifyParentLayoutInvalidated()
    {
        if (SuppressParentLayoutNotification ||
            IsDisposed)
            return;

        if (ParentNode is IChildLayoutObserver observer)
            observer.OnChildLayoutInvalidated(this);
    }
}
