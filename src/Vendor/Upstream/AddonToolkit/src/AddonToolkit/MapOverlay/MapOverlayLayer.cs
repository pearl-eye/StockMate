using AddonToolkit.Nodes;

namespace AddonToolkit.MapOverlay;

/// <summary>
///     大地图上的独立覆盖图层句柄，支持按地图索引管理覆盖节点、图层排序与空白区域点击回调。
/// </summary>
public sealed class MapOverlayLayer : IDisposable
{
    private readonly List<MapOverlayNode>                   allNodes      = [];
    private readonly Dictionary<uint, List<MapOverlayNode>> nodesByMap    = [];
    private readonly List<MapOverlayNode>                   globalNodes   = [];
    private readonly List<MapOverlayNode>                   activeNodes   = [];
    private readonly HashSet<MapOverlayNode>                attachedNodes = [];

    private bool isDisposed;

    internal ResNode? ContainerNode { get; set; }

    internal bool IsStructureDirty { get; set; } = true;

    internal bool IsLayoutDirty { get; set; } = true;

    internal bool IsOrderDirty { get; set; }

    internal uint ActiveMapID { get; private set; }

    internal IReadOnlyList<MapOverlayNode> ActiveNodes => activeNodes;

    /// <summary>
    ///     获取该图层当前是否已启用并注册到全局大地图宿主。
    /// </summary>
    public bool IsEnabled { get; private set; }

    /// <summary>
    ///     获取该图层当前包含的全部覆盖节点只读视图。
    /// </summary>
    public IReadOnlyList<MapOverlayNode> Nodes => allNodes;

    /// <summary>
    ///     获取或设置该图层的整体可见性。
    /// </summary>
    public bool IsVisible
    {
        get;
        set
        {
            if (field == value)
                return;

            field         = value;
            IsLayoutDirty = true;
        }
    } = true;

