using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using Lumina.Text;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.BaseTypes;

public unsafe partial class NodeBase
{
    private bool tooltipEventsRegistered;

    private AtkTooltipType tooltipType = AtkTooltipType.None;

    /// <summary>
    ///     Gets or sets the Text Tooltip for this node.
    /// </summary>
    /// <remarks>
    ///     If tooltip is set after the node is attached, a collision update will be required.
    /// </remarks>
    public virtual ReadOnlySeString TextTooltip
    {
        get;
        set
        {
            if (field.IsEmpty && value.IsEmpty) return;
            if (field == value) return;

            if (!value.IsEmpty)
            {
                TryRegisterTooltipEvents();
                tooltipType |= AtkTooltipType.Text;
            }
            else
                tooltipType &= ~AtkTooltipType.Text;

            NotifyCollisionListChanged();

            field = value;
            UpdateTooltip();
        }
    }

    /// <summary>
    ///     获取或设置技能悬浮提示的详情类别。
    /// </summary>
    public virtual DetailKind ActionTooltipKind
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            UpdateTooltip();
        }
    } = DetailKind.Action;

    public virtual uint ActionTooltip
    {
        get;
        set
        {
            if (field == value)
                return;

            if (value is not 0)
            {
                TryRegisterTooltipEvents();
                tooltipType |= AtkTooltipType.Action;
            }
            else
                tooltipType &= ~AtkTooltipType.Action;

            NotifyCollisionListChanged();

            field = value;
            UpdateTooltip();
        }
    }

    /// <summary>
    ///     同时设置技能悬浮提示的编号与详情类别。
    /// </summary>
    public void SetActionTooltip
    (
        uint       actionID,
        DetailKind kind = DetailKind.Action
    )
    {
        ActionTooltipKind = kind;
        ActionTooltip     = actionID;
    }

    /// <summary>
    ///     Gets or sets the Action Tooltip for this node. Uses ItemId.
    /// </summary>
    /// <remarks>
    ///     If tooltip is set after the node is attached, a collision update will be required.
    /// </remarks>
    public virtual uint ItemTooltip
    {
        get;
        set
        {
            if (field == value) return;

            if (value is not 0)
            {
                TryRegisterTooltipEvents();
                tooltipType |= AtkTooltipType.Item;
            }
            else
                tooltipType &= ~AtkTooltipType.Item;

            NotifyCollisionListChanged();

            field = value;
            UpdateTooltip();
        }
    }

    /// <summary>
    ///     获取或设置背包槽位物品的悬浮提示。
    /// </summary>
    public virtual InventoryItemTooltip? InventoryItemTooltip
    {
        get;
        set
        {
            if (field == value) return;

            if (value is not null)
            {
                TryRegisterTooltipEvents();
                tooltipType |= AtkTooltipType.Item;
            }
            else
                tooltipType &= ~AtkTooltipType.Item;

            NotifyCollisionListChanged();

            field = value;
            UpdateTooltip();
        }
    }

    /// <summary>
    ///     获取或设置子类是否已自行注册悬浮提示事件。
    /// </summary>
    protected bool TooltipRegistered { get; set; }

    /// <summary>
    ///     Triggers this nodes tooltip to show, prioritizing Text -> Action -> Item tooltips in that order, only one tooltip
    ///     will show.
    /// </summary>
    public virtual void ShowTooltip()
    {
        if (ParentAddon is null) return; // Shouldn't be possible
        if (tooltipType is AtkTooltipType.None) return;

        using var _            = SeStringBuilder.Rent(out var builder);
        using var stringBuffer = new RentedAtkValues(1);
        if (!TextTooltip.IsEmpty)
            stringBuffer[0].SetManagedString(builder.Append(TextTooltip).GetViewAsSpan());

        var tooltipArgs = new AtkTooltipManager.AtkTooltipArgs();

        if (tooltipType.HasFlag(AtkTooltipType.Text))
        {
            tooltipArgs.TextArgs.AtkArrayType = 0;
            tooltipArgs.TextArgs.Text         = stringBuffer[0].String;
        }

        if (tooltipType.HasFlag(AtkTooltipType.Action))
        {
            tooltipArgs.ActionArgs.Flags = 1;
            tooltipArgs.ActionArgs.Kind  = ActionTooltipKind;
            tooltipArgs.ActionArgs.Id    = (int)ActionTooltip;
        }

        if (tooltipType.HasFlag(AtkTooltipType.Item) && InventoryItemTooltip is { } inventoryTooltip)
        {
            tooltipArgs.ItemArgs.Kind          = DetailKind.InventoryItem;
            tooltipArgs.ItemArgs.InventoryType = inventoryTooltip.Inventory;
            tooltipArgs.ItemArgs.Slot          = inventoryTooltip.Slot;
            tooltipArgs.ItemArgs.BuyQuantity   = -1;
            tooltipArgs.ItemArgs.Flag1         = 0;
        }
        else if (tooltipType.HasFlag(AtkTooltipType.Item) && InventoryItemTooltip is null)
        {
            tooltipArgs.ItemArgs.Kind        = DetailKind.Item;
            tooltipArgs.ItemArgs.ItemId      = (int)ItemTooltip;
            tooltipArgs.ItemArgs.BuyQuantity = -1;
            tooltipArgs.ItemArgs.Flag1       = 0;
        }

        AtkStage.Instance()->TooltipManager.ShowTooltip(tooltipType, ParentAddon->Id, this, &tooltipArgs);
    }

    /// <summary>
    ///     立即显示指定文本的悬浮提示。
    /// </summary>
    public void ShowTextTooltip
    (
        ReadOnlySeString tooltip
    )
    {
        if (ParentAddon is null ||
            tooltip.IsEmpty)
            return;

        AtkStage.Instance()->TooltipManager.ShowTooltip(ParentAddon->Id, null, tooltip);
    }

    /// <summary>
    ///     Hides any tooltip active for the addon this node is attached to.
    /// </summary>
    /// <remarks>
    ///     You could potentially close a tooltip the game itself is showing you via this method, exercise caution.
    /// </remarks>
    public void HideTooltip()
    {
        if (ParentAddon is null) return;

        AtkStage.Instance()->TooltipManager.HideTooltip(ParentAddon->Id);
    }

    private void TryRegisterTooltipEvents()
    {
        if (tooltipEventsRegistered ||
            TooltipRegistered)
            return;

        AddEvent(AtkEventType.MouseOver, ShowTooltip);
        AddEvent(AtkEventType.MouseOut,  HideTooltip);

        if (this is not ComponentNode)
            AddNodeFlags(NodeFlags.HasCollision);

        tooltipEventsRegistered = true;
    }

    private void UnregisterTooltipEvents()
    {
        if (tooltipEventsRegistered)
        {
            RemoveEvent(AtkEventType.MouseOver, ShowTooltip);
            RemoveEvent(AtkEventType.MouseOut,  HideTooltip);
            tooltipEventsRegistered = false;
        }
    }

    private void NotifyCollisionListChanged()
    {
        if (ParentAddon is null)
            return;

        if (NativeAddon.TryGetByPointer(ParentAddon, out var ownerAddon))
            ownerAddon.MarkNativeNodeListsDirty(false);
        else
            ParentAddon->UpdateCollisionNodeList(false);
    }

    private void UpdateTooltip()
    {
        if (AtkStage.Instance()->TooltipManager.TargetNode != ResNode)
            return;

        HideTooltip();
        ShowTooltip();
    }
}
