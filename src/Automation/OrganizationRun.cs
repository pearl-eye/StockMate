using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockMate.Inventory;

namespace StockMate.Automation;

internal readonly record struct OrganizationSession(string? CharacterKey, DateTime StartedAtUtc)
{
    internal bool Matches(OrganizationSession current) => !string.IsNullOrEmpty(this.CharacterKey) && this == current;
}

/// <summary>每次启动创建一份。结束后仅保留显示数据，释放执行机、运行环境和搬运路线。</summary>
internal sealed class OrganizationRun(
    OrganizationSession owner, OrganizationExecution execution, OrganizationPlanMode mode, int entryCount)
{
    private ProgressSnapshot final;

    internal OrganizationExecution? Active { get; private set; } = execution;
    internal bool IsRunning => this.Active?.Status == OrganizationExecStatus.Running;
    internal OrganizationPlanMode Mode { get; } = mode;
    internal int EntryCount { get; } = entryCount;
    internal TransferSummary? Transfer { get; } = execution.TransferPlan is { } plan ? new(plan) : null;
    internal AutomationTaskLog Log { get; } = execution.Log;
    internal long Total { get; } = execution.Total;
    internal ProgressSnapshot Progress => this.Active is { } active ? new(active) : this.final;
    internal string Summary { get; private set; } = string.Empty;
    internal IReadOnlyList<string> Remaining { get; private set; } = [];

    internal OrganizationRun? ForSession(OrganizationSession current) => owner.Matches(current) ? this : null;

    // 结果在切换角色时立即隐藏，执行机仍须中止、记录未确认的移动并交由服务收尾。
    internal void Tick(OrganizationSession current, DateTime now, CancellationToken shutdown)
    {
        if (this.Active is not { Status: OrganizationExecStatus.Running } active)
        {
            return;
        }

        if (!shutdown.IsCancellationRequested && !owner.Matches(current))
        {
            active.Abort("登录状态已变化，已停止搬运");
            return;
        }

        active.Tick(now, shutdown);
    }

    internal void Finish(Action<string> writeLog)
    {
        if (this.Active is not { } active || this.IsRunning)
        {
            return;
        }

        this.final = new(active);
        this.Remaining = active.Remaining;
        this.Summary = active.Step;
        if (this.Remaining.Count > 0)
        {
            this.Summary += $" 请检查背包中的中转物品，共 {this.Remaining.Count} 条，详见分仓记录。";
        }

        this.Active = null;
        // 即使角色已经离线或插件正在卸载，仍需留下未确认移动的核对记录。
        writeLog(this.Summary);
        foreach (var detail in this.Remaining)
        {
            writeLog(detail);
        }
    }

    internal sealed class TransferSummary(InventoryTransferPlan plan)
    {
        internal InventoryScope SourceScope { get; } = plan.Lines[0].Source.Scope;
        internal string TargetName { get; } = plan.Target.Name;
        internal int Quantity { get; } = plan.Quantity;
        internal int SkippedQuantity { get; } = plan.SkippedQuantity;
        internal IReadOnlyList<string> PreviewSkips { get; } = plan.Lines
            .Where(l => l.SkippedQuantity > 0)
            .Select(l => $"{l.Source.SourceName}　{l.Source.Item.DisplayName} {(l.Source.IsHq ? "[HQ]" : "[NQ]")} ×{l.SkippedQuantity}　{l.Reason}")
            .ToArray();
    }

    internal readonly record struct ProgressSnapshot(
        OrganizationExecStatus Status, string Step, int CompletedMoves, int StackedSaves, int Skipped, long Completed)
    {
        internal ProgressSnapshot(OrganizationExecution active)
            : this(active.Status, active.Step, active.CompletedMoves, active.StackedSaves, active.Skipped, active.Completed)
        {
        }
    }
}
