using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FFXIVClientStructs.Interop;
using FFXIVClientStructs.STD;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

/// <summary>
///     角色称号界面的代理，维护称号及成就列表并处理称号设置、排序和随机选择。
/// </summary>
[GenerateInterop]
[Inherits<AgentInterface>]
[Agent(AgentId.CharacterTitle)]
[StructLayout(LayoutKind.Explicit, Size = 120)]
public unsafe partial struct AgentCharacterTitle
{
    /// <summary>
    ///     按当前排序方式排列的称号条目缓存。
    /// </summary>
    [FieldOffset(40)]
    public StdVector<Pointer<TitleEntry>> Entries;

    /// <summary>
    ///     当前扫描到的成就表行号；负值表示需要从头扫描。
    /// </summary>
    [FieldOffset(64)]
    public int AchievementRowIndex;

    /// <summary>
    ///     界面数据加载状态；非零时等待称号列表数据准备完成。
    /// </summary>
    [FieldOffset(68)]
    public uint LoadingState;

    /// <summary>
    ///     当前正在编辑或已应用的称号行号。
    /// </summary>
    [FieldOffset(72)]
    public int CurrentTitleRowID;

    /// <summary>
    ///     右键菜单选中的条目在列表中的索引。
    /// </summary>
    [FieldOffset(76)]
    public int ContextMenuEntryIndex;

    /// <summary>
    ///     当前显示的页码（从 0 开始），每页最多显示 100 项。
    /// </summary>
    [FieldOffset(80)]
    public int PageIndex;

    /// <summary>
    ///     当前使用的排序模式。
    /// </summary>
    [FieldOffset(84)]
    public int SortMode;

    /// <summary>
    ///     等待称号表数据时的计时器，超过请求间隔后重新请求数据。
    /// </summary>
    [FieldOffset(88)]
    public float TitleListRequestTimer;

    /// <summary>
    ///     尚未确认提交的称号设置值，共五项。
    /// </summary>
    [FieldOffset(92)]
    [FixedSizeArray]
    internal FixedSizeArray5<int> PendingTitleIDsStorage;

    /// <summary>
    ///     当前角色称号界面的 addon ID。
    /// </summary>
    [FieldOffset(112)]
    public uint AddonID;

    /// <summary>
    ///     候选称号排序状态与界面启动参数。
    /// </summary>
    [FieldOffset(116)]
    public uint AddonOpenParameter;

    /// <summary>
    ///     称号列表中的一项，包含称号文字及其关联成就分类文字。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 328)]
    public struct TitleEntry
    {
        /// <summary>
        ///     称号表行号；0 表示“不使用称号”。
        /// </summary>
        [FieldOffset(0)]
        public ushort TitleRowID;

        /// <summary>
        ///     称号在游戏内的排序值。
        /// </summary>
        [FieldOffset(2)]
        public ushort Order;

        /// <summary>
        ///     关联成就的行号；无关联成就时为 0。
        /// </summary>
        [FieldOffset(4)]
        public uint AchievementRowID;

        /// <summary>
        ///     关联成就的顺序及分类顺序打包值。
        /// </summary>
        [FieldOffset(8)]
        public uint AchievementSortKey;

        /// <summary>
        ///     是否按玩家性别使用另一种称号文本。
        /// </summary>
        [FieldOffset(12)]
        public bool IsPrefix;

        /// <summary>
        ///     称号显示文本；称号表行号为 0 时保存“不使用称号”文本。
        /// </summary>
        [FieldOffset(16)]
        public Utf8String TitleText;

        /// <summary>
        ///     关联成就类别名称。
        /// </summary>
        [FieldOffset(120)]
        public Utf8String AchievementCategoryText;

        /// <summary>
        ///     关联成就名称。
        /// </summary>
        [FieldOffset(224)]
        public Utf8String AchievementName;
    }