    /// <summary>
    ///     获取或设置该图层的渲染排序权重，数值越大越靠上显示。
    /// </summary>
    public int ZOrder
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            AreaMapOverlayHost.NotifyLayerOrderChanged();
        }
    }

    /// <summary>
    ///     获取或设置该图层默认叠加到所有节点的联动可见性策略。
    /// </summary>
    public MapOverlayVisibilityMode VisibilityMode
    {
        get;
        set
        {
            if (field == value)
                return;

            field         = value;
            IsLayoutDirty = true;
        }
    } = MapOverlayVisibilityMode.Always;

    /// <summary>
    ///     获取或设置是否在自定义覆盖图层之上保留游戏旗标可见（由全局宿主统一渲染唯一一份）。
    /// </summary>
    public bool ShowFlagOnTop
    {
        get;
        set
        {
            if (field == value)
                return;

            field = value;
            AreaMapOverlayHost.NotifyFlagPreferenceChanged();
        }
    } = true;

    /// <summary>
    ///     获取或设置鼠标左键点击大地图空白区域时触发的回调。
    /// </summary>
    public Action<MapClickEventArgs>? OnMapClick { get; set; }

    /// <summary>
    ///     获取或设置鼠标右键点击大地图空白区域时触发的回调。
    /// </summary>
    public Action<MapClickEventArgs>? OnMapRightClick { get; set; }

    /// <summary>
    ///     启用该图层并将其注册到全局大地图宿主。
    /// </summary>
    public void Enable()
    {
        if (IsEnabled || isDisposed)
            return;

        IsEnabled        = true;
        IsStructureDirty = true;
        IsLayoutDirty    = true;
        AreaMapOverlayHost.RegisterLayer(this);
    }

    /// <summary>
    ///     禁用该图层并从大地图上卸载其节点（不会释放节点实例，可再次启用）。
    /// </summary>
    public void Disable()
    {
        if (!IsEnabled)
            return;

        IsEnabled = false;
        AreaMapOverlayHost.UnregisterLayer(this);
    }

    /// <summary>
    ///     向该图层添加一个大地图覆盖节点。
    /// </summary>
    /// <param name="node">要添加的覆盖节点实例。</param>
    public void AddNode
    (
        MapOverlayNode node
    )
    {
        ObjectDisposedException.ThrowIf(isDisposed, this);
        ArgumentNullException.ThrowIfNull((object?)node, nameof(node));

        if (node.OwnerLayer == this)
            return;

        if (node.OwnerLayer is not null)
            throw new InvalidOperationException("该地图覆盖节点已归属于其他 MapOverlayLayer，请先将其移除。");

        node.OwnerLayer = this;
        allNodes.Add(node);
        IndexNode(node);

        IsStructureDirty = true;
        IsLayoutDirty    = true;
    }

    /// <summary>
    ///     向该图层批量添加多个大地图覆盖节点。
    /// </summary>
    /// <param name="nodes">要添加的覆盖节点集合。</param>
    public void AddNodes
    (
        IEnumerable<MapOverlayNode> nodes
    )
    {
        ArgumentNullException.ThrowIfNull(nodes);

        foreach (var node in nodes)
            AddNode(node);
    }

    /// <summary>
    ///     从该图层移除指定覆盖节点，并按需释放其原生资源。
    /// </summary>
    /// <param name="node">要移除的覆盖节点。</param>
    /// <param name="dispose">是否在移除后立即释放节点，默认为 <see langword="true" />。</param>
    /// <returns>若节点原本属于该图层并已成功移除则返回 <see langword="true" />。</returns>
    public bool RemoveNode
    (
        MapOverlayNode node,
        bool           dispose = true
    )
    {
        ArgumentNullException.ThrowIfNull((object?)node, nameof(node));

        if (node.OwnerLayer != this)
            return false;

        allNodes.Remove(node);
        UnindexNode(node, node.MapID, node.AllowAnyMap);
        activeNodes.Remove(node);

        if (attachedNodes.Remove(node))
        {
            node.ClearHoverAndTooltip();
            node.DetachNode();
            AreaMapOverlayHost.MarkCollisionSyncNeeded();
        }

        node.OwnerLayer  = null;
        IsStructureDirty = true;
        IsLayoutDirty    = true;

        if (dispose)
            node.Dispose();

        return true;
    }

    /// <summary>
    ///     清空该图层中的全部覆盖节点，并按需释放其原生资源。
    /// </summary>
    /// <param name="dispose">是否释放全部节点，默认为 <see langword="true" />。</param>
    public void ClearNodes
    (
        bool dispose = true
    )
    {
        if (allNodes.Count is 0)
            return;

        var hadAttached = attachedNodes.Count > 0;

        foreach (var node in allNodes)
        {
            node.ClearHoverAndTooltip();

            if (attachedNodes.Remove(node))
                node.DetachNode();

            node.OwnerLayer = null;

            if (dispose)
                node.Dispose();
        }

        allNodes.Clear();
        nodesByMap.Clear();
        globalNodes.Clear();
        activeNodes.Clear();
        attachedNodes.Clear();

        IsStructureDirty = true;
        IsLayoutDirty    = true;

        if (hadAttached)
            AreaMapOverlayHost.MarkCollisionSyncNeeded();
    }

    /// <summary>
    ///     禁用该图层并释放其包含的全部覆盖节点。
    /// </summary>
    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        Disable();
        ClearNodes();
    }

    internal void MarkLayoutDirty() =>
        IsLayoutDirty = true;

    internal void NotifyNodeOrderChanged()
    {
        IsOrderDirty     = true;
        IsStructureDirty = true;
    }

    internal void NotifyNodeMapBindingChanged
    (
        MapOverlayNode node,
        uint           previousMapID,
        bool           previousAllowAnyMap
    )
    {
        UnindexNode(node, previousMapID, previousAllowAnyMap);
        IndexNode(node);
        IsStructureDirty = true;
        IsLayoutDirty    = true;
    }

    internal bool SyncActiveNodesForMap
    (
        uint mapID
    )
    {
        if (ContainerNode is null)
            return false;

        if (!IsStructureDirty && !IsOrderDirty && ActiveMapID == mapID)
            return false;

        ActiveMapID      = mapID;
        IsStructureDirty = false;

        activeNodes.Clear();

        if (nodesByMap.TryGetValue(mapID, out var mapNodes))
        {
            foreach (var node in mapNodes)
            {
                if (!node.IsDisposed)
                    activeNodes.Add(node);
            }
        }

        foreach (var node in globalNodes)
        {
            if (!node.IsDisposed)
                activeNodes.Add(node);
        }

        var hasDistinctZOrder = false;

        if (activeNodes.Count > 1)
        {
            var firstZ = activeNodes[0].ZOrder;

            for (var i = 1; i < activeNodes.Count; i++)
            {
                if (activeNodes[i].ZOrder != firstZ)
                {
                    hasDistinctZOrder = true;
                    break;
                }
            }
        }

        if (hasDistinctZOrder)
            activeNodes.Sort(static (a, b) => a.ZOrder.CompareTo(b.ZOrder));

        var collisionDirty = false;
        var reorderNeeded  = IsOrderDirty || hasDistinctZOrder;
        IsOrderDirty = false;

        if (attachedNodes.Count > 0)
        {
            if (reorderNeeded)
            {
                foreach (var attached in attachedNodes)
                {
                    attached.ClearHoverAndTooltip();
                    attached.DetachNode();
                    collisionDirty = true;
                }

                attachedNodes.Clear();
            }
            else
            {
                var activeSet = activeNodes.Count > 0 ?
                                    new HashSet<MapOverlayNode>(activeNodes) :
                                    null;

                List<MapOverlayNode>? toDetach = null;

                foreach (var attached in attachedNodes)
                {
                    if (activeSet is not null && activeSet.Contains(attached))
                        continue;

                    toDetach ??= [];
                    toDetach.Add(attached);
                }

                if (toDetach is not null)
                {
                    foreach (var detached in toDetach)
                    {
                        detached.ClearHoverAndTooltip();
                        detached.DetachNode();
                        attachedNodes.Remove(detached);
                        collisionDirty = true;
                    }
                }
            }
        }

        foreach (var node in activeNodes)
        {
            if (!attachedNodes.Add(node))
                continue;

            node.AttachNode(ContainerNode);
            node.MarkLayoutDirty();
            collisionDirty = true;
        }

        return collisionDirty;
    }

    internal void DetachAllFromHost()
    {
        foreach (var node in attachedNodes)
        {
            node.ClearHoverAndTooltip();

            if (!node.IsDisposed)
                node.DetachNode();
        }

        attachedNodes.Clear();
        activeNodes.Clear();
        ActiveMapID      = 0;
        IsStructureDirty = true;
        IsLayoutDirty    = true;
    }

    private void IndexNode
    (
        MapOverlayNode node
    )
    {
        if (node.AllowAnyMap)
        {
            globalNodes.Add(node);
            return;
        }

        if (!nodesByMap.TryGetValue(node.MapID, out var list))
        {
            list                   = [];
            nodesByMap[node.MapID] = list;
        }

        list.Add(node);
    }

    private void UnindexNode
    (
        MapOverlayNode node,
        uint           previousMapID,
        bool           previousAllowAnyMap
    )
    {
        if (previousAllowAnyMap)
        {
            globalNodes.Remove(node);
            return;
        }

        if (!nodesByMap.TryGetValue(previousMapID, out var list))
            return;

        list.Remove(node);

        if (list.Count is 0)
            nodesByMap.Remove(previousMapID);
    }
}
