using System.Numerics;
using System.Runtime.CompilerServices;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Interfaces;
using AddonToolkit.Internal.Classes;
using AddonToolkit.Nodes;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class NodeBase
{
    internal readonly List<NodeBase> ChildNodes = [];

    internal NodeBase?      ParentNode           { get; private set; }
    internal AtkUldManager* ParentULDManager     { get; set; }
    internal bool           SuppressNativeUpdate { get; private set; }
    public   AtkUnitBase*   ParentAddon          { get; private set; }

    /// <summary>
    ///     Attaches this node to targetAddon's root node using targetPosition as the relative positioning.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public void AttachNode
    (
        NativeAddon? targetAddon,
        NodePosition targetPosition = NodePosition.AsLastChild
    )
        => PerformManagedAttach(targetAddon, targetPosition);

    /// <inheritdoc cref="AttachNode(NativeAddon?, NodePosition)" />
    public void AttachNode
    (
        AtkUnitBase* targetAddon,
        NodePosition targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach
        (
            targetAddon is not null ?
                targetAddon->RootNode :
                null,
            targetPosition
        );

    /// <summary>
    ///     Attaches this node to the targetNode node using targetPosition to determine where to insert the node relatively.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public void AttachNode
    (
        NodeBase?    targetNode,
        NodePosition targetPosition = NodePosition.AsLastChild
    )
        => PerformManagedAttach(targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkResNode*  targetNode,
        NodePosition targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach(targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkImageNode* targetNode,
        NodePosition  targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkTextNode* targetNode,
        NodePosition targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkNineGridNode* targetNode,
        NodePosition     targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkCounterNode* targetNode,
        NodePosition    targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkCollisionNode* targetNode,
        NodePosition      targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkClippingMaskNode* targetNode,
        NodePosition         targetPosition = NodePosition.AsLastChild
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <inheritdoc cref="AttachNode(NodeBase?, NodePosition)" />
    public void AttachNode
    (
        AtkComponentNode* targetNode,
        NodePosition      targetPosition = NodePosition.AfterAllSiblings
    )
        => PerformNativeAttach((AtkResNode*)targetNode, targetPosition);

    /// <summary>
    ///     Detaches this node from the current tree, and removes native references to it.
    ///     This is only intended to be used for very specific use cases.
    ///     Generally speaking you probably want "Dispose" instead.
    /// </summary>
    /// <remarks>
    ///     <em>Do not call this immediately before calling dispose!</em>
    /// </remarks>
    public void DetachNode()
    {
        if (ResNode is null) return;

        UnlinkFromNative();
        var refreshedManager = RemoveULDManagerObjectReferences();
        NotifyNavigationDirty();
        RemoveParentNodeReferences();
        RemoveParentAddonReferences(refreshedManager);
        UpdateResolvedStyle();
    }

    internal void AttachManagedParentOnly
    (
        NodeBase parent
    )
    {
        if (ParentNode == parent)
            return;

        ParentNode?.ChildNodes.Remove(this);
        ParentNode = parent;

        if (!parent.ChildNodes.Contains(this))
            parent.ChildNodes.Add(this);

        UpdateResolvedStyle();
    }

    private void PerformManagedAttach
    (
        NativeAddon? targetAddon,
        NodePosition targetPosition = NodePosition.AsLastChild
    )
    {
        if (targetAddon?.RootNode is null)
            return;

        if (targetAddon.RootNode.ChildNodes.Contains(this))
        {
            DLog.Warning("尝试将节点重复附加到界面根节点，中止了附加。");
            return;
        }

        if (ParentNode is not null ||
            ResNode->ParentNode is not null)
            DetachNode();

        PerformNativeAttach(targetAddon.RootNode, targetPosition);

        ParentNode = targetAddon.RootNode;
        ParentNode.ChildNodes.Add(this);
        UpdateResolvedStyle();
        NotifyNavigationDirty();
    }

    private void PerformManagedAttach
    (
        NodeBase?    targetNode,
        NodePosition targetPosition
    )
    {
        if (this == targetNode)
        {
            DLog.Warning("尝试将节点附加到自身，中止了附加。");
            return;
        }

        if (targetNode is null) return;

        var targetParent = targetPosition is NodePosition.AsFirstChild or NodePosition.AsLastChild ?
                               targetNode :
                               targetNode.ParentNode;

        if (targetParent is not null &&
            targetParent.ChildNodes.Contains(this))
        {
            DLog.Warning("尝试将节点重复附加到父节点，中止了附加。");
            return;
        }

        if ((ParentNode is not null && ParentNode != targetParent) ||
            (ParentNode is null     && ResNode->ParentNode is not null))
            DetachNode();

        PerformNativeAttach(targetNode, targetPosition);

        ParentNode = targetParent;
        ParentNode?.ChildNodes.Add(this);
        UpdateResolvedStyle();
        NotifyNavigationDirty();
    }

    private void PerformNativeAttach
    (
        AtkResNode*  targetNode,
        NodePosition targetPosition
    )
    {
        if (ResNode == targetNode)
        {
            DLog.Warning("尝试将节点附加到自身，中止了附加。");
            return;
        }

        if (targetNode is null) return;

        if (targetNode->GetNodeType() is NodeType.Component)
        {

            // If target is a ComponentNode,
            // then we don't ever wanna be a child of the ComponentNode itself,
            // we will want to be a sibling of the root node.
            // Therefore, redirect the target position to be siblings.
            // If however, we are using BeforeTarget or AfterTarget,
            // then we do want to attach to the ComponentNode
            // else, attach to its root node.
            var componentNode = targetNode->GetAsAtkComponentNode();

            if (componentNode is not null)
            {
                targetNode = targetPosition switch
                {
                    NodePosition.AfterTarget or NodePosition.BeforeTarget => targetNode,
                    NodePosition.AfterAllSiblings or NodePosition.AsLastChild => componentNode->Component->UldManager.RootNode,
                    NodePosition.BeforeAllSiblings or NodePosition.AsFirstChild => componentNode->Component->UldManager.RootNode,
                    _ => throw new ArgumentOutOfRangeException(nameof(targetPosition), targetPosition, null)
                };

                targetPosition = targetPosition switch
                {
                    NodePosition.AsLastChild  => NodePosition.AfterAllSiblings,
                    NodePosition.AsFirstChild => NodePosition.AfterTarget,
                    _                         => targetPosition
                };
            }
        }

        EnsureDefaultAnchors();
        NodeLinker.AttachNode(this, targetNode, targetPosition);
        UpdateParentAddon(targetNode);
        UpdateNative();

        if (this is ILayoutUpdatable layoutNode)
            layoutNode.RecalculateLayout();
    }

    private void EnsureDefaultAnchors()
    {
        var nodeFlags = NodeFlags;

        if ((nodeFlags & (NodeFlags.AnchorLeft | NodeFlags.AnchorRight)) is 0)
            nodeFlags |= NodeFlags.AnchorLeft;

        if ((nodeFlags & (NodeFlags.AnchorTop | NodeFlags.AnchorBottom)) is 0)
            nodeFlags |= NodeFlags.AnchorTop;

        NodeFlags = nodeFlags;
    }

    internal void ReattachNode
    (
        AtkResNode* newTarget
    )
    {
        if (ResNode == newTarget)
        {
            DLog.Warning("尝试将节点附加到自身，中止了附加。");
            return;
        }

        if (newTarget is null) return;

        DetachNode();
        AttachNode(newTarget);
    }

    private void UnlinkFromNative()
    {
        NodeLinker.DetachNode(ResNode);
        ResNode->ParentNode      = null;
        ResNode->NextSiblingNode = null;
        ResNode->PrevSiblingNode = null;
    }

    private AtkUldManager* RemoveULDManagerObjectReferences()
    {
        var parentULDManager = ParentULDManager;

        if (parentULDManager is null) return null;

        var isRefreshed = RemoveFromObjectList(ref *parentULDManager);

        ParentULDManager = null;

        foreach (var child in GetLocalChildren(this))
            child.ParentULDManager = null;

        return isRefreshed ?
                   parentULDManager :
                   null;
    }

    private void RemoveParentAddonReferences
    (
        AtkUldManager* refreshedManager = null
    )
    {
        ParentAddon = ParentAddon is null ?
                          RaptureAtkUnitManager.Instance()->GetAddonByNode(this) :
                          ParentAddon;

        if (ParentAddon is not null)
        {
            var     unitManager = RaptureAtkUnitManager.Instance();
            ref var loadedList  = ref unitManager->AllLoadedUnitsList;
            var     isAlive     = false;

            for (var i = 0; i < loadedList.Count; i++)
                if (loadedList.Entries[i].Value == ParentAddon)
                {
                    isAlive = true;
                    break;
                }

            if (!isAlive)
                ParentAddon = null;
        }

        if (ParentAddon is null)
        {
            foreach (var child in GetAllChildren(this))
                child.ParentAddon = null;
            return;
        }

        if (!SuppressNativeUpdate)
        {
            var needDrawList = &ParentAddon->UldManager != refreshedManager;

            if (NativeAddon.TryGetByPointer(ParentAddon, out var ownerAddon))
                ownerAddon.MarkNativeNodeListsDirty(needDrawList);
            else
            {
                if (needDrawList)
                    ParentAddon->UldManager.UpdateDrawNodeList();

                ParentAddon->UpdateCollisionNodeList(false);
            }
        }

        ParentAddon = null;

        foreach (var child in GetAllChildren(this))
            child.ParentAddon = null;
    }

    private void RemoveParentNodeReferences()
    {
        if (ParentNode is null) return;

        ParentNode.ChildNodes.Remove(this);
        ParentNode = null;
    }

    private void UpdateNative()
    {
        if (ResNode is null) return;

        // Set this node and all children to dirty to have the
        // game recalc their visible location.
        MarkDirty();

        ParentULDManager = ParentULDManager is null ?
                               GetULDManagerForNode(this) :
                               ParentULDManager;

        var isParentManagerRefreshed = false;

        if (ParentULDManager is not null)
        {
            isParentManagerRefreshed = AddToObjectList(ref *ParentULDManager);

            foreach (var child in GetLocalChildren(this))
                child.ParentULDManager = ParentULDManager;

            SetupTextAndNotifyLayout(ParentULDManager);
        }

        if (ParentAddon is not null)
        {
            if (ParentAddon->NameString is "NamePlate")
                DLog.Warning("不支持附加到 AddonNamePlate，请使用 OverlayScope。");

            var needDrawList = !isParentManagerRefreshed ||
                               ParentULDManager != &ParentAddon->UldManager;

            if (NativeAddon.TryGetByPointer(ParentAddon, out var ownerAddon))
                ownerAddon.MarkNativeNodeListsDirty(needDrawList);
            else
            {
                if (needDrawList)
                    ParentAddon->UldManager.UpdateDrawNodeList();

                ParentAddon->UpdateCollisionNodeList(false);
            }
        }
    }

    private void UpdateParentAddon
    (
        AtkResNode* node
    )
    {
        if (ParentNode is not null && ParentNode.ParentAddon is not null)
            ParentAddon = ParentNode.ParentAddon;
        else if (ParentAddon is null)
        {
            var targetParentAddon = RaptureAtkUnitManager.Instance()->GetAddonByNode(node);
            if (targetParentAddon is not null)
                ParentAddon = targetParentAddon;
        }

        if (ParentAddon is not null)
        {
            foreach (var child in GetAllChildren(this))
                child.ParentAddon = ParentAddon;
        }
    }

    private AtkUldManager* GetULDManagerForNode
    (
        AtkResNode* node
    )
    {
        if (node is null) return null;

        var targetNode = node;

        if (targetNode->GetNodeType() is NodeType.Component)
            targetNode = targetNode->ParentNode;

        // Try to get UldManager via the first parent that is a component
        while (targetNode is not null)
        {
            if (targetNode->GetNodeType() is NodeType.Component)
            {
                var componentNode = (AtkComponentNode*)targetNode;
                return &componentNode->Component->UldManager;
            }

            targetNode = targetNode->ParentNode;
        }

        // We failed to find a parent component, try to get a parent addon instead
        if (ParentAddon is not null)
            return &ParentAddon->UldManager;

        return null;
    }

    private static IEnumerable<NodeBase> GetAllChildren
    (
        NodeBase parent
    )
    {
        var stack = new Stack<NodeBase>();

        for (var index = parent.ChildNodes.Count - 1; index >= 0; index--)
            stack.Push(parent.ChildNodes[index]);

        while (stack.Count is not 0)
        {
            var child = stack.Pop();

            yield return child;

            for (var index = child.ChildNodes.Count - 1; index >= 0; index--)
                stack.Push(child.ChildNodes[index]);
        }
    }

    internal static IEnumerable<NodeBase> GetLocalChildren
    (
        NodeBase parent
    )
    {
        if (parent is ComponentNode) yield break;

        var stack = new Stack<NodeBase>();

        for (var index = parent.ChildNodes.Count - 1; index >= 0; index--)
            stack.Push(parent.ChildNodes[index]);

        while (stack.Count is not 0)
        {
            var child = stack.Pop();

            yield return child;

            if (child is ComponentNode) continue;

            for (var index = child.ChildNodes.Count - 1; index >= 0; index--)
                stack.Push(child.ChildNodes[index]);
        }
    }

    internal void SetupTextAndNotifyLayout
    (
        AtkUldManager* uldManager,
        bool           forceSetup = false
    )
    {
        if (uldManager is null)
            return;

        List<TextLayoutSnapshot>? snapshots = null;

        if (this is TextNode { IsDisposed: false, TextID: not 0 } selfTextNode)
            snapshots = [new(selfTextNode, selfTextNode.ResNode->NodeFlags.HasFlag(NodeFlags.Visible), selfTextNode.ResNode->Size)];

        foreach (var child in GetAllChildren(this))
        {
            if (child is not TextNode { IsDisposed: false, TextID: not 0 } textNode)
                continue;

            snapshots ??= [];
            snapshots.Add(new(textNode, textNode.ResNode->NodeFlags.HasFlag(NodeFlags.Visible), textNode.ResNode->Size));
        }

        if (snapshots is null &&
            !forceSetup)
            return;

        uldManager->SetupTextRecursive();

        if (snapshots is null)
            return;

        foreach (var snapshot in snapshots)
        {
            if (snapshot.Node.IsDisposed)
                continue;

            if (snapshot.Node.ResNode->NodeFlags.HasFlag(NodeFlags.Visible) != snapshot.Visible ||
                snapshot.Node.ResNode->Size                                 != snapshot.Size)
                snapshot.Node.NotifyParentLayoutInvalidated();
        }
    }

    private readonly record struct TextLayoutSnapshot
    (
        TextNode Node,
        bool     Visible,
        Vector2  Size
    );
}
