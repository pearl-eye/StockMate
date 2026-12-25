using NativeInfoProxyCommonList = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Info;

/// <summary>
///     通用社交列表信息代理的扩展定义，补充排序方法与跨服状态缓存结构。
/// </summary>
[GenerateInterop(true)]
[Inherits<NativeInfoProxyCommonList>]
[StructLayout(LayoutKind.Explicit, Size = 208)]
public unsafe partial struct InfoProxyCommonList
{
    /// <summary>
    ///     按当前排序规则与在线置顶设置对筛选范围内的列表条目进行排序，并同步交换对应的界面数组槽位。
    /// </summary>
    [MemberFunction("40 53 48 81 EC ?? ?? ?? ?? 80 B9 ?? ?? ?? ?? ?? 48 8B D9 0F 84 ?? ?? ?? ?? 48 8B 49 ?? 48 89 BC 24")]
    public partial void Sort();

    /// <summary>
    ///     重置所有列表条目的跨服状态已解析标记，使下次拉取时重新向服务器请求跨服在线状态。
    /// </summary>
    public void ResetCrossWorldStatusCache()
    {
        if (IndexData == null || DictSize == 0)
            return;

        var entries = (CharacterIndexEntry*)IndexData;

        for (var i = 0; i < DictSize; i++)
            entries[i].IsResolved = false;
    }

    /// <summary>
    ///     通用社交列表索引条目扩展视图，补充跨服查询状态码与解析完成标记。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    public struct CharacterIndexEntry
    {
        /// <summary>
        ///     角色内容编号。
        /// </summary>
        [FieldOffset(0)]
        public ulong ContentID;

        /// <summary>
        ///     跨服在线状态查询结果码（0 表示在线，1 或 2 表示离线或未找到）。
        /// </summary>
        [FieldOffset(8)]
        public ushort CrossWorldStatus;

        /// <summary>
        ///     当前所在服务器编号。
        /// </summary>
        [FieldOffset(10)]
        public ushort CurrentWorld;

        /// <summary>
        ///     跨服在线状态是否已解析完成。
        /// </summary>
        [FieldOffset(24)]
        public bool IsResolved;
    }

    /// <summary>
    ///     服务器下发的单个角色跨服状态更新数据包视图。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 56)]
    public struct CrossWorldStatusData
    {
        /// <summary>
        ///     角色内容编号。
        /// </summary>
        [FieldOffset(8)]
        public ulong ContentID;

        /// <summary>
        ///     原始服务器编号。
        /// </summary>
        [FieldOffset(16)]
        public ushort HomeWorld;

        /// <summary>
        ///     当前所在服务器编号。
        /// </summary>
        [FieldOffset(18)]
        public ushort CurrentWorld;

        /// <summary>
        ///     跨服状态码（0 表示在线，1 或 2 表示离线，3 表示跳过更新）。
        /// </summary>
        [FieldOffset(20)]
        public ushort Status;
    }
}
