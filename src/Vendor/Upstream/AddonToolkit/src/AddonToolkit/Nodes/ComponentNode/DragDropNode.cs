using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using AddonToolkit.Timelines;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Lumina.Text;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

public unsafe class DragDropNode : ComponentNode<AtkComponentDragDrop, AtkUldComponentDataDragDrop>
{
    public DragDropNode()
    {
        SetInternalComponentType(ComponentType.DragDrop);
        TooltipRegistered = true;

        DragDropBackgroundNode = new ImageNode
        {
            NodeID    = 3,
            Size      = new Vector2(DRAG_DROP_BACKGROUND_SIZE),
            WrapMode  = WrapMode.Tile,
            NodeFlags = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.EmitsEvents
        };
        DragDropBackgroundNode.TryLoadULDPart(ACTION_BAR_ULD, DRAG_TARGET_PART_LIST_ID, 0, false);
        DragDropBackgroundNode.AttachNode(this);

        IconNode = new IconNode
        {
            NodeID    = 2,
            NodeFlags = NodeFlags.Visible | NodeFlags.Enabled | NodeFlags.EmitsEvents
        };
        IconNode.AttachNode(this);

        BuildTimelines();

        Data->Nodes[0] = IconNode.NodeID;

        AcceptedType = DragDropType.Everything;
        Payload      = new DragDropPayload();

        InitializeComponentEvents();

        IconNode.IsVisible = false;

        AddEvent(AtkEventType.DragDropBegin,         DragDropBeginHandler);
        AddEvent(AtkEventType.DragDropEnd,           DragDropEndHandler);
        AddEvent(AtkEventType.DragDropInsertAttempt, DragDropInsertAttemptHandler);
        AddEvent(AtkEventType.DragDropInsert,        DragDropInsertHandler);
        AddEvent(AtkEventType.DragDropDiscard,       DragDropDiscardHandler);
        AddEvent(AtkEventType.DragDropClick,         DragDropClickHandler);
        AddEvent(AtkEventType.DragDropRollOver,      DragDropRollOverHandler);
        AddEvent(AtkEventType.DragDropRollOut,       DragDropRollOutHandler);

        Size = new Vector2(DEFAULT_SIZE);
    }

    public ImageNode DragDropBackgroundNode { get; }

    public IconNode IconNode { get; }

    public Action<DragDropNode>? OnBegin { get; set; }

    public Action<DragDropNode>? OnEnd { get; set; }

    public Action<DragDropNode, DragDropPayload>? OnInsertAttempt { get; set; }

    public Func<DragDropNode, DragDropPayload, bool>? CanAccept { get; set; }

    public Action<DragDropNode, DragDropPayload>? OnPayloadAccepted { get; set; }

    public Action<DragDropNode>? OnDiscard { get; set; }

    public Action<DragDropNode>? OnClicked { get; set; }

    public Action<DragDropNode>? OnRightClick { get; set; }

    public Action<DragDropNode>? OnRollOver { get; set; }

    public Action<DragDropNode>? OnRollOut { get; set; }

    public DragDropPayload Payload
    {
        get;
        set
        {
            field = value ?? new DragDropPayload();
            SyncPayloadToInterface();
        }
    } = new();

    public bool IsEmpty =>
        IconID is 0 &&
        Payload.IsEmpty;

    public bool IsDragging
    {
        get
        {
            var manager = &AtkStage.Instance()->DragDropManager;
            if (!manager->IsDragging)
                return false;

            var selfInterface = &Component->AtkDragDropInterface;
            return manager->DragDrop1 == selfInterface ||
                   manager->DragDrop2 == selfInterface;
        }
    }

    public uint IconID
    {
        get => IconNode.IconID;
        set
        {
            IconNode.IconID    = value;
            IconNode.IsVisible = value is not 0;
        }
    }

    public bool IsIconDisabled
    {
        get => IconNode.IsIconDisabled;
        set => IconNode.IsIconDisabled = value;
    }

    public bool IsFaded
    {
        get => IconNode.IsFaded;
        set => IconNode.IsFaded = value;
    }

    public bool IsInvalid
    {
        get => IconNode.IsInvalid;
        set => IconNode.IsInvalid = value;
    }

    public bool IsAnts
    {
        get => IconNode.IsAnts;
        set => IconNode.IsAnts = value;
    }

    public bool IsMacro
    {
        get => IconNode.IsMacro;
        set => IconNode.IsMacro = value;
    }

    public bool IsRecipe
    {
        get => IconNode.IsRecipe;
        set => IconNode.IsRecipe = value;
    }

    public byte ComboLevel
    {
        get => IconNode.ComboLevel;
        set => IconNode.ComboLevel = value;
    }

    public int Quantity
    {
        get
        {
            var text = Component->GetQuantityText().ToString();
            return int.TryParse(text, out var value) ?
                       value :
                       0;
        }
        set => Component->SetQuantity(value);
    }

