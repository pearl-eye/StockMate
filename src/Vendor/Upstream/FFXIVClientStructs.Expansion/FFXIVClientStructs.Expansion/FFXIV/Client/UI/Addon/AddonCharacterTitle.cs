using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon;

/// <summary>
///     角色称号窗口，显示称号列表、称号预览、排序选项和分页控件。
/// </summary>
[GenerateInterop]
[Inherits<AtkUnitBase>]
[Addon("CharacterTitle")]
[StructLayout(LayoutKind.Explicit, Size = 656)]
public unsafe partial struct AddonCharacterTitle
{
    /// <summary>
    ///     称号列表组件，对应界面节点 13。
    /// </summary>
    [FieldOffset(568)]
    public AtkComponentList* TitleList;

    /// <summary>
    ///     当前页条目范围文本节点，对应界面节点 19。
    /// </summary>
    [FieldOffset(576)]
    public AtkTextNode* PageRangeTextNode;

    /// <summary>
    ///     上一页按钮，对应界面节点 17。
    /// </summary>
    [FieldOffset(584)]
    public AtkComponentButton* PreviousPageButton;

    /// <summary>
    ///     下一页按钮，对应界面节点 18。
    /// </summary>
    [FieldOffset(592)]
    public AtkComponentButton* NextPageButton;

    /// <summary>
    ///     选中称号的显示文本节点，对应界面节点 4。
    /// </summary>
    [FieldOffset(600)]
    public AtkTextNode* SelectedTitleTextNode;

    /// <summary>
    ///     玩家角色名称文本节点，对应界面节点 5。
    /// </summary>
    [FieldOffset(608)]
    public AtkTextNode* CharacterNameTextNode;

    /// <summary>
    ///     当前称号预览时间线节点，对应界面节点 2。
    /// </summary>
    [FieldOffset(616)]
    public AtkResNode* TitlePreviewNode;

    /// <summary>
    ///     排序方式下拉列表，对应界面节点 7。
    /// </summary>
    [FieldOffset(624)]
    public AtkComponentDropDownList* SortOrderDropDown;

    /// <summary>
    ///     排序下拉列表的三个选项文本，由代理传入并供下拉列表使用。
    /// </summary>
    [FieldOffset(632)]
    [FixedSizeArray]
    internal FixedSizeArray3<nint> SortOrderLabelsStorage;

    /// <summary>
    ///     释放窗口并按标志决定是否同时释放窗口占用的内存。
    /// </summary>
    [VirtualFunction(0)]
    public partial AtkUnitBase* PrepareDestructor
    (
        byte freeFlags
    );

    /// <summary>
    ///     接收窗口控件事件并将操作转换为角色称号代理回调。
    /// </summary>
    [VirtualFunction(2)]
    public partial void ReceiveAddonEvent
    (
        AtkEventType  eventType,
        int           eventParam,
        AtkEvent*     atkEvent,
        AtkEventData* atkEventData
    );

    /// <summary>
    ///     根据界面数据刷新称号列表、预览文本、分页按钮与排序状态。
    /// </summary>
    [VirtualFunction(51)]
    public partial bool RefreshAddon
    (
        uint      valueCount,
        AtkValue* values
    );

    /// <summary>
    ///     初始化窗口并应用所属父窗口的阻塞状态。
    /// </summary>
    [VirtualFunction(41)]
    public partial void InitializeAddon();

    /// <summary>
    ///     销毁窗口前解除该窗口的悬停提示。
    /// </summary>
    [VirtualFunction(42)]
    public partial void FinalizeAddon();

    /// <summary>
    ///     加载角色称号窗口的 ULD 布局资源。
    /// </summary>
    [VirtualFunction(46)]
    public partial bool LoadAddonULD();

    /// <summary>
    ///     窗口隐藏时向所属 Agent 发送关闭回调。
    /// </summary>
    [VirtualFunction(16)]
    public partial bool HideAddon2();

    /// <summary>
    ///     处理确认键及分页快捷键输入。
    /// </summary>
    [VirtualFunction(57)]
    public partial bool ProcessCustomInput
    (
        AtkEventData.AtkInputData* inputData
    );

    /// <summary>
    ///     建立窗口控件节点、注册节点事件并设置排序标签与说明提示。
    /// </summary>
    [VirtualFunction(49)]
    public partial void SetupAddon
    (
        uint      valueCount,
        AtkValue* values
    );

    /// <summary>
    ///     就地构造角色称号窗口及其界面状态。
    /// </summary>
    [MemberFunction
        ("48 89 5C 24 ?? 57 48 83 EC ?? 48 8B D9 E8 ?? ?? ?? ?? 80 8B ?? ?? ?? ?? ?? 48 8D 05 ?? ?? ?? ?? 33 FF 48 89 03 B8 ?? ?? ?? ?? 48 89 BB ?? ?? ?? ?? 41 B0")]
    public partial AddonCharacterTitle* Ctor();

    /// <summary>
    ///     在指定列表行的节点中显示称号文本、成就分类及选中状态。
    /// </summary>
    [MemberFunction("48 89 6C 24 ?? 57 48 83 EC ?? B8 ?? ?? ?? ?? 49 8B F8")]
    public partial void RenderTitleRow
    (
        int          index,
        AtkResNode** nodes
    );
}
