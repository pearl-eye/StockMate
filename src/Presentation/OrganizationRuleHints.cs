using System;
using System.Collections.Generic;
using System.Linq;
using StockMate.Automation;
using StockMate.Inventory;

namespace StockMate.Presentation;

internal enum OrganizationRuleTone
{
    Muted,
    Warning,
    Active,
}

internal static class OrganizationRuleHints
{
    internal static (string Text, OrganizationRuleTone Tone) Status(
        OrganizationRuleState state, bool knowledgeReady, string summary)
    {
        if (state.Status == OrganizationRuleStatus.NoConditions && !state.Rule.HasAnyCondition)
        {
            return (summary, OrganizationRuleTone.Warning);
        }

        // 先保留已知的配置和仓库问题。只有能参与匹配的规则需要等待物品信息。
        var assigned = state.Rule.AssignedRetainerKeys.Count;
        var missing = state.MissingTargets > 0 && state.MissingTargets < assigned ? "，部分仓库未找到" : string.Empty;
        var group = state.MissingGroup && state.HasConditions ? "，请检查白名单分组" : string.Empty;
        if (state.Active)
        {
            var status = knowledgeReady ? "生效中" : "等待物品信息";
            var text = state.Status == OrganizationRuleStatus.PartiallyAvailable
                ? $"{status}，{state.AvailableTargets}/{assigned} 个仓库可用{missing}{group}  ·  {summary}"
                : $"{status}{group}  ·  {summary}";
            return (text, knowledgeReady ? OrganizationRuleTone.Active : OrganizationRuleTone.Muted);
        }

        var label = state.Status switch
        {
            OrganizationRuleStatus.Disabled => "已停用",
            OrganizationRuleStatus.NoConditions => "尚未选择有效物品条件",
            OrganizationRuleStatus.Unassigned => "尚未分配仓库",
            OrganizationRuleStatus.Unavailable when state.MissingTargets == assigned => "找不到已分配的仓库",
            OrganizationRuleStatus.Unavailable => "已分配的仓库当前均不可用",
            OrganizationRuleStatus.AwaitingScan => "本次登录尚未完成库存扫描",
            _ => "规则暂不可用",
        };
        var tone = state.Status == OrganizationRuleStatus.Disabled ? OrganizationRuleTone.Muted : OrganizationRuleTone.Warning;
        return ($"{label}{missing}{group}  ·  {summary}", tone);
    }

    internal static string StatusTooltip(OrganizationRuleState state, bool knowledgeReady,
        IReadOnlyDictionary<string, OrganizationStorageTarget> targets)
    {
        const string waiting = "物品信息加载完成后，预览会自动更新。";
        if (state.Status == OrganizationRuleStatus.Active && !state.MissingGroup && !state.PausedGroup)
        {
            return knowledgeReady ? string.Empty : waiting;
        }

        var details = new List<string>();
        if (state.Active && !knowledgeReady)
        {
            details.Add(waiting);
        }

        if (state.PausedGroup || state.MissingGroup)
        {
            var action = state.MissingGroup
                ? "白名单分组已失效，请重新选择分组或特殊武器。"
                : "白名单与保护组已暂停。请选择分组或特殊武器。";
            details.Add(state.HasConditions ? action + "其他已选类型和指定物品不受影响。" : action);
        }

        if (state.Status == OrganizationRuleStatus.Unassigned)
        {
            details.Add("点击「添加仓库」或从右侧拖入仓库。");
        }

        foreach (var key in state.Rule.AssignedRetainerKeys)
        {
            targets.TryGetValue(key, out var target);
            if (target is not { CanExecute: true })
            {
                details.Add(StorageIssue(target));
            }
        }

        return details.Count switch
        {
            0 => string.Empty,
            1 => details[0],
            _ => string.Join("\n", details.Distinct()),
        };
    }

    internal static string StorageLabel(OrganizationStorageTarget? target) => target switch
    {
        null => "未找到",
        { CanExecute: true } => string.Empty,
        { IsAvailable: false } => "不可用",
        { IsSaddleBag: true } => "待刷新",
        _ => "待扫描",
    };

    internal static string StorageIssue(OrganizationStorageTarget? target)
    {
        if (target == null)
        {
            return "找不到仓库，请打开雇员列表或重新分配仓库。";
        }

        if (!target.IsAvailable)
        {
            var reason = target.UnavailableReason;
            return reason.Contains(target.Name, StringComparison.Ordinal) ? reason : $"{target.Name}（{reason}）";
        }

        if (target.CanExecute)
        {
            return string.Empty;
        }

        return target.IsSaddleBag
            ? $"{target.Name}库存待刷新，请点击「刷新背包鸟包库存」。"
            : $"{target.Name}的仓库待扫描，请使用传唤铃并点击「一键扫描全部雇员」。";
    }
}
