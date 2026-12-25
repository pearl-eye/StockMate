using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.NativeList;

/// <summary>
///     描述一次原生列表项填充的上下文，仅在填充回调期间有效。
/// </summary>
/// <typeparam name="TAddon">目标界面的结构类型。</typeparam>
public readonly unsafe ref struct NativeListItemContext<TAddon> where TAddon : unmanaged
{
    /// <summary>
    ///     初始化一次列表项填充上下文。
    /// </summary>
    /// <param name="addon">发生填充的界面。</param>
    /// <param name="list">发生填充的列表。</param>
    /// <param name="treeList">发生填充的树形列表，普通列表为 <c>null</c>。</param>
    /// <param name="renderer">本次填充的列表项渲染器。</param>
    /// <param name="treeItem">本次填充的树形列表项，普通列表为 <c>null</c>。</param>
    /// <param name="itemIndex">本次填充的列表项索引。</param>
    /// <param name="isDragging">是否为拖动中的预览渲染器。</param>
    /// <param name="isSkippedPopulation">是否跳过了界面自身的数据填充回调。</param>
    internal NativeListItemContext
    (
        TAddon*                       addon,
        AtkComponentList*             list,
        AtkComponentTreeList*         treeList,
        AtkComponentListItemRenderer* renderer,
        AtkComponentTreeListItem*     treeItem,
        int                           itemIndex,
        bool                          isDragging,
        bool                          isSkippedPopulation
    )
    {
        Addon               = addon;
        List                = list;
        TreeList            = treeList;
        Renderer            = renderer;
        TreeItem            = treeItem;
        ItemIndex           = itemIndex;
        IsDragging          = isDragging;
        IsSkippedPopulation = isSkippedPopulation;
    }

    /// <summary>
    ///     获取发生填充的界面。
    /// </summary>
    public TAddon* Addon { get; }

    /// <summary>
    ///     获取发生填充的列表。
    /// </summary>
    public AtkComponentList* List { get; }

    /// <summary>
    ///     获取发生填充的树形列表，普通列表为 <c>null</c>。
    /// </summary>
    public AtkComponentTreeList* TreeList { get; }

    /// <summary>
    ///     获取本次填充的列表项渲染器。
    /// </summary>
    public AtkComponentListItemRenderer* Renderer { get; }

    /// <summary>
    ///     获取本次填充的树形列表项，普通列表为 <c>null</c>。
    /// </summary>
    public AtkComponentTreeListItem* TreeItem { get; }

    /// <summary>
    ///     获取本次填充的列表项索引，同时也是从列表数据源读取数据时使用的索引。
    /// </summary>
    public int ItemIndex { get; }

    /// <summary>
    ///     获取该渲染器所属节点的节点 ID，用于区分列表中的渲染器槽位。
    /// </summary>
    public uint SlotNodeID => Renderer is null ||
                              Renderer->OwnerNode is null ?
                                  0 :
                                  Renderer->OwnerNode->NodeId;

    /// <summary>
    ///     获取本次填充是否作用于拖动中的预览渲染器。
    /// </summary>
    public bool IsDragging { get; }

    /// <summary>
    ///     获取本次填充是否跳过了界面自身的数据填充回调。
    /// </summary>
    public bool IsSkippedPopulation { get; }

    /// <summary>
    ///     获取该渲染器模板节点的数量。
    /// </summary>
    public int RowTemplateNodeCount => Renderer is null ?
                                           0 :
                                           Renderer->RowTemplateNodeCountByte;

    /// <summary>
    ///     获取指定索引的模板节点。
    /// </summary>
    /// <param name="index">模板节点索引。</param>
    /// <returns>对应的模板节点；索引越界时返回 <c>null</c>。</returns>
    public AtkResNode* GetTemplateNode
    (
        int index
    )
    {
        if (Renderer is null ||
            index < 0        ||
            index >= RowTemplateNodeCount)
            return null;

        return RowTemplateNodeCount is 1 ?
                   Renderer->RowTemplateNode :
                   Renderer->RowTemplateNodeList[index];
    }

    /// <summary>
    ///     获取指定索引的模板节点并转换为目标类型。
    /// </summary>
    /// <param name="index">模板节点索引。</param>
    /// <typeparam name="TNode">目标节点类型。</typeparam>
    /// <returns>对应的模板节点；索引越界时返回 <c>null</c>。</returns>
    public TNode* GetTemplateNode<TNode>
    (
        int index
    ) where TNode : unmanaged
        => (TNode*)GetTemplateNode(index);

    /// <summary>
    ///     尝试读取树形列表项中指定索引的数值。
    /// </summary>
    /// <param name="index">数值索引。</param>
    /// <param name="value">读取到的数值。</param>
    /// <returns>读取成功时返回 <c>true</c>。</returns>
    public bool TryGetUInt
    (
        int      index,
        out uint value
    )
    {
        value = 0;

        if (TreeItem is null ||
            index < 0        ||
            index >= TreeItem->UIntValues.LongCount)
            return false;

        value = TreeItem->UIntValues[index];
        return true;
    }

    /// <summary>
    ///     读取树形列表项中指定索引的数值。
    /// </summary>
    /// <param name="index">数值索引。</param>
    /// <returns>对应的数值；不可用时返回 0。</returns>
    public uint GetUInt
    (
        int index
    )
    {
        TryGetUInt(index, out var value);
        return value;
    }

    /// <summary>
    ///     读取树形列表项中指定索引的字符串。
    /// </summary>
    /// <param name="index">字符串索引。</param>
    /// <returns>对应的字符串；不可用时返回空字符串。</returns>
    public string GetString
    (
        int index
    )
    {
        if (TreeItem is null ||
            index < 0        ||
            index >= TreeItem->StringValues.LongCount)
            return string.Empty;

        return TreeItem->StringValues[index].ToString();
    }
}
