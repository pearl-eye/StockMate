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
    private const string ResetPopupId = "恢复默认规则###StockMateResetPolicy";
    private static Vector2 PopupButtonSize => new Vector2(116f, 0f) * UiTheme.Scale;
    private static Vector2 CardHandleSize => new Vector2(34f, 28f) * UiTheme.Scale;
    private bool requestResetPopup;
    private bool resetPopupOpen;

    private void DrawRulesTab()
    {
        PendingMove? pendingMove = null;
        var policyChanged = false;

        ImGui.TextWrapped(
            "拖动卡片可以调整来源分类和顺序。物品只要有一种容易获取的来源，就会标为“可精简”。");
        ImGui.TextWrapped(
            "其他物品按各来源中最低的有效分数计算获取难度。分数为 0 的来源不计入。修改后自动保存并更新库存建议。");
        if (!this.plugin.Knowledge.IsReady)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                "正在加载材料和配方，完成后将更新来源统计和库存建议。");
        }
        else
        {
            var stats = this.plugin.Knowledge.Stats;
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                $"共 {stats.MaterialInScopeCount} 种制作材料，{stats.CraftableRecipeItemCount} 种可制作的物品。各类来源的物品数量：金币购买 {stats.GilShopItemCount}、随时采集 {stats.AnyTimeGatheringItemCount}、限时采集 {stats.TimedGatheringItemCount}、特殊货币兑换 {stats.SpecialCurrencyItemCount}、怪物掉落 {stats.MonsterDropItemCount}、潜水艇或飞空艇探索 {stats.SubmarineAirshipItemCount}、雇员探索 {stats.RetainerVentureItemCount}、副本掉落 {stats.DungeonDropItemCount}、分解或精选 {stats.DesynthOrReductionItemCount}、园艺种植 {stats.GardeningItemCount}。");
        }
        ImGui.Separator();

        var unconfigured = this.plugin.Policy.UnconfiguredRules;
        if (unconfigured.Count > 0)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorWarning,
                $"有 {unconfigured.Count} 种新来源待分类。请将卡片拖到左栏或右栏，也可以全部加入“较难获取”。");
            if (ImGui.SmallButton("全部加入较难获取（每项 1 分）"u8))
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
                ImGui.TableSetupColumn("容易获取"u8, ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("较难获取"u8, ImGuiTableColumnFlags.WidthStretch);
                // Keep card draw channels separate from the table's own splitter.
                ImGui.TableNextColumn();
                if (ImGui.BeginChild("##LowRules"u8, Vector2.Zero, false, ImGuiWindowFlags.None))
                {
                    this.DrawTierColumn(
                        RuleTier.LowShortcut,
                        "容易获取",
                        "物品有任意一种此类来源，就按容易获取处理。",
                        ref pendingMove,
                        ref policyChanged);
                }

                ImGui.EndChild();
                ImGui.TableNextColumn();
                if (ImGui.BeginChild("##HighRules"u8, Vector2.Zero, false, ImGuiWindowFlags.None))
                {
                    this.DrawTierColumn(
                        RuleTier.HighWeighted,
                        "较难获取",
                        "分数越高，获取难度越高，越建议保留。设为 0 分可忽略该来源。",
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
        if (ImGui.Button("恢复默认规则"u8))
        {
            this.requestResetPopup = true;
            this.resetPopupOpen = true;
        }

        ImGui.SameLine();
        ImGui.TextWrapped("恢复来源的默认分类、顺序和分数。");

        if (this.requestResetPopup)
        {
            ImGui.OpenPopup(ResetPopupId);
            this.requestResetPopup = false;
        }

        if (ImGui.BeginPopupModal(ResetPopupId, ref this.resetPopupOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextWrapped("恢复默认规则会替换你设置的来源分类、顺序和分数。");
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
                        ? "将来源拖到这里###StockMateEmptyLow"u8
                        : "将来源拖到这里###StockMateEmptyHigh"u8,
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
        ImGui.TextDisabled("拖到卡片上半部分可排在前面，拖到下半部分可排在后面。");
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
            ImGui.SetTooltip("按住鼠标左键拖动卡片，调整分类或顺序。");
        }

        if (ImGui.BeginDragDropSource())
        {
            ImGuiDragDrop.SetSourcePayload(rule.Type);
            ImGui.TextUnformatted($"正在移动：{displayName}");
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
            if (ImGui.InputDouble("分数##weight"u8, ref weight, 0.5, 1.0, "%.2f"))
            {
                if (this.plugin.Policy.TrySetWeight(rule.Type, weight))
                {
                    policyChanged = true;
                }
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip("分数越高，获取越难。设为 0 分可忽略该来源。");
            }

            if (rule.Weight <= RulePolicy.DisabledWeight)
            {
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextDisabled("已忽略此来源");
            }
        }
        else if (tier == RuleTier.Unconfigured)
        {
            ImGui.TextDisabled("将新来源拖到左栏或右栏即可启用。");
        }
        else
        {
            ImGui.TextDisabled("此来源按容易获取处理。移回“较难获取”后沿用原来的分数。");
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

    private sealed record PendingMove(AcquisitionSourceType Type, RuleTier Tier, int Index);
}