    public ReadOnlySeString QuantityString
    {
        get => Component->GetQuantityText().ToString();
        set
        {
            if (value.IsEmpty)
            {
                ClearQuantity();
                return;
            }

            using var _ = SeStringBuilder.Rent(out var builder);
            builder.Append(value);
            Component->SetQuantityText(builder.GetViewAsSpan());
        }
    }

    public DragDropType AcceptedType
    {
        get => Component->AcceptedType;
        set => Component->AcceptedType = value;
    }

    public AtkDragDropInterface.SoundEffectSuppression SoundEffectSuppression
    {
        get => Component->AtkDragDropInterface.DragDropSoundEffectSuppression;
        set => Component->AtkDragDropInterface.DragDropSoundEffectSuppression = value;
    }

    public bool IsDraggable
    {
        get => !Component->Flags.HasFlag(DragDropFlag.Locked);
        set
        {
            if (value)
                Component->Flags &= ~DragDropFlag.Locked;
            else
                Component->Flags |= DragDropFlag.Locked;
        }
    }

    public bool IsClickable
    {
        get => Component->Flags.HasFlag(DragDropFlag.Clickable);
        set
        {
            if (value)
                Component->Flags |= DragDropFlag.Clickable;
            else
                Component->Flags &= ~DragDropFlag.Clickable;
        }
    }

    public bool HideAfterFlyBack
    {
        get => Component->VisibilityFlags.HasFlag(DragDropVisibilityFlag.HideAfterFlyBack);
        set
        {
            if (value)
                Component->VisibilityFlags |= DragDropVisibilityFlag.HideAfterFlyBack;
            else
                Component->VisibilityFlags &= ~DragDropVisibilityFlag.HideAfterFlyBack;
        }
    }

    public DragDropInputMode InputMode
    {
        get => Component->InputMode;
        set => Component->InputMode = value;
    }

    public bool IsBackgroundShown
    {
        get => DragDropBackgroundNode.IsVisible;
        set => DragDropBackgroundNode.IsVisible = value;
    }

    public override Vector2 PreferredSize => new(DEFAULT_SIZE);

    public bool Accepts(DragDropType type) =>
        AcceptedType.Accepts(type);

    public void SetAction
    (
        uint actionID,
        bool withTooltip = true
    )
    {
        if (actionID is 0)
        {
            Clear(withTooltip);
            return;
        }

        IconID  = IDataManager.Instance().GetExcelSheet<Lumina.Excel.Sheets.Action>().TryGetRow(actionID, out var actionRow) ? actionRow.Icon : 0u;
        Payload = DragDropPayload.FromAction(actionID);

        if (withTooltip)
        {
            SetActionTooltip
            (
                actionID,
                actionID > CRAFTING_ACTION_THRESHOLD ?
                    DetailKind.CraftingAction :
                    DetailKind.Action
            );
        }
    }

    public void SetGeneralAction
    (
        uint generalActionID,
        bool withTooltip = true
    )
    {
        if (generalActionID is 0)
        {
            Clear(withTooltip);
            return;
        }

        if (IDataManager.Instance().GetExcelSheet<GeneralAction>().TryGetRow(generalActionID, out var row))
            IconID = (uint)row.Icon;

        Payload = DragDropPayload.FromGeneralAction(generalActionID);

        if (withTooltip)
            SetActionTooltip(generalActionID, DetailKind.GeneralAction);
    }

    public void SetItem
    (
        uint itemID,
        int  quantity    = 0,
        bool withTooltip = true
    )
    {
        if (itemID is 0)
        {
            Clear(withTooltip);
            return;
        }

        IconID  = IDataManager.Instance().GetExcelSheet<Item>().TryGetRow(itemID, out var itemRow) ? itemRow.Icon : 0u;
        Payload = DragDropPayload.FromItem(itemID);

        if (quantity > 0)
            Quantity = quantity;
        else
            ClearQuantity();

        if (withTooltip)
            ItemTooltip = itemID;
    }

    public void SetMacro
    (
        int              macroIndex,
        uint             iconID,
        bool             isShared = false,
        ReadOnlySeString text     = default
    )
    {
        IconID  = iconID;
        IsMacro = iconID is not 0;
        Payload = DragDropPayload.FromMacro(macroIndex, isShared, text);
    }

    public void ClearQuantity() =>
        Component->SetQuantityText(string.Empty);

    public void Clear(bool clearTooltip = false)
    {
        Payload.Clear();
        SyncPayloadToInterface();

        IconID     = 0;
        IsMacro    = false;
        IsRecipe   = false;
        ComboLevel = 0;
        IsAnts     = false;
        IsInvalid  = false;
        IsFaded    = false;
        ClearQuantity();

        if (!clearTooltip)
            return;

        TextTooltip          = default;
        ActionTooltip        = 0;
        ActionTooltipKind    = DetailKind.Action;
        ItemTooltip          = 0;
        InventoryItemTooltip = null;
    }

