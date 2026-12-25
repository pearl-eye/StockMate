using AddonToolkit.BaseTypes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Internal.Navigation;

/// <summary>
///     按界面节点树的二维几何重建手柄导航图。
/// </summary>
internal static class ControllerNavigationSolver
{
    /// <summary>
    ///     重建指定界面的手柄导航图，并维护初始焦点与失焦自愈。
    /// </summary>
    public static unsafe void Rebuild
    (
        NativeAddon addon
    )
    {
        if (addon.InternalAddon is null ||
            addon.IsOverlayAddon        ||
            addon.DisableInteraction    ||
            !addon.AutoNavigation       ||
            addon.RootNode.IsDisposed)
            return;

        var targets         = new List<NavigationTarget>();
        var postProcessors  = new List<NodeBase>();
        var validFocusNodes = new HashSet<nint>();

        Collect(addon.RootNode, targets, postProcessors, validFocusNodes, 0f, 0f, 1f, 1f);

        SortTargetsByVisualRows(targets);

        Span<bool> occupied = stackalloc bool[MAX_NAV_INDEX + 1];

        foreach (var target in targets)
        {
            if (target.Node.NavigationPolicy != NavigationPolicy.Manual)
                continue;

            var manualIndex = target.Node.NavIndex;

            if (manualIndex is > 0 and <= MAX_NAV_INDEX)
                occupied[manualIndex] = true;
        }

        var nextIndex      = 1;
        var indexExhausted = false;

        foreach (var target in targets)
        {
            if (target.Node.NavigationPolicy != NavigationPolicy.Auto)
                continue;

            while (nextIndex <= MAX_NAV_INDEX &&
                   occupied[nextIndex])
                nextIndex++;

            if (nextIndex > MAX_NAV_INDEX)
            {
                ClearNavigation(target.Node);
                indexExhausted = true;
                continue;
            }

            target.Node.NavIndex = nextIndex;
            occupied[nextIndex]  = true;
            nextIndex++;
        }

        if (indexExhausted)
            DLog.Warning($"[{addon.InternalName}] 手柄导航目标数量超过 {MAX_NAV_INDEX}，超出部分未纳入导航图。");

        var wrapMode = addon.NavigationWrapMode;

        for (var index = 0; index < targets.Count; index++)
        {
            var target = targets[index];

            if (target.Node.NavigationPolicy != NavigationPolicy.Auto ||
                target.Node.NavIndex         == 0)
                continue;

            target.Node.NavLeft  = FindBestTarget(targets, index, NavigationDirection.Left,  wrapMode);
            target.Node.NavRight = FindBestTarget(targets, index, NavigationDirection.Right, wrapMode);
            target.Node.NavUp    = FindBestTarget(targets, index, NavigationDirection.Up,    wrapMode);
            target.Node.NavDown  = FindBestTarget(targets, index, NavigationDirection.Down,  wrapMode);
        }

        foreach (var postProcessor in postProcessors)
            postProcessor.OnNavigationRebuilt();

        UpdateFocus(addon, targets, validFocusNodes);
    }

    private static unsafe void Collect
    (
        NodeBase               node,
        List<NavigationTarget> targets,
        List<NodeBase>         postProcessors,
        HashSet<nint>          validFocusNodes,
        float                  offsetX,
        float                  offsetY,
        float                  scaleX,
        float                  scaleY
    )
    {
        if (node.IsDisposed)
            return;

        if (!node.IsVisible ||
            node.NavigationPolicy == NavigationPolicy.Excluded)
        {
            ClearNavigationRecursive(node);
            return;
        }

        if (node.HasNavigationPostProcess)
            postProcessors.Add(node);

        if (node.CollectNavigationTargets(targets, postProcessors, validFocusNodes, offsetX, offsetY, scaleX, scaleY))
            return;

        if (node is ComponentNode component)
        {
            var isFocusable = component.NodeFlags.HasFlag(NodeFlags.Focusable) ||
                              component.FocusNode.NodeFlags.HasFlag(NodeFlags.Focusable);

            if (component.ResNode is not null &&
                isFocusable                   &&
                (component.NodeFlags.HasFlag(NodeFlags.Enabled) || component.AllowFocusWhenDisabled))
            {
                var width  = MathF.Max(component.Width,  0f) * scaleX;
                var height = MathF.Max(component.Height, 0f) * scaleY;

                targets.Add
                (
                    new NavigationTarget
                    (
                        component,
                        offsetX,
                        offsetY,
                        offsetX + width,
                        offsetY + height,
                        offsetX + (width  / 2f),
                        offsetY + (height / 2f)
                    )
                );

                if (component.ResNode is not null)
                {
                    validFocusNodes.Add((nint)component.ResNode);
                    validFocusNodes.Add((nint)component.FocusNode.ResNode);
                }
            }
            else if (component.NavigationPolicy == NavigationPolicy.Auto)
                ClearNavigation(component);

            return;
        }

        foreach (var child in node.ChildNodes)
        {
            if (child.IsDisposed)
                continue;

            var childScaleX = scaleX * child.ScaleX;
            var childScaleY = scaleY * child.ScaleY;

            Collect
            (
                child,
                targets,
                postProcessors,
                validFocusNodes,
                offsetX + (child.X * scaleX),
                offsetY + (child.Y * scaleY),
                childScaleX,
                childScaleY
            );
        }
    }

