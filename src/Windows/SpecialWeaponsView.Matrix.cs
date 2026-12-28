using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using StockMate.Presentation;
using StockMate.SpecialWeapons;

namespace StockMate.Windows;

internal sealed partial class SpecialWeaponsView
{
    private void DrawMultiStageMatrix(SpecialWeaponSeriesProgress seriesProgress, SpecialWeaponService service)
    {
        var series = seriesProgress.Series;
        var stageCount = series.Stages.Count;

        // 按状态筛选可见职业行
        var visibleJobIndices = new List<int>(series.JobIds.Count);
        for (var j = 0; j < series.JobIds.Count; j++)
        {
            var rowSlots = seriesProgress.SlotsByJobAndStage[j];
            for (var s = 0; s < stageCount; s++)
            {
                var slot = rowSlots[s];
                if (slot.IsAvailable && this.MatchesCollectFilter(slot))
                {
                    visibleJobIndices.Add(j);
                    break;
                }
            }
        }

        if (visibleJobIndices.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "当前筛选状态下没有匹配的特殊武器。");
            return;
        }

        var avail = ImGui.GetContentRegionAvail();
        var tableHeight = MathF.Max(UiTheme.Scaled(240f), avail.Y);
        var metrics = SpecialWeaponUiLayout.ComputeMatrixMetrics(stageCount, UiTheme.Scale, avail.X);

        if (!ImGui.BeginTable(
                $"StockMateSwMatrixV2_{series.Code}",
                stageCount + 1,
                ImGuiTableFlags.BordersOuter
                    | ImGuiTableFlags.BordersInnerV
                    | ImGuiTableFlags.BordersInnerH
                    | ImGuiTableFlags.RowBg
                    | ImGuiTableFlags.ScrollX
                    | ImGuiTableFlags.ScrollY
                    | ImGuiTableFlags.SizingFixedFit,
                new Vector2(0f, tableHeight),
                metrics.InnerWidth))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(1, 1);
        ImGui.TableSetupColumn("职业"u8, ImGuiTableColumnFlags.WidthFixed, metrics.JobColumnWidth);
        for (var s = 0; s < stageCount; s++)
        {
            ImGui.TableSetupColumn($"###st_{s}", ImGuiTableColumnFlags.WidthStretch, 1f);
        }

