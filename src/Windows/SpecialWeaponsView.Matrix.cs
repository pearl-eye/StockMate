using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using StockMate.SpecialWeapons;

namespace StockMate.Windows;

internal sealed partial class SpecialWeaponsView
{
    private void DrawMultiStageMatrix(SpecialWeaponSeriesProgress seriesProgress, SpecialWeaponService service)
    {
        var series = seriesProgress.Series;
        var stageCount = series.Stages.Count;
        var term = this.searchText.Trim();

        // 按搜索与状态过滤可见职业行
        var visibleJobIndices = new List<int>(series.JobIds.Count);
        for (var j = 0; j < series.JobIds.Count; j++)
        {
            var jobInfo = service.GetJobDisplay(series.JobIds[j]);
            var rowSlots = seriesProgress.SlotsByJobAndStage[j];
            var rowHasMatch = false;

            for (var s = 0; s < stageCount; s++)
            {
                var slot = rowSlots[s];
                if (!slot.IsAvailable || !this.MatchesCollectFilter(slot))
                {
                    continue;
                }

                if (term.Length == 0 || this.MatchesSearch(term, jobInfo, series.Stages[s], slot))
                {
                    rowHasMatch = true;
                    break;
                }
            }

            if (rowHasMatch)
            {
                visibleJobIndices.Add(j);
            }
        }

        if (visibleJobIndices.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "请调整筛选条件，查看更多特殊武器。");
            return;
        }

        var tableHeight = MathF.Max(UiTheme.Scaled(220f), ImGui.GetContentRegionAvail().Y);
        var stageColWidth = UiTheme.Scaled(stageCount >= 12 ? 78f : stageCount >= 8 ? 88f : 102f);
        var jobColWidth = UiTheme.Scaled(128f);

