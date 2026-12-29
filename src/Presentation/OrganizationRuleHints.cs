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
    internal const string FullStorage = "仓库满时，只会依次尝试同一规则中的其他仓库。";
    internal const string Priority = "从上到下，优先使用第一条匹配的有效规则。" + FullStorage;

    private const string OverlapAllowed = "规则重叠不影响保存规则或开始整理。";
    private const string Counts =
        "每种物品和每条规则只统计一次。不同来源和品质的件数合并计算，\n"
        + "包括已归位和仓库放不下的物品。\n";
    internal const string ConfigurationHelp =
        "配置重复会检查指定物品、个人白名单（全部或指定分组）、\n"
        + "特殊武器（按系列和形态筛选）和旧版备注条件。\n"
        + "至少两条有效规则通过这些条件选中同一物品时，\n"
        + "即使当前没有库存，也会提示重复。\n"
        + "分类、名称、物品等级、配方版本、获取来源和难度等条件的重叠，\n"
        + "还需结合本次预览中的物品判断。\n"
        + OverlapAllowed;
    internal const string RuleSummaryHelp = Counts + ConfigurationHelp;
    internal const string PreviewSummaryHelp = Counts + Priority + "\n" + OverlapAllowed;

    internal static string ConflictSummary(OrganizationConflictReport report, string source)
    {
        if (report.RuleCount == 0)
        {
            return string.Empty;
        }

        if (report.InventoryKinds == 0)
        {
            return $"有 {report.ConfiguredOnlyKinds} 种物品仅在配置中重复，未参与本次预览。共涉及 {report.RuleCount} 条规则。";
        }

        return report.ConfiguredOnlyKinds == 0
            ? $"{source}中有 {report.InventoryKinds} 种物品（{report.Quantity} 件）匹配多条规则，共涉及 {report.RuleCount} 条规则。"
            : $"{source}中有 {report.InventoryKinds} 种物品（{report.Quantity} 件）匹配多条规则。另有 {report.ConfiguredOnlyKinds} 种仅在配置中重复。共涉及 {report.RuleCount} 条规则。";
    }

    internal static string RuleConflict(OrganizationRuleConflict conflict, string higherTitle)
    {
        var number = conflict.Higher.Index + 1;
        var configured = conflict.OverlappingItemIds.Count - conflict.InventoryKinds;
        if (conflict.InventoryKinds == 0)
        {
            return $"有 {configured} 种物品仅在配置中重复，会优先匹配规则 {number}「{higherTitle}」。";
        }

        return configured == 0
            ? $"本次预览有 {conflict.InventoryKinds} 种物品优先匹配规则 {number}「{higherTitle}」。"
            : $"本次预览有 {conflict.InventoryKinds} 种物品重叠，另有 {configured} 种仅在配置中重复，均优先匹配规则 {number}「{higherTitle}」。";
    }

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

        if (state.MissingGroup)
        {
            details.Add("白名单分组已失效。请在「白名单分组」栏点击「清空」，\n再选回需要保留的分组。");
        }
        else if (state.PausedGroup)
        {
            const string action = "白名单与保护组已暂停。请选择分组或特殊武器。";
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
