using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Text.ReadOnly;

namespace AddonToolkit.Nodes;

public unsafe class CustomComponentNode : ComponentNode<AtkComponentBase, AtkUldComponentDataBase>
{
    private bool navInputRegistered;

    public CustomComponentNode() =>
        InitializeComponentEvents();

    public override ReadOnlySeString TextTooltip
    {
        get => CollisionNode.TextTooltip;
        set => CollisionNode.TextTooltip = value;
    }

    public override DetailKind ActionTooltipKind
    {
        get => CollisionNode.ActionTooltipKind;
        set => CollisionNode.ActionTooltipKind = value;
    }

    public override uint ActionTooltip
    {
        get => CollisionNode.ActionTooltip;
        set => CollisionNode.ActionTooltip = value;
    }

    public override uint ItemTooltip
    {
        get => CollisionNode.ItemTooltip;
        set => CollisionNode.ItemTooltip = value;
    }

    public override InventoryItemTooltip? InventoryItemTooltip
    {
        get => CollisionNode.InventoryItemTooltip;
        set => CollisionNode.InventoryItemTooltip = value;
    }

    public Action? OnSelected
    {
        get;
        set
        {
            field = value;
            EnsureNavInputRegistered();
        }
    }

    public Action? OnHoverStart
    {
        get;
        set
        {
            field = value;
            EnsureNavInputRegistered();
        }
    }

    public Action? OnHoverEnd
    {
        get;
        set
        {
            field = value;
            EnsureNavInputRegistered();
        }
    }

    private void EnsureNavInputRegistered()
    {
        if (navInputRegistered)
            return;

        navInputRegistered = true;
        AddEvent(AtkEventType.InputReceived, HandleNavInput);
    }

    private void HandleNavInput(AtkEventArgs args)
    {
        if (args.EventType is not AtkEventType.InputReceived)
            return;

        var atkEventData = args.EventData;
        var inputState   = atkEventData->InputData.State;

        switch ((InputId)atkEventData->InputData.InputId)
        {
            case InputId.OK when inputState is InputState.Down:
                OnSelected?.Invoke();
                break;

            case InputId.DOWN or InputId.UP when inputState is InputState.Down:
                OnHoverEnd?.Invoke();
                break;

            case InputId.DOWN or InputId.UP when inputState is InputState.Up:
                OnHoverStart?.Invoke();
                break;
        }
    }
}
