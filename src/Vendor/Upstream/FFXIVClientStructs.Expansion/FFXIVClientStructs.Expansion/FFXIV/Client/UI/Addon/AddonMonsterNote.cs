using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon;

/// <summary>
///     讨伐笔记窗口，显示种类单选页签、讨伐等级列表、筛选下拉框与怪物树形列表。
/// </summary>
[GenerateInterop]
[Inherits<AtkUnitBase>]
[Addon("MonsterNote")]
[StructLayout(LayoutKind.Explicit, Size = 3384)]
public unsafe partial struct AddonMonsterNote
{
    /// <summary>
    ///     顶部十个种类页签（前九项为基础职业，第十项为所属大国防联军），对应界面节点 4 至 13。
    /// </summary>
    [FieldOffset(568)]
    [FixedSizeArray]
    internal FixedSizeArray10<CategoryTab> CategoryTabsStorage;

    /// <summary>
    ///     当前选中的种类页签索引（0 至 8 为职业，9 为大国防联军）。
    /// </summary>
    [FieldOffset(808)]
    public int SelectedCategoryIndex;

    /// <summary>
    ///     标题文本与副标题文本之间的水平偏移量。
    /// </summary>
    [FieldOffset(812)]
    public short HeaderTitleOffsetX;

    /// <summary>
    ///     当前界面主题时间线索引。
    /// </summary>
    [FieldOffset(814)]
    public byte CurrentThemeIndex;

    /// <summary>
    ///     窗口是否已完成初始化设置。
    /// </summary>
    [FieldOffset(815)]
    public bool IsSetupComplete;

    /// <summary>
    ///     当前种类包含的讨伐等级总数（职业为 5，大国防联军为 3）。
    /// </summary>
    [FieldOffset(816)]
    public byte RankCount;

    /// <summary>
    ///     顶部标题区域容器节点，对应界面节点 18。
    /// </summary>
    [FieldOffset(824)]
    public AtkResNode* HeaderContainerNode;

    /// <summary>
    ///     当前种类图标图像节点，对应界面节点 20。
    /// </summary>
    [FieldOffset(832)]
    public AtkImageNode* CategoryIconNode;

    /// <summary>
    ///     当前种类名称文本节点，对应界面节点 22。
    /// </summary>
    [FieldOffset(840)]
    public AtkTextNode* CategoryNameTextNode;

    /// <summary>
    ///     当前种类副标题文本节点，对应界面节点 23。
    /// </summary>
    [FieldOffset(848)]
    public AtkTextNode* CategorySubTextNode;

    /// <summary>
    ///     当前讨伐等级标题文本节点，对应界面节点 24。
    /// </summary>
    [FieldOffset(856)]
    public AtkTextNode* RankTitleTextNode;

    /// <summary>
    ///     当前等级完成奖励标签文本节点，对应界面节点 25。
    /// </summary>
    [FieldOffset(864)]
    public AtkTextNode* RankRewardLabelTextNode;

    /// <summary>
    ///     当前等级总讨伐进度文本节点，对应界面节点 26。
    /// </summary>
    [FieldOffset(872)]
    public AtkTextNode* RankProgressTextNode;

    /// <summary>
    ///     当前等级完成奖励数值文本节点，对应界面节点 29。
    /// </summary>
    [FieldOffset(880)]
    public AtkTextNode* RankRewardValueTextNode;

    /// <summary>
    ///     当前等级总讨伐进度条缩放节点，对应界面节点 27。
    /// </summary>
    [FieldOffset(888)]
    public AtkResNode* RankProgressGaugeNode;

    /// <summary>
    ///     当前等级完成状态文本节点，对应界面节点 34。
    /// </summary>
    [FieldOffset(896)]
    public AtkTextNode* RankCompletionTextNode;

    /// <summary>
    ///     当前等级进度条外层容器节点，对应界面节点 32。
    /// </summary>
    [FieldOffset(904)]
    public AtkResNode* RankProgressContainerNode;

    /// <summary>
    ///     左侧讨伐等级列表组件，对应界面节点 16。
    /// </summary>
    [FieldOffset(920)]
    public AtkComponentList* RankList;

    /// <summary>
    ///     未开放等级提示标题文本节点，对应界面节点 42。
    /// </summary>
    [FieldOffset(928)]
    public AtkTextNode* LockedTitleTextNode;

    /// <summary>
    ///     未开放等级条件一文本节点，对应界面节点 43。
    /// </summary>
    [FieldOffset(936)]
    public AtkTextNode* LockedCondition1TextNode;

    /// <summary>
    ///     未开放等级条件二文本节点，对应界面节点 44。
    /// </summary>
    [FieldOffset(944)]
    public AtkTextNode* LockedCondition2TextNode;

    /// <summary>
    ///     完成奖励悬停提示触发节点，对应界面节点 36。
    /// </summary>
    [FieldOffset(952)]
    public AtkResNode* RewardTooltipNode;

    /// <summary>
    ///     右侧讨伐怪物树形列表组件，对应界面节点 46。
    /// </summary>
    [FieldOffset(960)]
    public AtkComponentTreeList* MonsterTreeList;

    /// <summary>
    ///     完成状态筛选下拉框组件，对应界面节点 38。
    /// </summary>
    [FieldOffset(968)]
    public AtkComponentDropDownList* FilterDropDownList;

