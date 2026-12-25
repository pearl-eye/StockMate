using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.NativeList;

/// <summary>
///     一个原生列表渲染器槽位的托管状态，持有附加到该槽位的节点树并同步其碰撞注册。
/// </summary>
public sealed unsafe class NativeListSlot
{
    private readonly List<NodeBase> ownedNodes = [];

    private readonly List<NodeBase> registeredCollisionNodes = [];

    internal NativeListSlot
    (
        uint nodeID
    ) =>
        NodeID = nodeID;

    /// <summary>
    ///     获取该槽位所属渲染器节点的节点 ID。
    /// </summary>
    public uint NodeID { get; }

    /// <summary>
    ///     将节点树附加到列表项渲染器，并由该槽位托管其生命周期与碰撞注册。
    /// </summary>
    /// <param name="node">要附加的节点树根节点。</param>
    /// <param name="renderer">目标列表项渲染器。</param>
    /// <param name="position">相对渲染器节点的插入位置。</param>
    /// <remarks>
    ///     节点树中所有带有碰撞标志的节点会自动注册到渲染器的碰撞节点列表中。该方法必须在游戏主线程调用。
    /// </remarks>
    public void AttachNode
    (
        NodeBase                      node,
        AtkComponentListItemRenderer* renderer,
        NodePosition                  position = NodePosition.AsLastChild
    )
    {
        if (node.ResNode is null ||
            renderer is null     ||
            renderer->OwnerNode is null)
            return;

        if (!ownedNodes.Contains(node))
        {
            node.AttachNode(renderer->OwnerNode, position);
            ownedNodes.Add(node);
        }

        SyncCollisionNodes(renderer);
    }

    /// <summary>
    ///     重新扫描已附加的节点树，并将带有碰撞标志的节点同步到渲染器的碰撞节点列表。
    /// </summary>
    /// <param name="renderer">目标列表项渲染器。</param>
    /// <remarks>
    ///     该方法必须在游戏主线程调用。
    /// </remarks>
    public void SyncCollisionNodes
    (
        AtkComponentListItemRenderer* renderer
    )
    {
        if (renderer is null)
            return;

        var desired = new List<NodeBase>();

        foreach (var owned in ownedNodes)
            CollectCollisionNodes(owned, desired);

        foreach (var registered in registeredCollisionNodes)
        {
            if (desired.Contains(registered))
                continue;

            RemoveFromCollisionList(renderer, registered.ResNode);
        }

        List<NodeBase> toInsert = [];

        foreach (var node in desired)
        {
            if (registeredCollisionNodes.Contains(node))
                continue;

            toInsert.Add(node);
        }

        if (toInsert.Count > 0)
            InsertIntoCollisionList(renderer, toInsert);

        registeredCollisionNodes.Clear();
        registeredCollisionNodes.AddRange(desired);
    }

    internal void DetachAndDispose
    (
        AtkComponentListItemRenderer* renderer
    )
    {
        if (renderer is not null &&
            renderer->CollisionNodeList is not null)
        {
            foreach (var node in registeredCollisionNodes)
            {
                RemoveFromCollisionList(renderer, node.ResNode);

                if (renderer->EventNode == node.ResNode)
                    renderer->EventNode = null;
            }
        }

        registeredCollisionNodes.Clear();

        for (var index = ownedNodes.Count - 1; index >= 0; index--)
            ownedNodes[index].Dispose();

        ownedNodes.Clear();
    }

    internal void SetVisible
    (
        bool visible
    )
    {
        foreach (var node in ownedNodes)
        {
            if (node.IsDisposed)
                continue;

            node.IsVisible = visible;
        }
    }

    private static void CollectCollisionNodes
    (
        NodeBase       node,
        List<NodeBase> result
    )
    {
        var stack = new Stack<NodeBase>();
        stack.Push(node);

        while (stack.Count is not 0)
        {
            var current = stack.Pop();

            if (!current.IsDisposed                                              &&
                current.ResNode is not null                                      &&
                (current.ResNode->NodeFlags & NodeFlags.HasCollision) is not 0   &&
                (current.ResNode->NodeFlags & NodeFlags.RespondToMouse) is not 0 &&
                !result.Contains(current))
                result.Add(current);

            for (var index = current.ChildNodes.Count - 1; index >= 0; index--)
                stack.Push(current.ChildNodes[index]);
        }
    }

    private static void InsertIntoCollisionList
    (
        AtkComponentListItemRenderer* renderer,
        List<NodeBase>                nodes
    )
    {
        var addCount = nodes.Count;
        var count    = renderer->CollisionNodeListCount;
        var buffer   = (AtkResNode**)IMemorySpace.GetUISpace()->Reallocate<nint>(renderer->CollisionNodeList, count + addCount);

        for (var index = count - 1; index >= 0; index--)
            buffer[index + addCount] = buffer[index];

        for (var index = 0; index < addCount; index++)
            buffer[index] = nodes[index].ResNode;

        renderer->CollisionNodeList      =  buffer;
        renderer->CollisionNodeListCount += (ushort)addCount;
    }

    private static void RemoveFromCollisionList
    (
        AtkComponentListItemRenderer* renderer,
        AtkResNode*                   node
    )
    {
        if (node is null ||
            renderer->CollisionNodeList is null)
            return;

        for (var index = 0; index < renderer->CollisionNodeListCount; index++)
        {
            if (renderer->CollisionNodeList[index] != node)
                continue;

            renderer->CollisionNodeListCount--;

            for (var next = index; next < renderer->CollisionNodeListCount; next++)
                renderer->CollisionNodeList[next] = renderer->CollisionNodeList[next + 1];

            renderer->CollisionNodeList[renderer->CollisionNodeListCount] = null;
            break;
        }
    }
}
