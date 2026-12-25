using AddonToolkit.BaseTypes;
using AddonToolkit.Enums;

namespace AddonToolkit.Overlay;

/// <summary>
///     用于托管一组覆盖层节点与层级帧前更新回调的作用域句柄，释放时自动清理作用域内注册的全部资源。
/// </summary>
public sealed class OverlayScope : IDisposable
{
    private readonly List<OverlayNode>      ownedNodes     = [];
    private readonly List<PreUpdateBinding> ownedCallbacks = [];

    private bool isDisposed;

    /// <summary>
    ///     获取当前作用域托管的只读覆盖层节点列表。
    /// </summary>
    public IReadOnlyList<OverlayNode> Nodes => ownedNodes;

    /// <summary>
    ///     获取当前作用域是否为空（未托管任何节点或更新回调）。
    /// </summary>
    public bool IsEmpty => ownedNodes.Count == 0 && ownedCallbacks.Count == 0;

    /// <summary>
    ///     构造覆盖层作用域实例。
    /// </summary>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public OverlayScope() => OverlayHost.Initialize();

    /// <summary>
    ///     释放作用域内注册的全部覆盖层节点与层级更新回调。
    /// </summary>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public void Dispose()
    {
        if (isDisposed)
            return;

        isDisposed = true;
        ClearCallbacks();
        Clear(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    ///     将指定覆盖层节点注册到其对应的覆盖层，并返回该节点实例。
    /// </summary>
    /// <typeparam name="TNode">覆盖层节点类型。</typeparam>
    /// <param name="node">要注册的覆盖层节点。</param>
    /// <returns>传入的节点实例，便于链式或内联赋值。</returns>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public TNode Add<TNode>
    (
        TNode node
    ) where TNode : OverlayNode
    {
        ArgumentNullException.ThrowIfNull((object)node, nameof(node));

        if (isDisposed || ownedNodes.Contains(node))
            return node;

        ownedNodes.Add(node);
        OverlayHost.RegisterNode(node);
        return node;
    }

    /// <summary>
    ///     将任意普通界面节点包装为 <see cref="OverlayNode" /> 并注册到指定覆盖层，适合无需派生子类的轻量覆盖层。
    /// </summary>
    /// <param name="content">要挂载到覆盖层中的内容节点。</param>
    /// <param name="layer">目标覆盖层深度层级。</param>
    /// <param name="visibility">自动隐藏策略。</param>
    /// <param name="useGlobalScale">是否跟随全局界面缩放。</param>
    /// <param name="onUpdate">可选的每帧更新回调。</param>
    /// <returns>创建的覆盖层包装节点。</returns>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public OverlayNode Add
    (
        NodeBase             content,
        OverlayLayer         layer          = OverlayLayer.Foreground,
        OverlayVisibility    visibility     = OverlayVisibility.Default,
        bool                 useGlobalScale = false,
        Action<OverlayNode>? onUpdate       = null
    )
    {
        ArgumentNullException.ThrowIfNull((object)content, nameof(content));

        var wrapper = new OverlayNode
        {
            Layer          = layer,
            Visibility     = visibility,
            UseGlobalScale = useGlobalScale
        };

        if (onUpdate is not null)
            wrapper.Updating += onUpdate;

        content.AttachNode(wrapper);
        return Add(wrapper);
    }

    /// <summary>
    ///     从当前作用域与覆盖层注销指定节点。
    /// </summary>
    /// <param name="node">要移除的覆盖层节点。</param>
    /// <param name="dispose">为 <see langword="true" /> 时同时释放该节点；否则仅从覆盖层分离。</param>
    /// <returns>若该节点属于当前作用域且已移除则返回 <see langword="true" />。</returns>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public bool Remove
    (
        OverlayNode node,
        bool        dispose = true
    )
    {
        ArgumentNullException.ThrowIfNull((object)node, nameof(node));

        if (!ownedNodes.Remove(node))
            return false;

        OverlayHost.UnregisterNode(node, dispose);
        return true;
    }

    /// <summary>
    ///     注销当前作用域持有的全部覆盖层节点。
    /// </summary>
    /// <param name="dispose">为 <see langword="true" /> 时同时释放这些节点；否则仅从覆盖层分离。</param>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public void Clear
    (
        bool dispose = true
    )
    {
        if (ownedNodes.Count == 0)
            return;

        var nodes = ownedNodes.ToArray();
        ownedNodes.Clear();

        foreach (var node in nodes)
            OverlayHost.UnregisterNode(node, dispose);
    }

    /// <summary>
    ///     为指定覆盖层注册帧前更新回调，该回调会在每帧该层级所有 <see cref="OverlayNode" /> 更新之前执行。
    ///     适合准备多个节点共享的投影矩阵、玩家坐标或队伍状态，无需创建虚拟占位节点。
    /// </summary>
    /// <param name="layer">目标覆盖层深度层级。</param>
    /// <param name="callback">每帧执行的回调方法。</param>
    /// <returns>可提前释放以取消订阅的句柄；作用域释放时也会自动取消订阅。</returns>
    /// <remarks>
    ///     必须在游戏主线程中调用。
    /// </remarks>
    public IDisposable OnLayerUpdate
    (
        OverlayLayer layer,
        Action       callback
    )
    {
        ArgumentNullException.ThrowIfNull(callback);

        var binding = new PreUpdateBinding(this, layer, callback);

        if (isDisposed)
            return binding;

        ownedCallbacks.Add(binding);
        OverlayHost.RegisterPreUpdate(layer, callback);
        return binding;
    }

    private void RemoveCallback
    (
        PreUpdateBinding binding
    )
    {
        if (!ownedCallbacks.Remove(binding))
            return;

        OverlayHost.UnregisterPreUpdate(binding.Layer, binding.Callback);
    }

    private void ClearCallbacks()
    {
        if (ownedCallbacks.Count == 0)
            return;

        var bindings = ownedCallbacks.ToArray();
        ownedCallbacks.Clear();

        foreach (var binding in bindings)
            OverlayHost.UnregisterPreUpdate(binding.Layer, binding.Callback);
    }

    private sealed class PreUpdateBinding
    (
        OverlayScope scope,
        OverlayLayer layer,
        Action       callback
    ) : IDisposable
    {
        private bool isDisposed;

        internal OverlayLayer Layer    => layer;
        internal Action       Callback => callback;

        public void Dispose()
        {
            if (isDisposed)
                return;

            isDisposed = true;
            scope.RemoveCallback(this);
        }
    }
}