        if (!ImGui.BeginTable(
                $"StockMateSwMatrix_{series.Code}",
                stageCount + 1,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.BordersInnerH
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight)))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("职业"u8, ImGuiTableColumnFlags.WidthFixed, jobColWidth);
        for (var s = 0; s < stageCount; s++)
        {
            var sp = seriesProgress.StageProgress[s];
            var headerLabel = sp.Stage.TotemItemId != 0 && sp.TotemQuantity > 0
                ? $"{sp.Stage.Name} ({sp.TotemQuantity})###st_{s}"
                : $"{sp.Stage.Name}###st_{s}";
            ImGui.TableSetupColumn(headerLabel, ImGuiTableColumnFlags.WidthFixed, stageColWidth);
        }

        // 自定义表头行以附带完整悬停提示（如绝本全称与图腾存放位置）
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableSetColumnIndex(0);
        ImGui.TableHeader("职业"u8);
        for (var s = 0; s < stageCount; s++)
        {
            ImGui.TableSetColumnIndex(s + 1);
            var sp = seriesProgress.StageProgress[s];
            var headerLabel = sp.Stage.TotemItemId != 0 && sp.TotemQuantity > 0
                ? $"{sp.Stage.Name} ({sp.TotemQuantity})###hdr_{s}"
                : $"{sp.Stage.Name}###hdr_{s}";
            ImGui.TableHeader(headerLabel);
            if (ImGui.IsItemHovered())
            {
                var tip = $"{sp.Stage.FullName}\n本阶段已收录：{sp.CollectedCount} / {sp.TotalAvailableCount}";
                if (sp.ClearAchievementId != 0 && service.IsAchievementDataLoaded)
                {
                    tip += $"\n副本通关成就：{(sp.IsStageClearedByAchievement ? "已达成" : "未达成")}";
                }

                if (sp.Stage.TotemItemId != 0)
                {
                    var totemName = UiFormat.ResolveItemDisplayName(
                        sp.Stage.TotemItemId,
                        this.plugin.Inventory.GetItemMetadata(sp.Stage.TotemItemId).Name);
                    var loc = sp.TotemLocations.Count > 0 ? string.Join("、", sp.TotemLocations) : "当前未持有";
                    tip += $"\n兑换道具：{totemName} ×{sp.TotemQuantity}（{loc}）";
                }

                ImGui.SetTooltip(tip);
            }
        }

        var tileSize = UiTheme.Scaled(36f);
        var rowMinHeight = tileSize + UiTheme.Scaled(10f);

        for (var rowIdx = 0; rowIdx < visibleJobIndices.Count; rowIdx++)
        {
            var j = visibleJobIndices[rowIdx];
            var jobInfo = service.GetJobDisplay(series.JobIds[j]);
            var rowSlots = seriesProgress.SlotsByJobAndStage[j];
            var jobCollected = seriesProgress.CollectedCountByJob[j];
            var jobAvailable = seriesProgress.AvailableCountByJob[j];

            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowMinHeight);
            ImGui.PushID(j);

            // 第 0 列：职业图标 + 名称 + 收录进度
            ImGui.TableSetColumnIndex(0);
            var cellCenterOffsetY = MathF.Max(0f, (tileSize - UiTheme.Scaled(20f)) * 0.5f);
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() + cellCenterOffsetY);
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, jobInfo.IconId, false, 20f);
            ImGui.SameLine(0f, UiTheme.Scaled(5f));
            var jobDone = jobAvailable > 0 && jobCollected == jobAvailable;
            UiFormat.DrawColoredText(jobDone ? UiFormat.ColorSuccess : UiFormat.ColorTextSoft, jobInfo.Name);
            ImGui.SameLine(0f, UiTheme.Scaled(4f));
            UiFormat.DrawColoredText(
                jobDone ? UiFormat.ColorSuccess : UiFormat.ColorMuted,
                $"{jobCollected}/{jobAvailable}");

            // 第 1..N 列：各阶段武器格子
            for (var s = 0; s < stageCount; s++)
            {
                ImGui.TableSetColumnIndex(s + 1);
                var slot = rowSlots[s];
                var availW = ImGui.GetContentRegionAvail().X;

                if (!slot.IsAvailable)
                {
                    var dashSize = ImGui.CalcTextSize("—");
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availW - dashSize.X) * 0.5f));
                    ImGui.SetCursorPosY(ImGui.GetCursorPosY() + MathF.Max(0f, (tileSize - dashSize.Y) * 0.5f));
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "—");
                    continue;
                }

                var matched = this.MatchesCollectFilter(slot)
                    && (term.Length == 0 || this.MatchesSearch(term, jobInfo, series.Stages[s], slot));

                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availW - tileSize) * 0.5f));
                this.DrawWeaponTile(
                    $"##tile_{j}_{s}",
                    tileSize,
                    series,
                    series.Stages[s],
                    jobInfo,
                    slot,
                    dimByFilter: !matched,
                    service);
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void DrawSingleStageGrid(SpecialWeaponSeriesProgress seriesProgress, SpecialWeaponService service)
    {
        var series = seriesProgress.Series;
        if (series.Stages.Count == 0)
        {
            return;
        }

        var stage = series.Stages[0];
        var term = this.searchText.Trim();
        var entries = new List<(SpecialWeaponJobDisplay Job, SpecialWeaponSlotStatus Slot)>();

        for (var j = 0; j < series.JobIds.Count; j++)
        {
            var slot = seriesProgress.SlotsByJobAndStage[j][0];
            if (!slot.IsAvailable || !this.MatchesCollectFilter(slot))
            {
                continue;
            }

            var jobInfo = service.GetJobDisplay(series.JobIds[j]);
            if (term.Length > 0 && !this.MatchesSearch(term, jobInfo, stage, slot))
            {
                continue;
            }

            entries.Add((jobInfo, slot));
        }

        if (entries.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "请调整筛选条件，查看更多特殊武器。");
            return;
        }

        var availX = ImGui.GetContentRegionAvail().X;
        var columns = Math.Clamp((int)(availX / UiTheme.Scaled(252f)), 1, 4);
        var tableHeight = MathF.Max(UiTheme.Scaled(220f), ImGui.GetContentRegionAvail().Y);

        if (!ImGui.BeginTable(
                $"StockMateSwGrid_{series.Code}",
                columns,
                ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchSame,
                new Vector2(0f, tableHeight)))
        {
            return;
        }

        var tileSize = UiTheme.Scaled(38f);
        for (var i = 0; i < entries.Count; i++)
        {
            if (i % columns == 0)
            {
                ImGui.TableNextRow();
            }

            ImGui.TableSetColumnIndex(i % columns);
            var (jobInfo, slot) = entries[i];
            var meta = this.plugin.Inventory.GetItemMetadata(slot.ItemId);
            var itemName = UiFormat.ResolveItemDisplayName(slot.ItemId, meta.Name);
            var (statusText, statusColor) = GetMethodBadge(slot.Method);

            ImGui.PushID(i);
            var draw = ImGui.GetWindowDrawList();
            var cardMin = ImGui.GetCursorScreenPos();
            var cardWidth = ImGui.GetContentRegionAvail().X;

            draw.ChannelsSplit(2);
            draw.ChannelsSetCurrent(1);
            ImGui.BeginGroup();
            ImGui.Dummy(new Vector2(cardWidth, UiTheme.Scaled(3f)));
            ImGui.Indent(UiTheme.Scaled(10f));

            this.DrawWeaponTile($"##cardTile_{i}", tileSize, series, stage, jobInfo, slot, dimByFilter: false, service);
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            ImGui.BeginGroup();
            UiFormat.DrawCopyableItemName(
                itemName,
                slot.IsCollected ? UiFormat.ColorGold : UiFormat.ColorTextSoft,
                alignToFrame: false);
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                this.OpenSlotContext(series, stage, slot, itemName);
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(this.BuildSlotTooltip(series, stage, jobInfo, slot, itemName, service));
            }

            UiFormat.DrawColoredText(UiFormat.ColorMuted, jobInfo.Name);
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.DrawColoredText(statusColor, statusText);
            ImGui.EndGroup();

            ImGui.Unindent(UiTheme.Scaled(10f));
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(4f)));
            ImGui.EndGroup();

            var cardMax = new Vector2(cardMin.X + cardWidth, ImGui.GetItemRectMax().Y);
            draw.ChannelsSetCurrent(0);
            UiFormat.DrawStripeCardFrame(
                cardMin,
                cardMax,
                slot.IsCollected ? statusColor : UiFormat.ColorMuted);
            draw.ChannelsMerge();
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void DrawWeaponTile(
        string buttonId,
        float tileSize,
        SpecialWeaponSeriesDefinition series,
        SpecialWeaponStageDefinition stage,
        SpecialWeaponJobDisplay jobInfo,
        SpecialWeaponSlotStatus slot,
        bool dimByFilter,
        SpecialWeaponService service)
    {
        var meta = this.plugin.Inventory.GetItemMetadata(slot.ItemId);
        var itemName = UiFormat.ResolveItemDisplayName(slot.ItemId, meta.Name);
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(tileSize, tileSize);
        var max = pos + size;

        var clicked = ImGui.InvisibleButton(buttonId, size);
        var hovered = ImGui.IsItemHovered();
        var rightClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        if (clicked)
        {
            UiFormat.CopyItemName(itemName);
        }

        if (rightClicked)
        {
            this.OpenSlotContext(series, stage, slot, itemName);
        }

        var draw = ImGui.GetWindowDrawList();
        var rounding = UiTheme.Scaled(5f);
        var s = UiTheme.Scale;

        // 槽位底板
        var bgAlpha = dimByFilter ? 0.25f : (slot.IsCollected ? 0.92f : 0.58f);
        draw.AddRectFilled(pos, max, UiTheme.RgbU32(UiTheme.Current.Field, bgAlpha), rounding);

        // 游戏武器图标
        var iconPad = 2f * s;
        var iconMin = pos + new Vector2(iconPad);
        var iconMax = max - new Vector2(iconPad);
        var tintAlpha = dimByFilter
            ? 0.14f
            : slot.Method switch
            {
                SpecialWeaponCollectMethod.OwnedDirectly => 1.0f,
                SpecialWeaponCollectMethod.OwnedReplica => 0.95f,
                SpecialWeaponCollectMethod.AchievementUnlocked => 0.84f,
                SpecialWeaponCollectMethod.InferredFromLaterStage => 0.72f,
                _ => 0.24f,
            };
        var tint = slot.IsCollected
            ? ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, tintAlpha))
            : ImGui.ColorConvertFloat4ToU32(new Vector4(0.75f, 0.78f, 0.84f, tintAlpha));

        if (meta.IconId > 0
            && this.plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(meta.IconId, false)).TryGetWrap(out var wrap, out _))
        {
            draw.AddImageRounded(wrap.Handle, iconMin, iconMax, Vector2.Zero, Vector2.One, tint, MathF.Max(1f, rounding - iconPad));
        }

        // 状态边框
        var (_, borderColorVec) = GetMethodBadge(slot.Method);
        var borderCol = slot.IsCollected
            ? ImGui.ColorConvertFloat4ToU32(borderColorVec with { W = dimByFilter ? 0.25f : (hovered ? 1.0f : 0.86f) })
            : UiTheme.RgbU32(UiTheme.Current.Edge, hovered ? 0.78f : (dimByFilter ? 0.15f : 0.35f));
        draw.AddRect(pos, max, borderCol, rounding, ImDrawFlags.None, (slot.IsCollected ? 1.6f : 1.0f) * s);

        // 右上角微型状态角标
        if (slot.IsCollected && !dimByFilter)
        {
            var badge = slot.Method switch
            {
                SpecialWeaponCollectMethod.OwnedDirectly => "持有",
                SpecialWeaponCollectMethod.OwnedReplica => "复刻",
                SpecialWeaponCollectMethod.AchievementUnlocked => "成就",
                SpecialWeaponCollectMethod.InferredFromLaterStage => "推演",
                _ => string.Empty,
            };
            if (badge.Length > 0)
            {
                DrawMicroBadge(draw, max.X, pos.Y, badge, borderColorVec, alignRight: true, alignBottom: false);
            }
        }

        // 骑士副手盾角标（左下角）
        if (slot.ShieldItemId != 0 && !dimByFilter)
        {
            var shieldColor = slot.HasShieldDirectly ? UiFormat.ColorSuccess : UiFormat.ColorMuted;
            DrawMicroBadge(draw, pos.X, max.Y, "副盾", shieldColor, alignRight: false, alignBottom: true);
        }

        if (hovered)
        {
            ImGui.SetTooltip(this.BuildSlotTooltip(series, stage, jobInfo, slot, itemName, service));
        }
    }

    private static void DrawMicroBadge(
        ImDrawListPtr draw,
        float anchorX,
        float anchorY,
        string text,
        Vector4 accentColor,
        bool alignRight,
        bool alignBottom)
    {
        var font = ImGui.GetFont();
        var baseFontSize = MathF.Max(1f, ImGui.GetFontSize());
        var fontSize = MathF.Max(10f, baseFontSize * 0.72f);
        var textSize = ImGui.CalcTextSize(text) * (fontSize / baseFontSize);
        var pad = new Vector2(2.5f, 0.5f) * UiTheme.Scale;
        var boxSize = textSize + (pad * 2f);
        var min = new Vector2(
            alignRight ? anchorX - boxSize.X : anchorX,
            alignBottom ? anchorY - boxSize.Y : anchorY);
        var max = min + boxSize;

        draw.AddRectFilled(min, max, UiTheme.RgbU32(0x10141Bu, 0.88f), UiTheme.Scaled(3f));
        draw.AddText(font, fontSize, min + pad, ImGui.ColorConvertFloat4ToU32(accentColor), text);
    }

    private string BuildSlotTooltip(
        SpecialWeaponSeriesDefinition series,
        SpecialWeaponStageDefinition stage,
        SpecialWeaponJobDisplay jobInfo,
        SpecialWeaponSlotStatus slot,
        string itemName,
        SpecialWeaponService service)
    {
        var lines = new List<string>
        {
            $"{itemName}（物品编号：{slot.ItemId}）",
            $"武器系列：{series.Name} · {stage.FullName}",
            $"适用职业：{jobInfo.Name}",
        };

        if (slot.ShieldItemId != 0)
        {
            var shieldName = UiFormat.ResolveItemDisplayName(
                slot.ShieldItemId,
                this.plugin.Inventory.GetItemMetadata(slot.ShieldItemId).Name);
            lines.Add($"配套盾牌：{shieldName}（编号：{slot.ShieldItemId}）");
        }

        var statusLine = slot.Method switch
        {
            SpecialWeaponCollectMethod.OwnedDirectly => "收录状态：已收录（实际持有）",
            SpecialWeaponCollectMethod.OwnedReplica => "收录状态：已收录（持有复刻品）",
            SpecialWeaponCollectMethod.AchievementUnlocked => "收录状态：已收录（已达成关联成就）",
            SpecialWeaponCollectMethod.InferredFromLaterStage => $"收录状态：根据「{slot.InferredByStageName}」的进度推演为已收录",
            _ => "收录状态：未收录",
        };
        lines.Add(statusLine);

        if (slot.HeldLocations.Count > 0)
        {
            lines.Add($"主手存放：{string.Join("、", slot.HeldLocations)}");
        }

        if (slot.ShieldLocations.Count > 0)
        {
            lines.Add($"副手盾存放：{string.Join("、", slot.ShieldLocations)}");
        }
        else if (slot.ShieldItemId != 0 && slot.HasMainDirectly)
        {
            lines.Add("副手盾：尚未持有");
        }

        if (slot.ReplicaLocations.Count > 0)
        {
            lines.Add($"复刻品存放：{string.Join("、", slot.ReplicaLocations)}");
        }

        if (slot.MatchedAchievementId != 0)
        {
            lines.Add($"已达成的成就：{service.GetAchievementName(slot.MatchedAchievementId)}（编号：{slot.MatchedAchievementId}）");
        }
        else if (slot.RelatedAchievementIds.Count > 0)
        {
            var firstAchId = slot.RelatedAchievementIds[0];
            lines.Add($"关联成就：{service.GetAchievementName(firstAchId)}（编号：{firstAchId}）");
        }

        if (this.plugin.IsItemProtected(slot.ItemId))
        {
            lines.Add("此武器已受保护，库存页面已禁用勾选、npc商店售卖和丢弃操作。");
        }

        lines.Add("左键点击可复制武器全称，右键点击可查看成就或管理永久白名单。");
        return string.Join("\n", lines);
    }

    private void OpenSlotContext(
        SpecialWeaponSeriesDefinition series,
        SpecialWeaponStageDefinition stage,
        SpecialWeaponSlotStatus slot,
        string itemName)
    {
        var shieldName = slot.ShieldItemId != 0
            ? UiFormat.ResolveItemDisplayName(slot.ShieldItemId, this.plugin.Inventory.GetItemMetadata(slot.ShieldItemId).Name)
            : string.Empty;
        this.contextSlot = new SlotContextData(
            slot.ItemId,
            itemName,
            slot.ShieldItemId,
            shieldName,
            series.Name,
            stage.FullName,
            slot.RelatedAchievementIds);
        this.openContextPopup = true;
    }

    private void DrawSlotContextMenu(SpecialWeaponService service)
    {
        if (this.openContextPopup && this.contextSlot is not null)
        {
            ImGui.OpenPopup(SlotContextPopupId);
            this.openContextPopup = false;
        }

        var ctx = this.contextSlot;
        if (ctx is null || !ImGui.BeginPopup(SlotContextPopupId))
        {
            return;
        }

        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{ctx.ItemName}（编号：{ctx.ItemId}）");
        UiFormat.DrawColoredText(UiFormat.ColorMuted, $"{ctx.SeriesName} · {ctx.StageFullName}");
        ImGui.Separator();

        if (ImGui.MenuItem("复制武器全称"u8))
        {
            UiFormat.CopyItemName(ctx.ItemName);
        }

        if (ctx.ShieldItemId != 0 && ImGui.MenuItem($"复制配套盾牌：{ctx.ShieldName}"))
        {
            UiFormat.CopyItemName(ctx.ShieldName);
        }

        if (ctx.RelatedAchievementIds.Count > 0)
        {
            var achId = ctx.RelatedAchievementIds[0];
            var achName = service.GetAchievementName(achId);
            if (ImGui.MenuItem($"查看成就：{achName}"))
            {
                if (!service.OpenAchievementById(achId))
                {
                    this.ShowToast("请登录角色后打开成就页面。");
                }
            }
        }

        ImGui.Separator();

        var store = this.plugin.ManualOverrides;
        var isManuallyProtected = store.IsProtected(ctx.ItemId);
        var label = isManuallyProtected ? "移出个人永久白名单" : "加入个人永久白名单";
        if (ImGui.MenuItem(label))
        {
            var changed = store.SetProtected(ctx.ItemId, !isManuallyProtected);
            if (ctx.ShieldItemId != 0)
            {
                changed |= store.SetProtected(ctx.ShieldItemId, !isManuallyProtected);
            }

            if (changed)
            {
                this.plugin.SaveConfiguration();
                this.ShowToast(isManuallyProtected
                    ? $"已将【{ctx.ItemName}】移出个人永久白名单。"
                    : $"已将【{ctx.ItemName}】加入个人永久白名单。");
            }
        }

        ImGui.EndPopup();
    }

    private bool MatchesCollectFilter(SpecialWeaponSlotStatus slot) => this.collectFilter switch
    {
        CollectFilterMode.CollectedOnly => slot.IsCollected,
        CollectFilterMode.UncollectedOnly => !slot.IsCollected,
        _ => true,
    };

    private bool MatchesSearch(
        string term,
        SpecialWeaponJobDisplay jobInfo,
        SpecialWeaponStageDefinition stage,
        SpecialWeaponSlotStatus slot)
    {
        if (jobInfo.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || jobInfo.Abbreviation.Contains(term, StringComparison.OrdinalIgnoreCase)
            || stage.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || stage.FullName.Contains(term, StringComparison.OrdinalIgnoreCase)
            || slot.ItemId.ToString(CultureInfo.InvariantCulture).Contains(term, StringComparison.Ordinal))
        {
            return true;
        }

        var meta = this.plugin.Inventory.GetItemMetadata(slot.ItemId);
        return meta.Name.Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private static (string Label, Vector4 Color) GetMethodBadge(SpecialWeaponCollectMethod method) => method switch
    {
        SpecialWeaponCollectMethod.OwnedDirectly => ("实际持有", UiFormat.ColorSuccess),
        SpecialWeaponCollectMethod.OwnedReplica => ("持有复刻", UiFormat.ColorGold),
        SpecialWeaponCollectMethod.AchievementUnlocked => ("成就已得", UiFormat.ColorAccent),
        SpecialWeaponCollectMethod.InferredFromLaterStage => ("前置推演", UiFormat.ColorWarning),
        _ => ("未收录", UiFormat.ColorMuted),
    };
}
