using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using NativeAgentActionDetail = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentActionDetail;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

[GenerateInterop]
[Agent(AgentId.ActionDetail)]
[Inherits<NativeAgentActionDetail>]
[StructLayout(LayoutKind.Explicit, Size = 112)]
public unsafe partial struct AgentActionDetail
{
    /// <summary>
    ///     是否需要重新生成技能工具提示内容。
    /// </summary>
    [FieldOffset(104)]
    public bool IsDirty;
}