    private static int FindBestTarget
    (
        List<NavigationTarget> targets,
        int                    sourceIndex,
        NavigationDirection    direction,
        NavigationWrapMode     wrapMode
    )
    {
        var source         = targets[sourceIndex];
        var bestIndex      = -1;
        var bestScore      = float.MaxValue;
        var bestOverlapped = false;

        for (var index = 0; index < targets.Count; index++)
        {
            if (index == sourceIndex)
                continue;

            var target = targets[index];

            if (target.Node.NavIndex == 0)
                continue;

            if (!IsInDirection(source, target, direction))
                continue;

            var primaryGap = PrimaryGap(source, target, direction);
            var overlap    = CrossOverlap(source, target, direction);
            var crossDelta = CrossDelta(source, target, direction);
            var overlapped = overlap > 0f;

            if (!overlapped)
            {
                var primaryDelta = PrimaryCenterDelta(source, target, direction);

                if (primaryDelta < crossDelta * DIAGONAL_RATIO)
                    continue;
            }

            var score = overlapped ?
                            primaryGap                                    + (crossDelta * OVERLAP_CROSS_WEIGHT) :
                            PrimaryCenterDelta(source, target, direction) + (crossDelta * DIAGONAL_CROSS_WEIGHT);

            if (overlapped == bestOverlapped)
            {
                if (score >= bestScore)
                    continue;
            }
            else if (!overlapped)
                continue;

            bestIndex      = index;
            bestScore      = score;
            bestOverlapped = overlapped;
        }

        if (bestIndex >= 0)
            return targets[bestIndex].Node.NavIndex;

        return Wraps(direction, wrapMode) ?
                   FindWrapTarget(targets, sourceIndex, direction) :
                   0;
    }

    private static int FindWrapTarget
    (
        List<NavigationTarget> targets,
        int                    sourceIndex,
        NavigationDirection    direction
    )
    {
        var source         = targets[sourceIndex];
        var opposite       = Opposite(direction);
        var bestIndex      = -1;
        var bestPrimary    = float.MinValue;
        var bestOverlapped = false;
        var bestCrossDelta = float.MaxValue;

        for (var index = 0; index < targets.Count; index++)
        {
            if (index == sourceIndex)
                continue;

            var target = targets[index];

            if (target.Node.NavIndex == 0 ||
                !IsInDirection(source, target, opposite))
                continue;

            var primary    = PrimaryCenterDelta(source, target, opposite);
            var overlapped = CrossOverlap(source, target, opposite) > 0f;
            var crossDelta = CrossDelta(source, target, opposite);

            if (overlapped == bestOverlapped)
            {
                if (primary < bestPrimary)
                    continue;

                if (primary.Equals(bestPrimary) &&
                    crossDelta >= bestCrossDelta)
                    continue;
            }
            else if (!overlapped)
                continue;

            bestIndex      = index;
            bestPrimary    = primary;
            bestOverlapped = overlapped;
            bestCrossDelta = crossDelta;
        }

        return bestIndex >= 0 ?
                   targets[bestIndex].Node.NavIndex :
                   0;
    }

    private static unsafe void UpdateFocus
    (
        NativeAddon            addon,
        List<NavigationTarget> targets,
        HashSet<nint>          validFocusNodes
    )
    {
        var addonPointer = addon.InternalAddon;

        if (addonPointer is null)
            return;

        var currentFocus = addonPointer->FocusNode;
        var headerFocus = addon.WindowNode is null ?
                              null :
                              addon.WindowNode.WindowHeaderFocusNode.ResNode;
        var rootFocus = addon.RootNode.ResNode;

        if (currentFocus is null      ||
            currentFocus == rootFocus ||
            currentFocus == headerFocus)
        {
            var initial = targets.FindIndex(static target => target.Node.IsInitialFocus);

            if (initial       < 0 &&
                targets.Count > 0)
                initial = 0;

            if (initial >= 0)
                addonPointer->FocusNode = targets[initial].Node.ResNode;

            return;
        }

        if (validFocusNodes.Contains((nint)currentFocus))
            return;

        if (targets.Count is 0)
        {
            addonPointer->FocusNode = headerFocus is not null ?
                                          headerFocus :
                                          rootFocus;
            return;
        }

        addonPointer->FocusNode = targets[0].Node.ResNode;
    }

    private static void ClearNavigationRecursive
    (
        NodeBase node
    )
    {
        if (node.IsDisposed)
            return;

        if (node is ComponentNode component)
        {
            if (component.NavigationPolicy == NavigationPolicy.Auto)
                ClearNavigation(component);

            return;
        }

        foreach (var child in node.ChildNodes)
            ClearNavigationRecursive(child);
    }