    /// <summary>
    ///     构造角色称号代理并初始化列表及界面状态。
    /// </summary>
    [MemberFunction("40 53 48 83 EC ?? 48 8B D9 E8 ?? ?? ?? ?? 48 8D 05 ?? ?? ?? ?? C7 43 ?? ?? ?? ?? ?? 48 89 03 33 C0 48 89 43 ?? 48 89 43")]
    public partial AgentCharacterTitle* Ctor();

    /// <summary>
    ///     释放称号条目及代理持有的基类资源。
    /// </summary>
    [VirtualFunction(2)]
    public partial AgentCharacterTitle* DestroyAgent
    (
        byte freeFlags
    );

    /// <summary>
    ///     重新建立已解锁称号缓存并按默认值初始化排序信息。
    /// </summary>
    [MemberFunction("48 89 4C 24 ?? 53 55 41 55 41 57 48 83 EC ?? 4C 8B E9")]
    public partial void BuildTitleList();

    /// <summary>
    ///     释放称号条目及其中的文本，并将条目列表清空。
    /// </summary>
    [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 56 48 83 EC ?? 48 8B 41 ?? 33 DB")]
    public partial void ClearTitleList();

    /// <summary>
    ///     从成就表读取关联称号并更新称号条目的成就名称及分类排序数据。
    /// </summary>
    [MemberFunction("40 53 55 56 48 83 EC ?? 4C 89 74 24 ?? 33 ED")]
    public partial void ProcessAchievementRows();

    /// <summary>
    ///     应用给定的称号选择；选择值为零时从已解锁称号中随机选择。
    /// </summary>
    [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 56 57 41 54 41 56 41 57 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 4C 8B 25")]
    public partial void ApplyTitleSelection
    (
        int* titleIDs
    );

    /// <summary>
    ///     按指定模式重新排序称号条目并重置页码。
    /// </summary>
    [MemberFunction("48 89 5C 24 ?? 57 48 83 EC ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 ?? 48 8B D9 48 63 FA")]
    public partial void SortTitleEntries
    (
        int sortMode
    );

    /// <summary>
    ///     将当前称号、列表条目及分页信息写入称号窗口的界面值数组。
    /// </summary>
    [MemberFunction
        ("40 53 55 B8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 2B E0 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 89 B4 24 ?? ?? ?? ?? 48 8D 44 24 ?? 48 89 BC 24")]
    public partial void RefreshAddon();

    /// <summary>
    ///     打开角色称号界面；尚有未保存修改时先显示确认窗口。
    /// </summary>
    [VirtualFunction(3)]
    public partial void ShowAddon
    (
        bool disableShowTransition,
        uint unsetShowHideFlags
    );

    /// <summary>
    ///     关闭称号界面并取消未提交的数据处理。
    /// </summary>
    [VirtualFunction(5)]
    public partial void HideAddon
    (
        bool disableHideTransition,
        bool callCloseCallback,
        uint setShowHideFlags
    );

    /// <summary>
    ///     处理角色称号界面和确认窗口发送的回调事件。
    /// </summary>
    /// <param name="returnValues">返回值数组。</param>
    /// <param name="values">回调参数数组。</param>
    /// <param name="valueCount">回调参数数量。</param>
    /// <param name="eventKind">回调事件类型。</param>
    /// <returns>返回值数组。</returns>
    [VirtualFunction(0)]
    public partial AtkValue* ReceiveTitleEvent
    (
        AtkValue* returnValues,
        AtkValue* values,
        uint      valueCount,
        ulong     eventKind
    );

    /// <summary>
    ///     等待称号列表加载完成，并按需更新界面列表和成就数据。
    /// </summary>
    [VirtualFunction(7)]
    public partial void UpdateTitleData();

    /// <summary>
    ///     返回本地玩家当前装备的称号行号；没有本地玩家时返回无效值。
    /// </summary>
    [VirtualFunction(16)]
    public partial int GetCurrentTitleID();

    /// <summary>
    ///     将当前称号选择提交给角色表现容器并记录成功消息。
    /// </summary>
    [VirtualFunction(17)]
    public partial void ApplyTitle();
}
