using FFXIVClientStructs.Expansion.FFXIV.Application.Network.LobbyClient;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using NativeAgentLobby = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentLobby;
using NativeLobbyData = FFXIVClientStructs.FFXIV.Client.UI.Agent.LobbyData;
using NativeLobbyUIClient = FFXIVClientStructs.FFXIV.Client.UI.Agent.LobbyUIClient;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

/// <summary>
///     大厅处理系统，扩展提供包含重置方法与连接状态的大厅数据结构。
/// </summary>
[GenerateInterop]
[Inherits<NativeAgentLobby>]
[Agent(AgentId.Lobby)]
[StructLayout(LayoutKind.Explicit, Size = 9176)]
public unsafe partial struct AgentLobby
{
    /// <summary>
    ///     扩展后的大厅数据。
    /// </summary>
    [FieldOffset(64)]
    public Data LobbyData;
    
    /// <summary>
    ///     大厅客户端数据，扩展提供重置大厅连接状态的方法与扩展后的大厅客户端结构。
    /// </summary>
    [GenerateInterop]
    [Inherits<NativeLobbyData>]
    [StructLayout(LayoutKind.Explicit, Size = 2624)]
    public unsafe partial struct Data
    {
        /// <summary>
        ///     扩展后的大厅界面网络客户端。
        /// </summary>
        [FieldOffset(8)]
        public UIClient LobbyUIClient;

        /// <summary>
        ///     重置当前大厅连接数据与内部状态，用于更换登录票据后重新建立大厅连接。
        /// </summary>
        [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 48 89 7C 24 ?? 41 56 48 83 EC ?? 48 8B 81 ?? ?? ?? ?? 48 8D 99 ?? ?? ?? ?? 33 ED")]
        public partial void Reset();
    }
    
    /// <summary>
    ///     大厅界面网络客户端，扩展暴露当前连接上下文与连接状态。
    /// </summary>
    [GenerateInterop]
    [Inherits<NativeLobbyUIClient>]
    [StructLayout(LayoutKind.Explicit, Size = 2248)]
    public unsafe partial struct UIClient
    {
        /// <summary>
        ///     当前大厅连接上下文指针，非空表示连接上下文已建立。
        /// </summary>
        [FieldOffset(24)]
        public void* ConnectionContext;

        /// <summary>
        ///     当前大厅连接状态，为 5 时表示正在使用登录票据验证登录。
        /// </summary>
        [FieldOffset(2228)]
        public int ConnectionState;

        [VirtualFunction(4)]
        public partial void ClientReportError(LobbyStatusCode* status);
    }
}
