using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private const string ResetPopupId = "恢复默认规则###StockMateResetPolicy";
    private static Vector2 PopupButtonSize => new Vector2(116f, 0f) * UiTheme.Scale;
    private bool requestResetPopup;
    private bool resetPopupOpen;

    private int lastRulesFrame = -2;
    private (string? Character, long Snapshot, long Knowledge, long Overrides, int Policy) previewKey;
    private readonly Dictionary<uint, RuleVerdict> initialSuggestions = [];
    private readonly int[] suggestionCounts = new int[4];
    private int affectedMaterials;
    private bool rulesEdited;
    private string? thresholdsError;
    private string? npcPriceError;
    private readonly Dictionary<AcquisitionSourceType, string> sourceWeightErrors = [];

    private void DrawRulesTab()
    {
        var policy = this.plugin.Policy;
        var revision = policy.Revision;
        this.DrawInventoryImpact(policy);
        ImGui.Separator();

        var height = MathF.Max(UiTheme.Scaled(120), ImGui.GetContentRegionAvail().Y - UiTheme.Scaled(48));
        if (ImGui.BeginChild("StockMateRulesScroll"u8, new Vector2(0, height), false, ImGuiWindowFlags.None))
        {
            this.DrawThresholds(policy);
            this.DrawNpcPrices(policy);
            this.DrawSourceCards(policy);
        }

        ImGui.EndChild();
        if (revision != policy.Revision)
        {
            this.plugin.SaveConfiguration();
        }

        this.DrawResetRules();
        this.rulesEdited |= revision != policy.Revision;
    }

    private void DrawInventoryImpact(RulePolicy policy)
    {
        var inventory = this.plugin.Inventory;
        var knowledge = this.plugin.Knowledge;
        var manual = this.plugin.ManualOverrides;
        var frame = ImGui.GetFrameCount();
        var entering = this.lastRulesFrame + 1 != frame;
        this.lastRulesFrame = frame;

        if (!knowledge.IsReady || inventory.CurrentSnapshot is null)
        {
            this.lastRulesFrame = -2;
            if (!knowledge.IsReady)
            {
                UiFormat.DrawKnowledgeStatus(knowledge);
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "当前角色暂无库存记录。");
            }
            return;
        }

        var key = (inventory.ActiveCharacterKey, inventory.SnapshotRevision,
            knowledge.IndexRevision, manual.Revision, policy.Revision);
        var reset = entering || this.previewKey.Character != inventory.ActiveCharacterKey
            || this.previewKey.Knowledge != knowledge.IndexRevision || this.previewKey.Overrides != manual.Revision;
        if (reset || this.previewKey != key)
        {
            if (reset)
            {
                this.rulesEdited = false;
                this.thresholdsError = null;
                this.npcPriceError = null;
                this.sourceWeightErrors.Clear();
            }

            this.previewKey = key;
            this.affectedMaterials = 0;
            Array.Clear(this.suggestionCounts);
            if (!this.rulesEdited)
            {
                this.initialSuggestions.Clear();
            }

            foreach (var itemId in inventory.GetOwnedQuantityByItem().Keys)
            {
                if (!knowledge.GetProfile(itemId).IsMaterialInScope)
                {
                    continue;
                }

                var verdict = manual.GetVerdictOverride(itemId) switch
                {
                    ManualVerdictOverride.ForceLowDifficulty => RuleVerdict.LowDifficulty,
                    ManualVerdictOverride.ForceHighDifficulty => RuleVerdict.HighDifficulty,
                    _ => knowledge.EvaluateItem(itemId, policy).Verdict.Verdict,
                };
                this.suggestionCounts[(int)verdict]++;
                if (!this.rulesEdited)
                {
                    this.initialSuggestions[itemId] = verdict;
                }
                else if (this.initialSuggestions.TryGetValue(itemId, out var original) && original != verdict)
                {
                    this.affectedMaterials++;
                }
            }
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, "库存材料");
        DrawCount(RuleVerdict.LowDifficulty, "可精简");
        DrawCount(RuleVerdict.HighDifficulty, "建议保留");
        DrawCount(RuleVerdict.PriorityKeep, "优先保留");
        DrawCount(RuleVerdict.PendingReview, "待确认");
        UiFormat.DrawColoredTextWrapped(this.rulesEdited ? UiFormat.ColorAccent : UiFormat.ColorMuted,
            this.rulesEdited ? $"本次调整影响了 {this.affectedMaterials} 种库存材料的整理建议。"
                : "按材料种类统计，包含手动设置的建议。修改后自动保存。");

        void DrawCount(RuleVerdict verdict, string label)
        {
            ImGui.SameLine();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "|");
            ImGui.SameLine();
            UiFormat.DrawColoredText(UiFormat.GetVerdictColor(verdict), $"{label} {this.suggestionCounts[(int)verdict]}");
        }
    }

    private static bool DrawScoreInput(string label, ref double score)
    {
        ImGui.SetNextItemWidth(UiTheme.Scaled(140f));
        return ImGui.InputDouble(label, ref score, 0.5, 1, "%.2f");
    }

    private void DrawThresholds(RulePolicy policy)
    {
        UiFormat.DrawSectionHeader("整理建议");
        var low = policy.LowDifficultyMaxScore;
        var priority = policy.PriorityKeepMinScore;
        var changed = DrawScoreInput("可精简上限##lowMax", ref low);
        if (ImGui.GetContentRegionAvail().X >= UiTheme.Scaled(560))
        {
            ImGui.SameLine(0, UiTheme.Scaled(28));
        }

        changed |= DrawScoreInput("优先保留下限##priorityMin", ref priority);
        if (changed)
        {
            this.thresholdsError = policy.TrySetThresholds(low, priority)
                ? null
                : "可精简上限须大于 0，并低于优先保留下限。";
        }

        if (!string.IsNullOrEmpty(this.thresholdsError))
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, this.thresholdsError);
        }

        low = policy.LowDifficultyMaxScore;
        priority = policy.PriorityKeepMinScore;
        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted,
            $"可精简  0 < 难度 ≤ {low}    |    建议保留  {low} < 难度 < {priority}    |    优先保留  难度 ≥ {priority}");
        ImGui.Spacing();
    }

    private void DrawNpcPrices(RulePolicy policy)
    {
        UiFormat.DrawSectionHeader("金币商店购买");
        var price = (double)policy.NpcGilPurchaseMaxUnitPrice;
        var weight = policy.ExpensiveNpcGilWeight;
        ImGui.SetNextItemWidth(UiTheme.Scaled(140));
        var changed = ImGui.InputDouble("平价购买单价上限（金币）##npcPrice", ref price, 100, 1000, "%.0f");
        if (ImGui.GetContentRegionAvail().X >= UiTheme.Scaled(640))
        {
            ImGui.SameLine(0, UiTheme.Scaled(28));
        }

        changed |= DrawScoreInput("高价金币购买难度##npcExpensive", ref weight);
        if (changed)
        {
            this.npcPriceError = price < 0 || price > uint.MaxValue || price != Math.Truncate(price)
                || !policy.TrySetNpcPurchase((uint)price, weight)
                ? "单价请填写非负整数，难度不能小于 0。"
                : null;
        }

        if (!string.IsNullOrEmpty(this.npcPriceError))
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, this.npcPriceError);
        }

        UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted,
            "单价超过上限时，按高价购买难度计算。默认单价上限为 1,000 金币，高价购买难度为 8。");
        ImGui.Spacing();
    }

    private void DrawSourceCards(RulePolicy policy)
    {
        UiFormat.DrawSectionHeader("获取来源", "有多种来源时取最低难度。填入 0 可停用该来源。没有可用来源时显示「待确认」。");
        var pending = policy.UnconfiguredRules;
        if (pending.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning,
                $"尚未启用：{string.Join("、", pending.Select(static rule => RulePolicy.GetDisplayName(rule.Type)))}。修改难度可单独启用。");
            if (ImGui.Button("按默认规则启用"u8))
            {
                foreach (var rule in pending)
                {
                    policy.TrySetWeight(rule.Type, RulePolicy.GetDefaultWeight(rule.Type));
                    this.sourceWeightErrors.Remove(rule.Type);
                }

                policy.AssignAllUnconfiguredToDefaults();
            }
        }

        var gap = UiTheme.Scaled(10);
        var width = ImGui.GetContentRegionAvail().X;
        var columns = width >= UiTheme.Scaled(740) ? 2 : 1;
        var cardWidth = (width - (columns - 1) * gap) / columns;
        // 启用待配置来源会调整顺序，当前画面保持原有排列。
        var cards = pending.Count > 0 ? policy.Rules.ToArray() : policy.Rules;
        for (var i = 0; i < cards.Count; i++)
        {
            if (i % columns != 0)
            {
                ImGui.SameLine(0, gap);
            }

            this.DrawRuleCard(policy, cards[i], cardWidth);
        }
    }

    private void DrawRuleCard(RulePolicy policy, SourceRule rule, float width)
    {
        ImGui.PushID((int)rule.Type);
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var pad = UiTheme.Scaled(12);
        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(width, UiTheme.Scaled(2)));
        ImGui.Indent(pad);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - 2 * pad);
        var name = rule.Type == AcquisitionSourceType.NpcGilPurchase ? "平价金币购买" : RulePolicy.GetDisplayName(rule.Type);
        ImGui.TextUnformatted(name);
        ImGui.SameLine();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"默认 {RulePolicy.GetDefaultWeight(rule.Type)}");
        var weight = rule.Weight;
        var edited = DrawScoreInput("难度##weight", ref weight);
        if (edited)
        {
            if (policy.TrySetWeight(rule.Type, weight))
            {
                this.sourceWeightErrors.Remove(rule.Type);
                if (rule.Tier == RuleTier.Unconfigured)
                {
                    policy.MoveToTier(rule.Type, RulePolicy.GetDefaultTier(rule.Type));
                }
            }
            else
            {
                this.sourceWeightErrors[rule.Type] = "请输入非负数字。";
            }
        }

        var pending = rule.Tier == RuleTier.Unconfigured;
        var verdict = policy.ClassifyScore(pending ? null : rule.Weight);
        var color = UiFormat.GetVerdictColor(verdict);
        var label = verdict switch
        {
            RuleVerdict.LowDifficulty => "可精简",
            RuleVerdict.HighDifficulty => "建议保留",
            RuleVerdict.PriorityKeep => "优先保留",
            _ => pending ? "待启用" : "已停用",
        };
        ImGui.SameLine();
        UiFormat.DrawColoredText(color, label);
        if (this.sourceWeightErrors.TryGetValue(rule.Type, out var weightError))
        {
            UiFormat.DrawColoredText(UiFormat.ColorWarning, weightError);
        }

        UiFormat.DrawColoredText(UiFormat.ColorMuted, GetSourceDescription(rule.Type));
        ImGui.PopTextWrapPos();
        ImGui.Unindent(pad);
        ImGui.Dummy(new Vector2(0, UiTheme.Scaled(2)));
        ImGui.EndGroup();
        draw.ChannelsSetCurrent(0);
        UiFormat.DrawStripeCardFrame(min, new Vector2(min.X + width, ImGui.GetItemRectMax().Y), color);
        draw.ChannelsMerge();
        ImGui.PopID();
    }

    private void DrawResetRules()
    {
        ImGui.Separator();
        if (ImGui.Button("恢复默认规则"u8))
        {
            this.requestResetPopup = true;
            this.resetPopupOpen = true;
        }

        if (this.requestResetPopup)
        {
            ImGui.OpenPopup(ResetPopupId);
            this.requestResetPopup = false;
        }

        if (ImGui.BeginPopupModal(ResetPopupId, ref this.resetPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("将重置整理建议的难度范围、购买单价上限和所有来源的难度。");
            ImGui.Spacing();
            UiFormat.PushAmberButtonStyle();
            if (UiControls.HoldButton(
                    "长按恢复默认规则##confirmResetPolicy",
                    new Vector2(UiTheme.Scaled(168f), 0f),
                    duration: 0.8f,
                    holdTooltip: "按住鼠标左键约 0.8 秒即可恢复默认规则，提前松开可取消。"))
            {
                this.plugin.ResetPolicyToDefaults();
                this.resetPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            UiFormat.PopButtonStyle();
            ImGui.SameLine();
            if (ImGui.Button("取消"u8, PopupButtonSize))
            {
                this.resetPopupOpen = false;
                ImGui.CloseCurrentPopup();
            }

            UiFormat.DrawOrnateGoldWindowFrame(compact: true);
            ImGui.EndPopup();
        }
    }

    private static string GetSourceDescription(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => "在 NPC 商店用金币购买。",
        AcquisitionSourceType.AnyTimeGathering => "随时可以采集，包括普通捕鱼和刺鱼。",
        AcquisitionSourceType.TimedGathering => "在特定时段或满足特定条件后采集或捕鱼，部分物品需要传承录。",
        AcquisitionSourceType.SpecialCurrencyExchange => "使用双色宝石、军票、工票或神典石等兑换。",
        AcquisitionSourceType.MonsterDrop => "击败野外怪物后有机会获得。",
        AcquisitionSourceType.SubmarineAirship => "派遣部队潜水艇或飞空艇探索获得。",
        AcquisitionSourceType.RetainerVenture => "派遣雇员完成 18 小时的平地、森林、山岳或水岸探索。",
        AcquisitionSourceType.DungeonDrop => "在迷宫、讨伐歼灭战或大型任务中击败敌人或开启宝箱获得。",
        AcquisitionSourceType.DesynthOrReduction => "分解装备或水产品，或精选收藏品获得。",
        AcquisitionSourceType.Gardening => "在房屋田地里种植或杂交获得。",
        _ => string.Empty,
    };
}