    public void CancelDrag()
    {
        if (IsDragging)
            Component->AtkDragDropInterface.Cancel();
    }

    public override void ShowTooltip()
    {
        if (AtkStage.Instance()->DragDropManager.IsDragging)
            return;

        base.ShowTooltip();
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();

        IconNode.Size                = Size;
        DragDropBackgroundNode.Scale = Size / DRAG_DROP_BACKGROUND_SIZE;
    }

    protected override void OnReceiveEvent
    (
        AtkComponentBase* thisPtr,
        AtkEventType      eventType,
        int               eventParam,
        AtkEvent*         atkEvent,
        AtkEventData*     atkEventData
    )
    {
        if (eventType is AtkEventType.MouseDown)
        {
            if (atkEventData->IsRightClick)
            {
                if (OnRightClick is null)
                    return;
            }
            else if (!IsClickable &&
                     !IsDraggable)
                return;
        }

        base.OnReceiveEvent(thisPtr, eventType, eventParam, atkEvent, atkEventData);
    }

    private void SyncPayloadToInterface()
    {
        Component->AtkDragDropInterface.DragDropType           = Payload.Type;
        Component->AtkDragDropInterface.DragDropReferenceIndex = Payload.ReferenceIndex;
    }

    private void DragDropBeginHandler(AtkEventArgs args)
    {
        HideTooltip();
        args.SetHandled();
        Payload.ToDragDropInterface(args.EventData->DragDropData.DragDropInterface);
        OnBegin?.Invoke(this);
    }

    private void DragDropEndHandler(AtkEventArgs args)
    {
        args.SetHandled();
        args.EventData->DragDropData.DragDropInterface->GetPayloadContainer()->Clear();
        OnEnd?.Invoke(this);
    }

    private void DragDropInsertAttemptHandler(AtkEventArgs args)
    {
        if (OnInsertAttempt is null)
            return;

        var payload = DragDropPayload.FromDragDropInterface(args.EventData->DragDropData.DragDropInterface);
        OnInsertAttempt.Invoke(this, payload);
    }

    private void DragDropInsertHandler(AtkEventArgs args)
    {
        var payload = DragDropPayload.FromDragDropInterface(args.EventData->DragDropData.DragDropInterface);

        if (CanAccept is not null &&
            !CanAccept(this, payload))
            return;

        args.SetHandled();
        args.Event->State.StateFlags  |= AtkEventStateFlags.HasReturnFlags;
        args.Event->State.ReturnFlags =  1;

        OnPayloadAccepted?.Invoke(this, payload);
    }

    private void DragDropDiscardHandler(AtkEventArgs args)
    {
        if (OnDiscard is null)
            return;

        args.SetHandled();
        args.Event->State.StateFlags  |= AtkEventStateFlags.HasReturnFlags;
        args.Event->State.ReturnFlags =  1;

        OnDiscard.Invoke(this);
    }

    private void DragDropClickHandler(AtkEventArgs args)
    {
        var buttonID = args.EventData->DragDropData.MouseButtonId;

        if (buttonID is 1)
        {
            if (OnRightClick is null)
                return;

            args.SetHandled();
            args.Event->State.StateFlags  |= AtkEventStateFlags.HasReturnFlags;
            args.Event->State.ReturnFlags =  1;

            OnRightClick.Invoke(this);
            return;
        }

        if (buttonID is not 0)
            return;

        args.SetHandled();
        args.Event->State.StateFlags  |= AtkEventStateFlags.HasReturnFlags;
        args.Event->State.ReturnFlags =  1;

        OnClicked?.Invoke(this);
    }

    private void DragDropRollOverHandler()
    {
        ShowTooltip();
        OnRollOver?.Invoke(this);
    }

    private void DragDropRollOutHandler()
    {
        HideTooltip();
        OnRollOut?.Invoke(this);
    }

    private void BuildTimelines() =>
        AddTimeline
        (
            new TimelineBuilder()
                .BeginFrameSet(1, 59)
                .AddLabelPair(1,  10, 1)
                .AddLabelPair(11, 19, 2)
                .AddLabelPair(20, 29, 3)
                .AddLabelPair(30, 39, 7)
                .AddLabelPair(40, 49, 6)
                .AddLabelPair(50, 59, 4)
                .EndFrameSet()
                .Build()
        );

    #region 常量

    private const float  DEFAULT_SIZE              = 40.0f;
    private const float  DRAG_DROP_BACKGROUND_SIZE = 44.0f;
    private const uint   CRAFTING_ACTION_THRESHOLD = 10_0000;
    private const string ACTION_BAR_ULD            = "ui/uld/ActionBar.uld";
    private const uint   DRAG_TARGET_PART_LIST_ID  = 5;

    #endregion
}
