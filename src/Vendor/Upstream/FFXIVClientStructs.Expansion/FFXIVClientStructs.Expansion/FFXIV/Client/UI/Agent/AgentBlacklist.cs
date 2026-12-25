using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using NativeAgentBlacklist = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentBlacklist;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

/// <summary>黑名单界面当前选中条目的原生数据。</summary>
[GenerateInterop]
[Inherits<NativeAgentBlacklist>]
[Agent(AgentId.Blacklist)]
[StructLayout(LayoutKind.Explicit, Size = 296)]
public unsafe partial struct AgentBlacklist
{
    /// <summary>选中玩家的初始服务器编号。</summary>
    [FieldOffset(272)]
    public ushort HomeWorldID;

    /// <summary>选中条目的原生标识，旧条目可能使用角色内容编号。</summary>
    [FieldOffset(280)]
    public ulong AccountID;
}
