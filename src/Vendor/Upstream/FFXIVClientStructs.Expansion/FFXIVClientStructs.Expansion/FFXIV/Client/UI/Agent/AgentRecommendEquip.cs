using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.UI.Agent;

/// <summary>
///     最强装备界面处理系统，提供等待刷新标记及目标容器字段。
/// </summary>
[GenerateInterop]
[Inherits<AgentInterface>]
[Agent(AgentId.RecommendEquip)]
[StructLayout(LayoutKind.Explicit, Size = 48)]
public unsafe partial struct AgentRecommendEquip
{
    /// <summary>
    ///     是否正在等待最强装备模块计算完成后刷新界面。
    /// </summary>
    [FieldOffset(40)]
    public bool IsWaitingForUpdate;

    /// <summary>
    ///     当前界面用于对比与装备的目标容器类型，默认为已穿戴装备容器。
    /// </summary>
    [FieldOffset(44)]
    public InventoryType TargetContainer;
}
