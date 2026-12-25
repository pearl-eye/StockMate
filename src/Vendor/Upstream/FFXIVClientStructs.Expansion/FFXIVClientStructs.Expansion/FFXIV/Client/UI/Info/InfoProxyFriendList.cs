using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeInfoProxyCommonList = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList;
using NativeInfoProxyFriendList = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyFriendList;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Info;

/// <summary>
///     好友列表信息代理的扩展定义，补充请求状态字段、跨服状态回包与名称刷新虚函数。
/// </summary>
[GenerateInterop]
[Inherits<NativeInfoProxyFriendList>]
[InfoProxy(InfoProxyId.FriendList)]
[StructLayout(LayoutKind.Explicit, Size = 15080)]
public unsafe partial struct InfoProxyFriendList
{
    /// <summary>
    ///     当前是否正在向服务器请求好友列表分页数据。
    /// </summary>
    [FieldOffset(15069)]
    public bool IsRequesting;

    /// <summary>
    ///     最近一次好友列表分页数据是否已全部接收完毕。
    /// </summary>
    [FieldOffset(15070)]
    public bool IsDataReady;

    /// <summary>
    ///     本次拉取过程中是否需要把未解析的跨服好友压入跨服状态查询队列。
    /// </summary>
    [FieldOffset(15073)]
    public bool ShouldRequestCrossWorldStatus;

    /// <summary>
    ///     接收并应用服务器下发的单个跨服好友状态更新。
    /// </summary>
    /// <param name="statusData">跨服状态数据包指针。</param>
    /// <param name="contentID">目标好友的角色内容编号。</param>
    [VirtualFunction(9)]
    public partial void ReceiveCrossWorldStatus
    (
        InfoProxyCommonList.CrossWorldStatusData* statusData,
        ulong                                     contentID
    );

    /// <summary>
    ///     将指定好友条目的分组图标与显示名称写入本地缓存并更新至好友列表字符串数组。
    /// </summary>
    /// <param name="stringArray">好友列表对应的字符串数组数据。</param>
    /// <param name="stringIndex">目标条目名称在字符串数组中的起始索引（通常为 <c>5 * 条目下标</c>）。</param>
    /// <param name="entry">好友条目数据指针。</param>
    [VirtualFunction(16)]
    public partial void UpdateNameString
    (
        StringArrayData*                         stringArray,
        int                                      stringIndex,
        NativeInfoProxyCommonList.CharacterData* entry
    );

    /// <summary>
    ///     获取指定好友条目用于筛选与排序的显示分组。
    /// </summary>
    /// <param name="entry">好友条目数据指针。</param>
    /// <returns>该条目所属的显示分组；当条目为空指针时返回 <see cref="NativeInfoProxyCommonList.DisplayGroup.None" />。</returns>
    [VirtualFunction(17)]
    public partial NativeInfoProxyCommonList.DisplayGroup GetDisplayGroup
    (
        NativeInfoProxyCommonList.CharacterData* entry
    );
}
