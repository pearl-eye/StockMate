using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.NativeList;

/// <summary>
///     原生列表填充事件的内部路由接口。
/// </summary>
internal unsafe interface INativeListBinding
{
    /// <summary>
    ///     获取绑定的界面名称。
    /// </summary>
    string AddonName { get; }

    /// <summary>
    ///     处理普通列表项填充完成事件。
    /// </summary>
    /// <param name="addon">发生填充的界面。</param>
    /// <param name="renderer">本次填充的列表项渲染器。</param>
    /// <param name="itemIndex">本次填充的列表项索引。</param>
    /// <param name="skipPopulation">是否跳过了界面自身的数据填充回调。</param>
    void HandleListPopulate
    (
        AtkUnitBase*                  addon,
        AtkComponentListItemRenderer* renderer,
        int                           itemIndex,
        bool                          skipPopulation
    );

    /// <summary>
    ///     处理树形列表项填充完成事件。
    /// </summary>
    /// <param name="addon">发生填充的界面。</param>
    /// <param name="treeList">发生填充的树形列表。</param>
    /// <param name="itemIndex">本次填充的列表项索引。</param>
    /// <param name="item">本次填充的树形列表项。</param>
    /// <param name="renderer">本次填充的列表项渲染器。</param>
    /// <param name="isDragging">是否为拖动中的预览渲染器。</param>
    void HandleTreePopulate
    (
        AtkUnitBase*                  addon,
        AtkComponentTreeList*         treeList,
        int                           itemIndex,
        AtkComponentTreeListItem*     item,
        AtkComponentListItemRenderer* renderer,
        bool                          isDragging
    );
}
