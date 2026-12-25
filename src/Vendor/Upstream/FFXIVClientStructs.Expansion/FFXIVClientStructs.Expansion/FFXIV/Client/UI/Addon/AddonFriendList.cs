using NativeAddonFriendList = FFXIVClientStructs.FFXIV.Client.UI.AddonFriendList;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Addon;

/// <summary>
///     好友列表窗口的扩展定义，公开列表渲染缓存与当前显示数量。
/// </summary>
[GenerateInterop]
[Inherits<NativeAddonFriendList>]
[Addon("FriendList")]
[StructLayout(LayoutKind.Explicit, Size = 928)]
public unsafe partial struct AddonFriendList
{
    /// <summary>
    ///     窗口内部维护的社交列表渲染条目数组指针，在每次 <c>OnRequestedUpdate</c> 时从界面数组同步。
    /// </summary>
    [FieldOffset(584)]
    public SocialListEntry* Entries;

    /// <summary>
    ///     已分配的渲染条目缓冲区容量。
    /// </summary>
    [FieldOffset(880)]
    public int MaxEntryCount;

    /// <summary>
    ///     好友列表总条目数。
    /// </summary>
    [FieldOffset(888)]
    public int TotalEntryCount;

    /// <summary>
    ///     当前筛选后实际显示在列表中的条目数。
    /// </summary>
    [FieldOffset(892)]
    public int DisplayedEntryCount;

    /// <summary>
    ///     好友列表窗口内部缓存的单条渲染数据。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    public struct SocialListEntry
    {
        /// <summary>
        ///     显示名称字符串指针（对应字符串数组槽位 <c>5 * i + 0</c>）。
        /// </summary>
        [FieldOffset(0)]
        public CStringPointer PlayerName;

        /// <summary>
        ///     所在区域或活动描述字符串指针（对应字符串数组槽位 <c>5 * i + 1</c>）。
        /// </summary>
        [FieldOffset(8)]
        public CStringPointer Activity;

        /// <summary>
        ///     部队简称或服务器说明字符串指针（对应字符串数组槽位 <c>5 * i + 2</c>）。
        /// </summary>
        [FieldOffset(16)]
        public CStringPointer FCTag;

        /// <summary>
        ///     在线状态提示文本指针（对应字符串数组槽位 <c>5 * i + 3</c>，用于状态图标悬停提示）。
        /// </summary>
        [FieldOffset(24)]
        public CStringPointer Status;

        /// <summary>
        ///     大国防联军名称字符串指针（对应字符串数组槽位 <c>5 * i + 4</c>）。
        /// </summary>
        [FieldOffset(32)]
        public CStringPointer GrandCompanyName;
    }
}