        // 自定义表头行：阶段名称居中显示，悬停提供完整阶段与图腾信息
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableSetColumnIndex(0);
        ImGui.TableHeader("职业"u8);
        var headerDraw = ImGui.GetWindowDrawList();
        var headerTextCol = ImGui.ColorConvertFloat4ToU32(UiFormat.ColorTextSoft);
        for (var s = 0; s < stageCount; s++)
        {
            ImGui.TableSetColumnIndex(s + 1);
            var sp = seriesProgress.StageProgress[s];
            var headerDisplay = sp.Stage.TotemItemId != 0 && sp.TotemQuantity > 0
                ? $"{sp.Stage.Name} ({sp.TotemQuantity})"
                : sp.Stage.Name;
            ImGui.TableHeader($"###hdr_{s}");
            var hdrMin = ImGui.GetItemRectMin();
            var hdrMax = ImGui.GetItemRectMax();
            var hdrTextSize = ImGui.CalcTextSize(headerDisplay);
            var hdrX = hdrMin.X + MathF.Max(UiTheme.Scaled(2f), (hdrMax.X - hdrMin.X - hdrTextSize.X) * 0.5f);
            var hdrY = hdrMin.Y + MathF.Max(0f, (hdrMax.Y - hdrMin.Y - hdrTextSize.Y) * 0.5f);
            headerDraw.AddText(new Vector2(hdrX, hdrY), headerTextCol, headerDisplay);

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

        var tileSize = metrics.TileSize;
        var cellTopPad = UiTheme.Scaled(6f);
        var subGap = UiTheme.Scaled(3f);
        var subFontSize = MathF.Max(11f, ImGui.GetFontSize() * 0.84f);
        var subHeight = MathF.Ceiling(subFontSize);
        var tileBlockHeight = tileSize + subGap + subHeight;
        var rowMinHeight = tileBlockHeight + (cellTopPad * 2f);
        var jobIconSize = 22f;
        var textLineHeight = ImGui.GetTextLineHeight();

        for (var rowIdx = 0; rowIdx < visibleJobIndices.Count; rowIdx++)
        {
            var j = visibleJobIndices[rowIdx];
            var jobInfo = service.GetJobDisplay(series.JobIds[j]);
            var rowSlots = seriesProgress.SlotsByJobAndStage[j];
            var jobCollected = seriesProgress.CollectedCountByJob[j];
            var jobAvailable = seriesProgress.AvailableCountByJob[j];

            ImGui.TableNextRow(ImGuiTableRowFlags.None, rowMinHeight);
            ImGui.PushID(j);

            // 第 0 列：职业图标 + 名称 + 收录进度（垂直居中于整行内容区）
            ImGui.TableSetColumnIndex(0);
            var colTopY = ImGui.GetCursorPosY() + cellTopPad;
            var iconOffsetY = MathF.Max(0f, (tileBlockHeight - UiTheme.Scaled(jobIconSize)) * 0.5f);
            var textOffsetY = MathF.Max(0f, (tileBlockHeight - textLineHeight) * 0.5f);
            ImGui.SetCursorPosY(colTopY + iconOffsetY);
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, jobInfo.IconId, false, jobIconSize);
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            ImGui.SetCursorPosY(colTopY + textOffsetY);
            var jobDone = jobAvailable > 0 && jobCollected == jobAvailable;
            UiFormat.DrawColoredText(jobDone ? UiFormat.ColorSuccess : UiFormat.ColorTextSoft, jobInfo.Name);
            ImGui.SameLine(0f, UiTheme.Scaled(5f));
            ImGui.SetCursorPosY(colTopY + textOffsetY);
            UiFormat.DrawColoredText(
                jobDone ? UiFormat.ColorSuccess : UiFormat.ColorMuted,
                $"{jobCollected}/{jobAvailable}");

            // 第 1..N 列：大图标与下方状态标签居中排布
            for (var s = 0; s < stageCount; s++)
            {
                ImGui.TableSetColumnIndex(s + 1);
                var slot = rowSlots[s];
                var availW = ImGui.GetContentRegionAvail().X;
                var cellStartY = ImGui.GetCursorPosY() + cellTopPad;

                if (!slot.IsAvailable)
                {
                    var dashSize = ImGui.CalcTextSize("—");
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availW - dashSize.X) * 0.5f));
                    ImGui.SetCursorPosY(cellStartY + MathF.Max(0f, (tileBlockHeight - dashSize.Y) * 0.5f));
                    UiFormat.DrawColoredText(UiFormat.ColorMuted, "—");
                    continue;
                }

                var matched = this.MatchesCollectFilter(slot);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (availW - tileSize) * 0.5f));
                ImGui.SetCursorPosY(cellStartY);
                var tileScreenPos = ImGui.GetCursorScreenPos();
                this.DrawWeaponTile(
                    $"##tile_{j}_{s}",
                    tileSize,
                    series,
                    series.Stages[s],
                    jobInfo,
                    slot,
                    dimByFilter: !matched,
                    service);

                DrawTileSubLabel(tileScreenPos, tileSize, subGap, subFontSize, slot, dimByFilter: !matched);
                ImGui.SetCursorPosY(cellStartY + tileBlockHeight);
                ImGui.Dummy(new Vector2(0f, cellTopPad));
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
        var entries = new List<(SpecialWeaponJobDisplay Job, SpecialWeaponSlotStatus Slot)>();

        for (var j = 0; j < series.JobIds.Count; j++)
        {
            var slot = seriesProgress.SlotsByJobAndStage[j][0];
            if (!slot.IsAvailable || !this.MatchesCollectFilter(slot))
            {
                continue;
            }

            entries.Add((service.GetJobDisplay(series.JobIds[j]), slot));
        }

        if (entries.Count == 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, "当前筛选状态下没有匹配的特殊武器。");
            return;
        }

        var availX = ImGui.GetContentRegionAvail().X;
        var columns = SpecialWeaponUiLayout.ComputeGridColumns(availX, UiTheme.Scale);
        var tableHeight = MathF.Max(UiTheme.Scaled(240f), ImGui.GetContentRegionAvail().Y);

        if (!ImGui.BeginTable(
                $"StockMateSwGridV2_{series.Code}_{columns}",
                columns,
                ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoSavedSettings,
                new Vector2(0f, tableHeight)))
        {
            return;
        }

        var tileSize = UiTheme.Scaled(48f);
        var twoLinesHeight = (ImGui.GetTextLineHeight() * 2f) + ImGui.GetStyle().ItemSpacing.Y;
        var textTopOffsetY = MathF.Max(0f, (tileSize - twoLinesHeight) * 0.5f);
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
            ImGui.Dummy(new Vector2(cardWidth, UiTheme.Scaled(8f)));
            ImGui.Indent(UiTheme.Scaled(12f));

            var tileStartY = ImGui.GetCursorPosY();
            this.DrawWeaponTile($"##cardTile_{i}", tileSize, series, stage, jobInfo, slot, dimByFilter: false, service);
            ImGui.SameLine(0f, UiTheme.Scaled(12f));
            ImGui.SetCursorPosY(tileStartY + textTopOffsetY);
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
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            UiFormat.DrawColoredText(statusColor, statusText);
            if (slot.ShieldItemId != 0)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                UiFormat.DrawColoredText(slot.HasShieldDirectly ? UiFormat.ColorSuccess : UiFormat.ColorMuted, "· 副盾");
            }

            ImGui.EndGroup();

            ImGui.Unindent(UiTheme.Scaled(12f));
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(8f)));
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
        var rounding = UiTheme.Scaled(6f);
        var s = UiTheme.Scale;

        // 槽位底板
        var bgAlpha = dimByFilter ? 0.25f : (slot.IsCollected ? 0.94f : 0.58f);
        draw.AddRectFilled(pos, max, UiTheme.RgbU32(UiTheme.Current.Field, bgAlpha), rounding);

        // 游戏武器图标（不叠压角标，完整露出武器外形）
        var iconPad = 2.5f * s;
        var iconMin = pos + new Vector2(iconPad);
        var iconMax = max - new Vector2(iconPad);
        var tintAlpha = dimByFilter
            ? 0.14f
            : slot.Method switch
            {
                SpecialWeaponCollectMethod.OwnedDirectly => 1.0f,
                SpecialWeaponCollectMethod.OwnedReplica => 0.96f,
                SpecialWeaponCollectMethod.AchievementUnlocked => 0.88f,
                SpecialWeaponCollectMethod.InferredFromLaterStage => 0.78f,
                _ => 0.28f,
            };
        var tint = slot.IsCollected
            ? ImGui.ColorConvertFloat4ToU32(new Vector4(1f, 1f, 1f, tintAlpha))
            : ImGui.ColorConvertFloat4ToU32(new Vector4(0.76f, 0.80f, 0.86f, tintAlpha));

        if (meta.IconId > 0
            && this.plugin.TextureProvider.GetFromGameIcon(new GameIconLookup(meta.IconId, false)).TryGetWrap(out var wrap, out _))
        {
            draw.AddImageRounded(wrap.Handle, iconMin, iconMax, Vector2.Zero, Vector2.One, tint, MathF.Max(1.5f, rounding - iconPad));
        }

        // 状态边框
        var (_, borderColorVec) = GetMethodBadge(slot.Method);
        var borderCol = slot.IsCollected
            ? ImGui.ColorConvertFloat4ToU32(borderColorVec with { W = dimByFilter ? 0.25f : (hovered ? 1.0f : 0.88f) })
            : UiTheme.RgbU32(UiTheme.Current.Edge, hovered ? 0.82f : (dimByFilter ? 0.15f : 0.36f));
        draw.AddRect(pos, max, borderCol, rounding, ImDrawFlags.None, (slot.IsCollected ? 2.0f : 1.0f) * s);

        if (hovered)
        {
            ImGui.SetTooltip(this.BuildSlotTooltip(series, stage, jobInfo, slot, itemName, service));
        }
    }

    private static void DrawTileSubLabel(
        Vector2 tileScreenPos,
        float tileSize,
        float subGap,
        float fontSize,
        SpecialWeaponSlotStatus slot,
        bool dimByFilter)
    {
        var shortLabel = slot.Method switch
        {
            SpecialWeaponCollectMethod.OwnedDirectly => "持有",
            SpecialWeaponCollectMethod.OwnedReplica => "复刻",
            SpecialWeaponCollectMethod.AchievementUnlocked => "成就",
            SpecialWeaponCollectMethod.InferredFromLaterStage => "推演",
            _ => null,
        };
        var (statusText, showShieldTag) = SpecialWeaponUiLayout.ComputeSubLabel(
            slot.IsCollected,
            slot.ShieldItemId != 0,
            dimByFilter,
            shortLabel);
        if (statusText is null && !showShieldTag)
        {
            return;
        }

        var font = ImGui.GetFont();
        var scaleRatio = fontSize / MathF.Max(1f, ImGui.GetFontSize());
        var (_, statusColor) = GetMethodBadge(slot.Method);
        var shieldColor = slot.HasShieldDirectly ? UiFormat.ColorSuccess : UiFormat.ColorMuted;
        var draw = ImGui.GetWindowDrawList();
        var centerX = tileScreenPos.X + (tileSize * 0.5f);
        var y = tileScreenPos.Y + tileSize + subGap;

        if (statusText is not null && showShieldTag)
        {
            var statusW = ImGui.CalcTextSize(statusText).X * scaleRatio;
            var dotW = ImGui.CalcTextSize("·").X * scaleRatio;
            var shieldW = ImGui.CalcTextSize("盾").X * scaleRatio;
            var x = centerX - ((statusW + dotW + shieldW) * 0.5f);
            draw.AddText(font, fontSize, new Vector2(x, y), ImGui.ColorConvertFloat4ToU32(statusColor), statusText);
            draw.AddText(font, fontSize, new Vector2(x + statusW, y), ImGui.ColorConvertFloat4ToU32(UiFormat.ColorMuted), "·");
            draw.AddText(font, fontSize, new Vector2(x + statusW + dotW, y), ImGui.ColorConvertFloat4ToU32(shieldColor), "盾");
            return;
        }

        var singleText = statusText ?? "副盾";
        var singleColor = statusText is not null ? statusColor : shieldColor;
        var singleW = ImGui.CalcTextSize(singleText).X * scaleRatio;
        draw.AddText(font, fontSize, new Vector2(centerX - (singleW * 0.5f), y), ImGui.ColorConvertFloat4ToU32(singleColor), singleText);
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

    private static (string Label, Vector4 Color) GetMethodBadge(SpecialWeaponCollectMethod method) => method switch
    {
        SpecialWeaponCollectMethod.OwnedDirectly => ("实际持有", UiFormat.ColorSuccess),
        SpecialWeaponCollectMethod.OwnedReplica => ("持有复刻", UiFormat.ColorGold),
        SpecialWeaponCollectMethod.AchievementUnlocked => ("成就已得", UiFormat.ColorAccent),
        SpecialWeaponCollectMethod.InferredFromLaterStage => ("前置推演", UiFormat.ColorWarning),
        _ => ("未收录", UiFormat.ColorMuted),
    };
}