    private static void ClearNavigation
    (
        ComponentNode component
    )
    {
        component.NavIndex = 0;
        component.NavLeft  = 0;
        component.NavRight = 0;
        component.NavUp    = 0;
        component.NavDown  = 0;
    }

    private static bool IsInDirection
    (
        NavigationTarget    source,
        NavigationTarget    target,
        NavigationDirection direction
    ) =>
        direction switch
        {
            NavigationDirection.Left  => target.CenterX < source.CenterX - DIRECTION_TOLERANCE,
            NavigationDirection.Right => target.CenterX > source.CenterX + DIRECTION_TOLERANCE,
            NavigationDirection.Up    => target.CenterY < source.CenterY - DIRECTION_TOLERANCE,
            NavigationDirection.Down  => target.CenterY > source.CenterY + DIRECTION_TOLERANCE,
            _                         => false
        };

    private static float PrimaryGap
    (
        NavigationTarget    source,
        NavigationTarget    target,
        NavigationDirection direction
    ) =>
        direction switch
        {
            NavigationDirection.Left  => MathF.Max(0f, source.Left - target.Right),
            NavigationDirection.Right => MathF.Max(0f, target.Left - source.Right),
            NavigationDirection.Up    => MathF.Max(0f, source.Top  - target.Bottom),
            NavigationDirection.Down  => MathF.Max(0f, target.Top  - source.Bottom),
            _                         => 0f
        };

    private static float PrimaryCenterDelta
    (
        NavigationTarget    source,
        NavigationTarget    target,
        NavigationDirection direction
    ) =>
        direction is NavigationDirection.Left or NavigationDirection.Right ?
            MathF.Abs(target.CenterX - source.CenterX) :
            MathF.Abs(target.CenterY - source.CenterY);

    private static float CrossOverlap
    (
        NavigationTarget    source,
        NavigationTarget    target,
        NavigationDirection direction
    ) =>
        direction is NavigationDirection.Left or NavigationDirection.Right ?
            MathF.Min(source.Bottom, target.Bottom) - MathF.Max(source.Top,  target.Top) :
            MathF.Min(source.Right,  target.Right)  - MathF.Max(source.Left, target.Left);

    private static float CrossDelta
    (
        NavigationTarget    source,
        NavigationTarget    target,
        NavigationDirection direction
    ) =>
        direction is NavigationDirection.Left or NavigationDirection.Right ?
            MathF.Abs(target.CenterY - source.CenterY) :
            MathF.Abs(target.CenterX - source.CenterX);

    private static bool Wraps
    (
        NavigationDirection direction,
        NavigationWrapMode  wrapMode
    ) =>
        direction is NavigationDirection.Left or NavigationDirection.Right ?
            wrapMode.HasFlag(NavigationWrapMode.Horizontal) :
            wrapMode.HasFlag(NavigationWrapMode.Vertical);

    private static NavigationDirection Opposite
    (
        NavigationDirection direction
    ) =>
        direction switch
        {
            NavigationDirection.Left  => NavigationDirection.Right,
            NavigationDirection.Right => NavigationDirection.Left,
            NavigationDirection.Up    => NavigationDirection.Down,
            NavigationDirection.Down  => NavigationDirection.Up,
            _                         => direction
        };

    internal readonly record struct NavigationTarget
    (
        ComponentNode Node,
        float         Left,
        float         Top,
        float         Right,
        float         Bottom,
        float         CenterX,
        float         CenterY
    );

    private enum NavigationDirection
    {
        Left,
        Right,
        Up,
        Down
    }

    private static void SortTargetsByVisualRows
    (
        List<NavigationTarget> targets
    )
    {
        if (targets.Count <= 1)
            return;

        targets.Sort(static (left, right) => left.Top.CompareTo(right.Top));

        var rowStart = 0;

        while (rowStart < targets.Count)
        {
            var rowAnchorTop = targets[rowStart].Top;
            var rowEnd       = rowStart + 1;

            while (rowEnd                             < targets.Count &&
                   targets[rowEnd].Top - rowAnchorTop <= SAME_ROW_TOLERANCE)
                rowEnd++;

            var rowCount = rowEnd - rowStart;
            if (rowCount > 1)
                targets.Sort(rowStart, rowCount, Comparer<NavigationTarget>.Create(static (left, right) => left.Left.CompareTo(right.Left)));

            rowStart = rowEnd;
        }
    }

    #region 常量

    private const int   MAX_NAV_INDEX         = 255;
    private const float SAME_ROW_TOLERANCE    = 4f;
    private const float DIRECTION_TOLERANCE   = 0.5f;
    private const float OVERLAP_CROSS_WEIGHT  = 2.5f;
    private const float DIAGONAL_CROSS_WEIGHT = 4f;
    private const float DIAGONAL_RATIO        = 0.5f;

    #endregion
}
