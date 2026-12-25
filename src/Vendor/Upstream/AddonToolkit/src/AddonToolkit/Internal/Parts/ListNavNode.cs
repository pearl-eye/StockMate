using System.Diagnostics;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Parts;

internal sealed unsafe class ListNavNode : CustomComponentNode
{
    private readonly Stopwatch stopwatch = Stopwatch.StartNew();

    public ListNavNode()
    {
        Height = 4.0f;
        AddEvent(AtkEventType.InputReceived, OnInputReceived);
    }

    public Action? OnUpNavReceived { get; set; }

    public Action? OnDownNavReceived { get; set; }

    public override float Height
    {
        get => base.Height;
        set
        {
            _           = value;
            base.Height = 4.0f;
        }
    }

    private void OnInputReceived(AtkEventArgs args)
    {
        if (args.EventType is not AtkEventType.InputReceived)
            return;

        if (stopwatch.Elapsed.TotalMilliseconds <= 50)
            return;

        var atkEventData = args.EventData;

        switch ((InputId)atkEventData->InputData.InputId)
        {
            case InputId.UP when atkEventData->InputData.State is InputState.Held or InputState.Up:
                OnUpNavReceived?.Invoke();
                stopwatch.Restart();
                break;

            case InputId.DOWN when atkEventData->InputData.State is InputState.Held or InputState.Up:
                OnDownNavReceived?.Invoke();
                stopwatch.Restart();
                break;
        }
    }
}
