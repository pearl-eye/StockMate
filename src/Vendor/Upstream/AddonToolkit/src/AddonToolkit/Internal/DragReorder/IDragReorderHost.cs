using System.Numerics;
using AddonToolkit.BaseTypes;

namespace AddonToolkit.Internal.DragReorder;

internal interface IDragReorderHost
{
    NodeBase ContainerNode { get; }

    bool PlaySoundEffects { get; }

    void OnEnabledChanged(bool enabled) { }

    NodeBase? OnDragStarted();

    DragReorderIndicatorLayout? OnDragMoved(Vector2 mouseScreenPos);

    void OnDragCommitted();

    void OnDragCancelled();

    void OnClickFallback() { }

    float ComputeEdgeScrollVelocity(Vector2 mouseScreenPos) => 0.0f;

    void OnEdgeScrollStep(int delta) { }
}
