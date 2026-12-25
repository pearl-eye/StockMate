using System.Numerics;

namespace AddonToolkit.Internal.DragReorder;

internal readonly record struct DragReorderIndicatorLayout
(
    Vector2 LocalPosition,
    Vector2 LocalSize,
    bool    IsVertical
);
