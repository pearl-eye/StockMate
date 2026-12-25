using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.Interop;
using FFXIVClientStructs.STD;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

/// <summary>
///     角色称号选择代理，保存称号列表、当前筛选和选择结果。
/// </summary>
[GenerateInterop]
[Inherits<AgentInterface>]
[Agent(AgentId.CharacterTitleSelect)]
[StructLayout(LayoutKind.Explicit, Size = 136)]
public unsafe partial struct AgentCharacterTitleSelect
{
    /// <summary>
    ///     按当前排序方式排列的称号条目缓存。
    /// </summary>
    [FieldOffset(40)]
    public StdVector<Pointer<AgentCharacterTitle.TitleEntry>> Entries;

    /// <summary>
    ///     当前扫描到的成就表行号；负值表示需要从头扫描。
    /// </summary>
    [FieldOffset(64)]
    public int AchievementRowIndex;

    /// <summary>
    ///     界面数据加载状态。
    /// </summary>
    [FieldOffset(68)]
    public uint LoadingState;

    /// <summary>
    ///     当前选择的称号行号。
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
    ///     等待称号列表数据时的计时器。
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
    ///     当前角色称号选择界面的 addon ID。
    /// </summary>
    [FieldOffset(112)]
    public uint AddonID;

    /// <summary>
    ///     创建角色称号选择界面时传入的界面标志。
    /// </summary>
    [FieldOffset(116)]
    public ushort AddonFlags;

    /// <summary>
    ///     当前对话或事件选择的称号行号。
    /// </summary>
    [FieldOffset(120)]
    public ushort SelectedTitleRowID;

    /// <summary>
    ///     界面回调使用的上下文数据。
    /// </summary>
    [FieldOffset(128)]
    public nint CallbackContext;

    /// <summary>
    ///     构造角色称号选择代理并清零选择回调状态。
    /// </summary>
    [MemberFunction("40 53 48 83 EC ?? 48 8B D9 E8 ?? ?? ?? ?? 33 C9 C7 43 ?? ?? ?? ?? ?? 48 89 4B ?? 48 8D 05")]
    public partial AgentCharacterTitleSelect* Ctor();

    /// <summary>
    ///     释放称号条目及代理持有的基类资源。
    /// </summary>
    [VirtualFunction(2)]
    public partial AgentCharacterTitleSelect* DestroyAgent
    (
        byte freeFlags
    );

    /// <summary>
    ///     显示称号选择界面；该虚函数在此 Agent 中为空实现。
    /// </summary>
    [VirtualFunction(3)]
    public partial void ShowAddon();

    /// <summary>
    ///     返回创建 Agent 时保存的称号行号。
    /// </summary>
    [VirtualFunction(16)]
    public partial ushort GetSelectedTitleID();

    /// <summary>
    ///     把当前称号选择通过 Agent 回调接口发送给所属系统。
    /// </summary>
    [VirtualFunction(17)]
    public partial void SendSelection();
}