    /// <summary>
    ///     筛选下拉框标签文本节点，对应界面节点 39。
    /// </summary>
    [FieldOffset(976)]
    public AtkTextNode* FilterLabelTextNode;

    /// <summary>
    ///     左侧讨伐等级列表的五项缓存数据。
    /// </summary>
    [FieldOffset(984)]
    [FixedSizeArray]
    internal FixedSizeArray5<RankEntry> RankEntriesStorage;

    /// <summary>
    ///     当前讨伐等级下十条任务的缓存数据。
    /// </summary>
    [FieldOffset(1152)]
    [FixedSizeArray]
    internal FixedSizeArray10<TaskEntry> TaskEntriesStorage;

    /// <summary>
    ///     奖励悬停提示参数。
    /// </summary>
    [FieldOffset(3312)]
    public AtkTooltipManager.AtkTooltipArgs RewardTooltipArgs;

    /// <summary>
    ///     顶部种类单选页签项。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct CategoryTab
    {
        /// <summary>
        ///     页签内的图标图像节点。
        /// </summary>
        [FieldOffset(0)]
        public AtkImageNode* IconImageNode;

        /// <summary>
        ///     页签对应的单选按钮组件。
        /// </summary>
        [FieldOffset(8)]
        public AtkComponentRadioButton* RadioButton;

        /// <summary>
        ///     所属大国防联军编号，仅在第十个页签有效。
        /// </summary>
        [FieldOffset(16)]
        public byte GrandCompanyID;
    }

    /// <summary>
    ///     左侧讨伐等级列表缓存条目。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct RankEntry
    {
        /// <summary>
        ///     等级标题文本指针。
        /// </summary>
        [FieldOffset(0)]
        public CStringPointer Title;

        /// <summary>
        ///     进度文本指针（如 3/10）。
        /// </summary>
        [FieldOffset(8)]
        public CStringPointer ProgressText;

        /// <summary>
        ///     该等级是否已全部完成。
        /// </summary>
        [FieldOffset(16)]
        public bool IsCompleted;

        /// <summary>
        ///     该等级是否带有新开放标记。
        /// </summary>
        [FieldOffset(17)]
        public bool HasNew;

        /// <summary>
        ///     该等级是否处于未开放禁用状态。
        /// </summary>
        [FieldOffset(18)]
        public bool IsDisabled;
    }

    /// <summary>
    ///     单个讨伐任务条目的缓存数据。
    /// </summary>
    [GenerateInterop]
    [StructLayout(LayoutKind.Explicit, Size = 216)]
    public partial struct TaskEntry
    {
        /// <summary>
        ///     该任务条目是否有效。
        /// </summary>
        [FieldOffset(0)]
        public bool IsValid;

        /// <summary>
        ///     该任务是否已全部完成。
        /// </summary>
        [FieldOffset(1)]
        public bool IsCompleted;

        /// <summary>
        ///     任务标题文本指针。
        /// </summary>
        [FieldOffset(8)]
        public CStringPointer TaskName;

        /// <summary>
        ///     该任务包含的最多四个讨伐目标缓存数据。
        /// </summary>
        [FieldOffset(16)]
        [FixedSizeArray]
        internal FixedSizeArray4<TargetEntry> TargetsStorage;

        /// <summary>
        ///     任务完成奖励文本指针。
        /// </summary>
        [FieldOffset(208)]
        public CStringPointer RewardText;
    }

    /// <summary>
    ///     单个讨伐目标怪物的缓存数据。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct TargetEntry
    {
        /// <summary>
        ///     该目标行是否可见。
        /// </summary>
        [FieldOffset(0)]
        public bool IsVisible;

        /// <summary>
        ///     该目标是否已完成。
        /// </summary>
        [FieldOffset(1)]
        public bool IsCompleted;

        /// <summary>
        ///     该目标是否尚未达到满进度。
        /// </summary>
        [FieldOffset(2)]
        public bool IsIncomplete;

        /// <summary>
        ///     该目标是否已达到满进度。
        /// </summary>
        [FieldOffset(3)]
        public bool IsFullProgress;

        /// <summary>
        ///     怪物名称文本指针。
        /// </summary>
        [FieldOffset(8)]
        public CStringPointer MonsterName;

        /// <summary>
        ///     击杀计数文本指针（如 2/3）。
        /// </summary>
        [FieldOffset(16)]
        public CStringPointer CountText;

        /// <summary>
        ///     怪物图标编号。
        /// </summary>
        [FieldOffset(24)]
        public uint IconID;

        /// <summary>
        ///     怪物图标透明度（未击杀时为 76，其余为 255）。
        /// </summary>
        [FieldOffset(28)]
        public byte IconAlpha;

        /// <summary>
        ///     悬停时显示的怪物分布地点文本指针。
        /// </summary>
        [FieldOffset(32)]
        public CStringPointer LocationTooltipText;

        /// <summary>
        ///     目标击杀进度条的水平缩放比例（0.0 至 1.0）。
        /// </summary>
        [FieldOffset(40)]
        public float ProgressScale;

        /// <summary>
        ///     该目标槽位是否已启用。
        /// </summary>
        [FieldOffset(44)]
        public bool IsActive;
    }
}
