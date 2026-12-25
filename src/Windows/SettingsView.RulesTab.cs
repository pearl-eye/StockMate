using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private const string ResetPopupId = "恢复默认策略###StockMateResetPolicy";
    private static Vector2 PopupButtonSize => new Vector2(116f, 0f) * UiTheme.Scale;
    private static Vector2 CardHandleSize => new Vector2(34f, 28f) * UiTheme.Scale;
    private bool requestResetPopup;
    private bool resetPopupOpen;

    private void DrawRulesTab()
    {
        PendingMove? pendingMove = null;
        var policyChanged = false;

        ImGui.TextWrapped(
            "把来源卡片拖到不同档位。低难度捷径命中即判低难度，无视其他来源和权重；高难度加权按权重计分，0 表示不参与判定。");
        ImGui.TextWrapped(
            "同一物品命中多个高难度来源时，难度分取命中的最小权重。拖动卡片的上半部插到前面，下半部插到后面；改动会自动保存并实时重算全部库存结论。");
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "本地知识库正在后台异步构建中，完成后将自动显示统计并刷新结论…");
        }
        else
        {
            var stats = this.plugin.Knowledge.Stats;
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                $"本地知识库已就绪（{stats.BuildElapsedMs} ms）：制作材料 {stats.MaterialInScopeCount} 种（可递归子配方 {stats.CraftableRecipeItemCount}）  |  金币 {stats.GilShopItemCount}、随时采集 {stats.AnyTimeGatheringItemCount}、限时采集 {stats.TimedGatheringItemCount}、特殊货币 {stats.SpecialCurrencyItemCount}、怪物掉落 {stats.MonsterDropItemCount}、潜水艇/飞空艇 {stats.SubmarineAirshipItemCount}、雇员18h探索 {stats.RetainerVentureItemCount}、副本 {stats.DungeonDropItemCount}、分解/精选 {stats.DesynthOrReductionItemCount}、园艺 {stats.GardeningItemCount}。");
        }
        ImGui.Separator();

        var unconfigured = this.plugin.Policy.UnconfiguredRules;
        if (unconfigured.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                $"发现 {unconfigured.Count} 个新增精细来源尚未配置（为保护你的旧自定义策略，暂不参与判定）：可拖动下方卡片放入左/右栏，或点击右侧按钮一键按默认加入高难度档。");
            if (ImGui.SmallButton("一键按默认加入高难度档（权重 1）"u8))
            {
                if (this.plugin.Policy.AssignAllUnconfiguredToDefaults())
                {
                    policyChanged = true;
                }
            }

            ImGui.Spacing();
            var pendingHeight = MathF.Min(UiTheme.Scaled(150), ImGui.GetContentRegionAvail().Y * 0.35f);
            if (ImGui.BeginChild("##StockMateUnconfigured"u8, new Vector2(0, MathF.Max(UiTheme.Scaled(85), pendingHeight)), false, ImGuiWindowFlags.None))
            {
                for (var i = 0; i < unconfigured.Count; i++)
                {
                    this.DrawRuleCard(RuleTier.Unconfigured, unconfigured, i, ref pendingMove, ref policyChanged);
                }
            }

            ImGui.EndChild();

            ImGui.Separator();
        }

        var footerReserve = UiTheme.Scaled(50f);
        var scrollHeight = MathF.Max(UiTheme.Scaled(180f), ImGui.GetContentRegionAvail().Y - footerReserve);
        if (ImGui.BeginChild("StockMateRulesScroll"u8, new Vector2(0f, scrollHeight), false, ImGuiWindowFlags.None))
        {
            if (ImGui.BeginTable("StockMateTierTable"u8, 2,
                ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchSame))
            {
                ImGui.TableSetupColumn("低难度捷径"u8, ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("高难度加权"u8, ImGuiTableColumnFlags.WidthStretch);
                // Keep card draw channels separate from the table's own splitter.
                ImGui.TableNextColumn();
                if (ImGui.BeginChild("##LowRules"u8, Vector2.Zero, false, ImGuiWindowFlags.None))
                {
                    this.DrawTierColumn(
                        RuleTier.LowShortcut,
                        "低难度捷径（一票否决）",
                        "命中任意一个即判低难度，忽略高难度来源与权重。",
                        ref pendingMove,
                        ref policyChanged);
                }

                ImGui.EndChild();
                ImGui.TableNextColumn();
                if (ImGui.BeginChild("##HighRules"u8, Vector2.Zero, false, ImGuiWindowFlags.None))
                {
                    this.DrawTierColumn(
                        RuleTier.HighWeighted,
                        "高难度加权",
                        "权重越大越难、越值得优先保留；设为 0 表示该来源不参与判定。",
                        ref pendingMove,
                        ref policyChanged);
                }

                ImGui.EndChild();
                ImGui.EndTable();
            }
        }

        ImGui.EndChild();

        if (pendingMove is not null)
        {
            this.plugin.Policy.MoveToTier(pendingMove.Type, pendingMove.Tier, pendingMove.Index);
            policyChanged = true;
        }

        if (policyChanged)
        {
            this.plugin.SaveConfiguration();
        }

        ImGui.Separator();
        if (ImGui.Button("恢复默认策略"u8))
        {
            this.requestResetPopup = true;
            this.resetPopupOpen = true;
        }

        ImGui.SameLine();
        ImGui.TextWrapped("只重置档位、排序与权重，不清除库存缓存。");

        if (this.requestResetPopup)
        {
            ImGui.OpenPopup(ResetPopupId);
            this.requestResetPopup = false;
        }

        if (ImGui.BeginPopupModal(ResetPopupId, ref this.resetPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("将把两档来源分布、同档排序和所有高难度权重恢复为初始默认值。");
            ImGui.Spacing();
            UiFormat.PushAmberButtonStyle();
            if (UiControls.HoldButton(
                    "长按确认恢复默认##confirmResetPolicy",
                    new Vector2(UiTheme.Scaled(168f), 0f),
                    duration: 0.8f,
                    holdTooltip: "按住鼠标左键约 0.8 秒蓄力确认恢复默认策略，松手即取消。"))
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

    private void DrawTierColumn(
        RuleTier tier,
        string title,
        string hint,
        ref PendingMove? pendingMove,
        ref bool policyChanged)
    {
        ImGui.TextUnformatted(title);
        ImGui.TextWrapped(hint);
        ImGui.Separator();

        var rules = tier == RuleTier.LowShortcut
            ? this.plugin.Policy.LowShortcutRules
            : this.plugin.Policy.HighWeightedRules;

        if (rules.Count == 0)
        {
            if (ImGui.Button(
                    tier == RuleTier.LowShortcut
                        ? "把来源拖到这里###StockMateEmptyLow"u8
                        : "把来源拖到这里###StockMateEmptyHigh"u8,
                    new Vector2(-1f, UiTheme.Scaled(80f))))
            {
                // 仅作为拖放目标使用。
            }

            if (pendingMove is null && ImGui.BeginDragDropTarget())
            {
                if (ImGuiDragDrop.TryAcceptSourcePayload(out var sourceType, ImGuiDragDropFlags.AcceptBeforeDelivery))
                {
                    pendingMove = new PendingMove(sourceType, tier, 0);
                }

                ImGui.EndDragDropTarget();
            }

            return;
        }

        for (var index = 0; index < rules.Count; index++)
        {
            this.DrawRuleCard(tier, rules, index, ref pendingMove, ref policyChanged);
            if (index < rules.Count - 1)
            {
                ImGui.Separator();
            }
        }

        ImGui.Spacing();
        ImGui.TextDisabled("拖到卡片上半部插到它前面，下半部插到它后面。");
    }

    private void DrawRuleCard(
        RuleTier tier,
        IReadOnlyList<SourceRule> rules,
        int index,
        ref PendingMove? pendingMove,
        ref bool policyChanged)
    {
        var rule = rules[index];
        var displayName = RulePolicy.GetDisplayName(rule.Type);

        ImGui.PushID((int)rule.Type);
        var draw = ImGui.GetWindowDrawList();
        var min = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(width, UiTheme.Scaled(1)));
        ImGui.Indent(UiTheme.Scaled(12));
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - UiTheme.Scaled(24));

        if (ImGui.Button("::##drag"u8, CardHandleSize))
        {
            // 仅作为拖拽把手使用。
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("按住拖动到另一档，或拖到同档其他位置");
        }

        if (ImGui.BeginDragDropSource())
        {
            ImGuiDragDrop.SetSourcePayload(rule.Type);
            ImGui.TextUnformatted($"移动：{displayName}");
            ImGui.EndDragDropSource();
        }

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(displayName);

        ImGui.TextWrapped(GetSourceDescription(rule.Type));

        if (tier == RuleTier.HighWeighted)
        {
            var weight = rule.Weight;
            ImGui.SetNextItemWidth(UiTheme.Scaled(132f));
            if (ImGui.InputDouble("权重##weight"u8, ref weight, 0.5, 1.0, "%.2f"))
            {
                if (this.plugin.Policy.TrySetWeight(rule.Type, weight))
                {
                    policyChanged = true;
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("权重越大越难；0 表示该来源不参与判定。");
            }

            if (rule.Weight <= RulePolicy.DisabledWeight)
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("不参与判定");
            }
        }
        else if (tier == RuleTier.Unconfigured)
        {
            ImGui.TextDisabled("待配置新来源：拖动到左栏或右栏后开始参与判定。");
        }
        else
        {
            ImGui.TextDisabled("绝对低难度，权重不生效（切回高难度时保留当前数值）。");
        }

        ImGui.PopTextWrapPos();
        ImGui.Unindent(UiTheme.Scaled(12));
        ImGui.Dummy(new Vector2(0, UiTheme.Scaled(1)));
        ImGui.EndGroup();

        var stripe = tier switch
        {
            RuleTier.LowShortcut => UiFormat.ColorSuccess,
            RuleTier.HighWeighted => UiFormat.ColorWarning,
            _ => UiFormat.ColorMuted,
        };
        draw.ChannelsSetCurrent(0);
        UiFormat.DrawStripeCardFrame(min, new Vector2(min.X + width, ImGui.GetItemRectMax().Y), stripe);
        draw.ChannelsMerge();

        if (pendingMove is not null)
        {
            ImGui.PopID();
            return;
        }

        var cardCenterY = (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) * 0.5f;
        if (ImGui.BeginDragDropTarget())
        {
            if (ImGuiDragDrop.TryAcceptSourcePayload(out var sourceType, ImGuiDragDropFlags.AcceptBeforeDelivery))
            {
                var sameTier = false;
                var sourceIndex = -1;
                for (var i = 0; i < rules.Count; i++)
                {
                    if (rules[i].Type != sourceType)
                    {
                        continue;
                    }

                    sameTier = true;
                    sourceIndex = i;
                    break;
                }

                if (!sameTier || sourceIndex != index)
                {
                    var insertAfter = ImGui.GetMousePos().Y > cardCenterY;
                    var baseIndex = index - (sameTier && sourceIndex < index ? 1 : 0);
                    pendingMove = new PendingMove(sourceType, tier, insertAfter ? baseIndex + 1 : baseIndex);
                }
            }

            ImGui.EndDragDropTarget();
        }

        ImGui.PopID();
    }

    private static string GetSourceDescription(AcquisitionSourceType type) => type switch
    {
        AcquisitionSourceType.NpcGilPurchase => "在 NPC 商店用金币直接购买。",
        AcquisitionSourceType.AnyTimeGathering => "无时间或天气门槛，任意时段都能采集（含普通钓场捕鱼与常规刺鱼）。",
        AcquisitionSourceType.TimedGathering => "只在特定时间窗出现，或需要特定条件/鱼影/传承录的采集与捕鱼。",
        AcquisitionSourceType.SpecialCurrencyExchange => "需用双色宝石、军票、工票、神典石等非金币货币兑换。",
        AcquisitionSourceType.MonsterDrop => "通过击败野外怪物掉落获得（含游戏表雇员狩猎筹集确认）。",
        AcquisitionSourceType.SubmarineAirship => "通过部队潜水艇或飞空艇远航探索带回。",
        AcquisitionSourceType.RetainerVenture => "通过雇员 18 小时探索委托（平地/森林/山岳/水岸）获得（已排除快速探索随机池）。",
        AcquisitionSourceType.DungeonDrop => "通过迷宫、讨伐歼灭战或大型任务等副本掉落及宝箱获得。",
        AcquisitionSourceType.DesynthOrReduction => "通过分解装备/水产或精选限时收藏品（如各类灵砂）获得。",
        AcquisitionSourceType.Gardening => "通过房屋田地园艺栽培或杂交收获获得。",
        _ => string.Empty,
    };

    private sealed record PendingMove(AcquisitionSourceType Type, RuleTier Tier, int Index);
}
