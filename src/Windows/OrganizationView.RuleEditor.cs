using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Presentation;
using StockMate.Rules;

namespace StockMate.Windows;

internal sealed partial class OrganizationView
{
    private bool DrawRuleBlocksEditor(string charKey, RetainerOrganizationRule rule, RetainerOrganizationStore orgStore)
    {
        var changed = false;
        var shouldSave = false;
        var boxWidth = MathF.Max(UiTheme.Scaled(260f), ImGui.GetContentRegionAvail().X - UiTheme.Scaled(8f));

        // 区块 1：物品类型（五大可折叠分类卡：制作材料 / 白名单与保护组 / 收藏道具 / 房屋家具 / 剩余类型）
        var (catChanged, catSave) = DrawRuleSectionBox(
            "1. 物品类型",
            "可多选，符合任一类型即可",
            boxWidth,
            innerWidth => this.DrawFiveBundlesSection(rule, innerWidth));
        changed |= catChanged;
        shouldSave |= catSave;
        ImGui.Spacing();

        // 区块 2：缩小范围（可选，未填写时默认折叠，仅保留名称关键词与物品等级过滤）
        var hasNarrow = rule.HasUniversalFilterConditions;
        var narrowExpanded = hasNarrow || this.expandedNarrowRuleIds.Contains(rule.RuleId);
        var (genChanged, genSave) = DrawRuleSectionBox(
            "2. 缩小范围（可选）",
            narrowExpanded
                ? "同时满足已填条件。未选类型时，筛选全部物品"
                : "展开后可按名称和物品等级筛选",
            boxWidth,
            innerWidth => this.DrawUniversalFilterSection(rule, ImGui.GetCursorScreenPos().X + innerWidth),
            collapsible: !hasNarrow,
            isCollapsed: !narrowExpanded,
            onToggleCollapse: () =>
            {
                if (this.expandedNarrowRuleIds.Contains(rule.RuleId))
                {
                    this.expandedNarrowRuleIds.Remove(rule.RuleId);
                }
                else
                {
                    this.expandedNarrowRuleIds.Add(rule.RuleId);
                }
            });
        changed |= genChanged;
        shouldSave |= genSave;
        ImGui.Spacing();

        // 区块 3：指定物品直通（直接命中，无需满足上方条件）
        var (pinChanged, pinSave) = DrawRuleSectionBox(
            "3. 指定物品",
            "忽略本条规则的筛选条件，仍按规则顺序分仓",
            boxWidth,
            innerWidth =>
            {
                var c = this.DrawPinnedItemsSection(charKey, rule, ImGui.GetCursorScreenPos().X + innerWidth);
                return (c, c);
            });
        changed |= pinChanged;
        shouldSave |= pinSave;

        if (changed)
        {
            orgStore.TouchRevision();
        }

        return shouldSave;
    }

    private static (bool Changed, bool ShouldSave) DrawRuleSectionBox(
        string title,
        string subtitle,
        float boxWidth,
        Func<float, (bool Changed, bool ShouldSave)> drawBody,
        bool collapsible = false,
        bool isCollapsed = false,
        Action? onToggleCollapse = null)
    {
        var padX = UiTheme.Scaled(10f);
        var padY = UiTheme.Scaled(7f);
        var boxMin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var innerRight = boxMin.X + boxWidth - padX;

        ImGui.SetCursorScreenPos(new Vector2(boxMin.X + padX, boxMin.Y + padY));
        ImGui.BeginGroup();
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, title);
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        var arrowSize = ImGui.GetTextLineHeight();
        var subtitleMaxWidth = collapsible
            ? MathF.Max(UiTheme.Scaled(60f), innerRight - ImGui.GetCursorScreenPos().X - arrowSize - UiTheme.Scaled(8f))
            : MathF.Max(UiTheme.Scaled(60f), innerRight - ImGui.GetCursorScreenPos().X);
        var visibleSubtitle = TruncateTextToWidth(subtitle, subtitleMaxWidth);
        UiFormat.DrawColoredText(UiFormat.ColorMuted, visibleSubtitle);
        if (visibleSubtitle != subtitle && ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(subtitle);
        }

        if (collapsible && onToggleCollapse is not null)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var cur = ImGui.GetCursorScreenPos();
            var arrowX = innerRight - arrowSize;
            if (arrowX > cur.X)
            {
                ImGui.SetCursorScreenPos(new Vector2(arrowX, cur.Y));
            }

            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0f));
            var toggled = ImGui.ArrowButton($"##secCol_{title}", isCollapsed ? ImGuiDir.Right : ImGuiDir.Down);
            ImGui.PopStyleVar();
            if (toggled)
            {
                onToggleCollapse();
                isCollapsed = !isCollapsed;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(isCollapsed ? $"展开「{title}」" : $"收起「{title}」");
            }
        }

        (bool Changed, bool ShouldSave) result = (false, false);
        if (!isCollapsed)
        {
            ImGui.Spacing();
            var innerWidth = MathF.Max(UiTheme.Scaled(220f), boxWidth - (padX * 2f));
            result = drawBody(innerWidth);
        }

        ImGui.EndGroup();

        var boxMax = new Vector2(boxMin.X + boxWidth, ImGui.GetItemRectMax().Y + padY);
        var theme = UiTheme.Current;
        var radius = UiTheme.Scaled(6f);
        draw.ChannelsSetCurrent(1);
        draw.AddRectFilled(boxMin, boxMax, UiTheme.RgbU32(theme.Base, theme.IsLight ? 0.45f : 0.48f), radius);
        draw.AddRect(boxMin, boxMax, UiTheme.RgbU32(theme.Edge, 0.50f), radius);
        draw.ChannelsSetCurrent(4);

        ImGui.SetCursorScreenPos(new Vector2(boxMin.X, boxMax.Y));
        ImGui.Dummy(Vector2.Zero);
        return result;
    }

    private (bool Changed, bool ShouldSave) DrawBundleCardBox(
        string ruleId,
        string bundleKey,
        string title,
        string tooltip,
        bool selected,
        string selectedStatus,
        float boxWidth,
        Action<bool> onToggleSelected,
        Func<float, (bool Changed, bool ShouldSave)> drawBody)
    {
        var changed = false;
        var shouldSave = false;
        var padX = UiTheme.Scaled(9f);
        var padY = UiTheme.Scaled(6f);
        var boxMin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var foldKey = $"{ruleId}:{bundleKey}";
        var isCollapsed = this.collapsedBundleKeys.Contains(foldKey);

        ImGui.SetCursorScreenPos(new Vector2(boxMin.X + padX, boxMin.Y + padY));
        ImGui.BeginGroup();

        var innerWidth = MathF.Max(UiTheme.Scaled(200f), boxWidth - (padX * 2f));
        var innerRight = boxMin.X + boxWidth - padX;

        // 标题行：大类启用开关（全高按钮，与右侧折叠箭头等高对齐）+ 状态提示 + 右上角大类折叠按钮
        if (DrawToggleChip($"{title}##bnd_{bundleKey}", selected, compact: false))
        {
            var nextSelected = !selected;
            onToggleSelected(nextSelected);
            if (nextSelected)
            {
                this.collapsedBundleKeys.Remove(foldKey);
                isCollapsed = false;
            }

            selected = nextSelected;
            changed = true;
            shouldSave = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(tooltip);
        }

        if (selected)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            ImGui.AlignTextToFramePadding();
            var arrowSize = ImGui.GetFrameHeight();
            var statusMaxWidth = MathF.Max(UiTheme.Scaled(60f), innerRight - ImGui.GetCursorScreenPos().X - arrowSize - UiTheme.Scaled(8f));
            var statusColor = isCollapsed ? UiFormat.ColorAccent : UiFormat.ColorMuted;
            var statusText = TruncateTextToWidth(selectedStatus, statusMaxWidth);
            UiFormat.DrawColoredText(statusColor, statusText);
            if (statusText != selectedStatus && ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(selectedStatus);
            }

            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var cur = ImGui.GetCursorScreenPos();
            var arrowX = innerRight - arrowSize;
            if (arrowX > cur.X)
            {
                ImGui.SetCursorScreenPos(new Vector2(arrowX, cur.Y));
            }

            if (ImGui.ArrowButton($"##bCol_{bundleKey}", isCollapsed ? ImGuiDir.Right : ImGuiDir.Down))
            {
                if (isCollapsed)
                {
                    this.collapsedBundleKeys.Remove(foldKey);
                }
                else
                {
                    this.collapsedBundleKeys.Add(foldKey);
                }

                isCollapsed = !isCollapsed;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(isCollapsed ? $"展开「{title}」" : $"收起「{title}」，保留选择");
            }
        }

        if (selected && !isCollapsed)
        {
            ImGui.Spacing();
            var (bodyChanged, bodySave) = drawBody(innerWidth);
            changed |= bodyChanged;
            shouldSave |= bodySave;
        }

        ImGui.EndGroup();

        var boxMax = new Vector2(boxMin.X + boxWidth, ImGui.GetItemRectMax().Y + padY);
        var theme = UiTheme.Current;
        var radius = UiTheme.Scaled(5f);
        draw.ChannelsSetCurrent(2);
        var fillAlpha = selected ? (theme.IsLight ? 0.62f : 0.52f) : (theme.IsLight ? 0.30f : 0.28f);
        draw.AddRectFilled(boxMin, boxMax, UiTheme.RgbU32(theme.Panel, fillAlpha), radius);
        var borderColor = selected
            ? ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGold with { W = 0.55f })
            : UiTheme.RgbU32(theme.Edge, 0.45f);
        draw.AddRect(boxMin, boxMax, borderColor, radius);
        draw.ChannelsSetCurrent(4);

        ImGui.SetCursorScreenPos(new Vector2(boxMin.X, boxMax.Y));
        ImGui.Dummy(Vector2.Zero);
        return (changed, shouldSave);
    }

    private (bool Changed, bool ShouldSave) DrawSubGroupBox(
        string idSuffix,
        string title,
        string? subtitle,
        float boxWidth,
        bool canClear,
        Action? onSelectAll,
        Action? onClear,
        Func<float, (bool Changed, bool ShouldSave)> drawBody,
        string? defaultCollapsedExpandKey = null)
    {
        var changed = false;
        var shouldSave = false;
        var padX = UiTheme.Scaled(8f);
        var padY = UiTheme.Scaled(5f);
        var boxMin = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var innerRight = boxMin.X + boxWidth - padX;
        var isSubCollapsed = !string.IsNullOrEmpty(defaultCollapsedExpandKey)
            && !this.expandedSubBoxKeys.Contains(defaultCollapsedExpandKey);

        ImGui.SetCursorScreenPos(new Vector2(boxMin.X + padX, boxMin.Y + padY));
        ImGui.BeginGroup();

        // 标题行：左侧小类标题与计数，右侧对齐 [全选] [清空]（可选附带折叠箭头）
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, title);
        if (!string.IsNullOrEmpty(subtitle))
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, subtitle);
        }

        var btnPadX = ImGui.GetStyle().FramePadding.X * 2f;
        var gap = UiTheme.Scaled(4f);
        var trailingWidth = 0f;
        if (onSelectAll is not null)
        {
            trailingWidth += ImGui.CalcTextSize("全选").X + btnPadX;
        }

        if (onClear is not null)
        {
            if (trailingWidth > 0f)
            {
                trailingWidth += gap;
            }

            trailingWidth += ImGui.CalcTextSize("清空").X + btnPadX;
        }

        var compactArrowSize = ImGui.GetTextLineHeight();
        if (!string.IsNullOrEmpty(defaultCollapsedExpandKey))
        {
            if (trailingWidth > 0f)
            {
                trailingWidth += gap;
            }

            trailingWidth += compactArrowSize;
        }

        if (trailingWidth > 0f)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            var cur = ImGui.GetCursorScreenPos();
            var rightStart = innerRight - trailingWidth;
            if (rightStart > cur.X)
            {
                ImGui.SetCursorScreenPos(new Vector2(rightStart, cur.Y));
            }

            var hasPrev = false;
            if (onSelectAll is not null)
            {
                if (ImGui.SmallButton($"全选##all_{idSuffix}"))
                {
                    onSelectAll();
                    changed = true;
                    shouldSave = true;
                }

                hasPrev = true;
            }

            if (onClear is not null)
            {
                if (hasPrev)
                {
                    ImGui.SameLine(0f, gap);
                }

                ImGui.BeginDisabled(!canClear);
                if (ImGui.SmallButton($"清空##clr_{idSuffix}"))
                {
                    onClear();
                    changed = true;
                    shouldSave = true;
                }

                ImGui.EndDisabled();
                hasPrev = true;
            }

            if (!string.IsNullOrEmpty(defaultCollapsedExpandKey))
            {
                if (hasPrev)
                {
                    ImGui.SameLine(0f, gap);
                }

                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0f));
                var arrowClicked = ImGui.ArrowButton($"##subCol_{idSuffix}", isSubCollapsed ? ImGuiDir.Right : ImGuiDir.Down);
                ImGui.PopStyleVar();
                if (arrowClicked)
                {
                    if (isSubCollapsed)
                    {
                        this.expandedSubBoxKeys.Add(defaultCollapsedExpandKey);
                    }
                    else
                    {
                        this.expandedSubBoxKeys.Remove(defaultCollapsedExpandKey);
                    }

                    isSubCollapsed = !isSubCollapsed;
                }

                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(isSubCollapsed ? $"展开「{title}」" : $"收起「{title}」");
                }
            }
        }

        if (!isSubCollapsed)
        {
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(2f)));
            var (bodyChanged, bodySave) = drawBody(innerRight);
            changed |= bodyChanged;
            shouldSave |= bodySave;
        }

        ImGui.EndGroup();

        var boxMax = new Vector2(boxMin.X + boxWidth, ImGui.GetItemRectMax().Y + padY);
        var theme = UiTheme.Current;
        var radius = UiTheme.Scaled(4f);
        draw.ChannelsSetCurrent(3);
        draw.AddRectFilled(boxMin, boxMax, UiTheme.RgbU32(theme.Base, theme.IsLight ? 0.50f : 0.44f), radius);
        draw.AddRect(boxMin, boxMax, UiTheme.RgbU32(theme.Edge, 0.42f), radius);
        draw.ChannelsSetCurrent(4);

        ImGui.SetCursorScreenPos(new Vector2(boxMin.X, boxMax.Y));
        ImGui.Dummy(Vector2.Zero);
        return (changed, shouldSave);
    }

    private (bool Changed, bool ShouldSave) DrawUniversalFilterSection(RetainerOrganizationRule rule, float rowRightEdge)
    {
        var changed = false;
        var shouldSave = false;
        var gap = UiTheme.Scaled(10f);

        // 第 1 行：名称关键词 + 物品等级区间（窄窗自动换行）
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "名称关键词：");
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        var nameKw = rule.NameKeywords;
        ImGui.SetNextItemWidth(UiTheme.Scaled(200f));
        if (ImGui.InputTextWithHint("##rNameKw"u8, "用逗号或空格分隔"u8, ref nameKw, 128))
        {
            rule.NameKeywords = nameKw;
            changed = true;
        }

        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            shouldSave = true;
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("输入「拟饵 强心剂」可匹配名称中含「拟饵」或「强心剂」的物品。");
        }

        var ilvlGroupWidth = ImGui.CalcTextSize("物品等级：").X + UiTheme.Scaled(240f);
        if (!InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, ilvlGroupWidth, rowRightEdge, isFirstInRow: false, gap))
        {
            ImGui.SameLine(0f, gap);
        }

        var (ilvlChanged, ilvlSave) = this.DrawItemLevelRange(rule);
        changed |= ilvlChanged;
        shouldSave |= ilvlSave;

        // 兼容老规则遗留的白名单限定标记，提供一键清理入口
        if (rule.RequireWhitelisted || !string.IsNullOrWhiteSpace(rule.WhitelistNoteKeyword))
        {
            ImGui.AlignTextToFramePadding();
            var legacyDesc = rule.RequireWhitelisted && !string.IsNullOrWhiteSpace(rule.WhitelistNoteKeyword)
                ? $"仅限白名单中备注含「{rule.WhitelistNoteKeyword.Trim()}」的物品"
                : rule.RequireWhitelisted
                    ? "仅限白名单物品"
                    : $"仅限备注含「{rule.WhitelistNoteKeyword.Trim()}」的物品";
            UiFormat.DrawColoredText(UiFormat.ColorWarning, legacyDesc);
            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            if (ImGui.SmallButton("移除此条件##rClrLegacyWl"u8))
            {
                rule.RequireWhitelisted = false;
                rule.WhitelistNoteKeyword = string.Empty;
                changed = true;
                shouldSave = true;
            }
        }

        return (changed, shouldSave);
    }

    private bool DrawPinnedItemsSection(string charKey, RetainerOrganizationRule rule, float rowRightEdge)
    {
        var changed = false;

        if (ImGui.SmallButton("+ 选择物品##rPickItems"u8))
        {
            this.OpenRuleItemPicker(charKey, rule.RuleId);
        }

        if (rule.TargetItemIds.Count > 0)
        {
            ImGui.SameLine(0f, UiTheme.Scaled(6f));
            if (ImGui.SmallButton("清空##rClearItems"u8))
            {
                rule.TargetItemIds.Clear();
                changed = true;
            }

            ImGui.SameLine(0f, UiTheme.Scaled(8f));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, $"已指定 {rule.TargetItemIds.Count} 种物品");
        }
        else
        {
            return false;
        }

        var chipGap = UiTheme.Scaled(6f);
        var padX = ImGui.GetStyle().FramePadding.X * 2f;
        uint removeItemId = 0u;

        for (var idx = 0; idx < rule.TargetItemIds.Count; idx++)
        {
            var itemId = rule.TargetItemIds[idx];
            var meta = this.plugin.Inventory.GetItemMetadata(itemId);
            var itemName = UiFormat.ResolveItemDisplayName(itemId, meta.Name);
            var chipLabel = $"{itemName} ×##pin_{itemId}";
            var estWidth = UiTheme.Scaled(18f) + ImGui.CalcTextSize($"{itemName} ×").X + padX;
            if (idx > 0 && !InventoryUiHelpers.ShouldWrapFlowItem(ImGui.GetItemRectMax().X, estWidth, rowRightEdge, isFirstInRow: false, chipGap))
            {
                ImGui.SameLine(0f, chipGap);
            }

            ImGui.PushID((int)itemId);
            UiFormat.DrawGameIcon(this.plugin.TextureProvider, meta.IconId, false, 16f);
            ImGui.SameLine(0f, UiTheme.Scaled(3f));
            if (ImGui.SmallButton(chipLabel))
            {
                removeItemId = itemId;
            }

            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip($"点击取消指定「{itemName}」。");
            }

            ImGui.PopID();
        }

        if (removeItemId != 0u)
        {
            rule.TargetItemIds.Remove(removeItemId);
            changed = true;
        }

        return changed;
    }

    private static void ToggleCategoryGroup(RetainerOrganizationRule rule, MaterialCategoryGroup cat, bool currentlyActive)
    {
        if (currentlyActive)
        {
            rule.MaterialCategories.Remove(cat);
        }
        else if (!rule.MaterialCategories.Contains(cat))
        {
            rule.MaterialCategories.Add(cat);
        }
    }

    private (bool Changed, bool ShouldSave) DrawItemLevelRange(RetainerOrganizationRule rule)
    {
        if (!this.itemLevelDrafts.TryGetValue(rule.RuleId, out var draft)
            || draft.SyncedMin != rule.MinItemLevel
            || draft.SyncedMax != rule.MaxItemLevel)
        {
            draft = (
                rule.MinItemLevel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                rule.MaxItemLevel?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                rule.MinItemLevel,
                rule.MaxItemLevel);
        }

        var minText = draft.MinText;
        var maxText = draft.MaxText;

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "物品等级：");
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("包含上下限。留空的一侧不限等级。");
        }

        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(72f));
        ImGui.InputTextWithHint("##rMinIlvl"u8, "下限"u8, ref minText, 16, ImGuiInputTextFlags.CharsDecimal);
        var minCommitted = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.TextUnformatted("~"u8);
        ImGui.SameLine(0f, UiTheme.Scaled(4f));
        ImGui.SetNextItemWidth(UiTheme.Scaled(72f));
        ImGui.InputTextWithHint("##rMaxIlvl"u8, "上限"u8, ref maxText, 16, ImGuiInputTextFlags.CharsDecimal);
        var maxCommitted = ImGui.IsItemDeactivatedAfterEdit();
        ImGui.SameLine(0f, UiTheme.Scaled(6f));

        var cleared = ImGui.SmallButton("清空##rIlvlClear"u8);
        if (cleared)
        {
            minText = string.Empty;
            maxText = string.Empty;
        }

        var validMin = TryParseOptionalNonNegativeInt(minText, out var parsedMin);
        var validMax = TryParseOptionalNonNegativeInt(maxText, out var parsedMax);
        var inverted = validMin && validMax && parsedMin.HasValue && parsedMax.HasValue && parsedMin.Value > parsedMax.Value;

        if (!validMin || !validMax || inverted)
        {
            this.itemLevelDrafts[rule.RuleId] = (minText, maxText, draft.SyncedMin, draft.SyncedMax);
            UiFormat.DrawColoredText(UiFormat.ColorWarning, !validMin || !validMax
                ? "物品等级请输入非负整数，留空表示不限。" : "物品等级下限不能超过上限。");
            return (false, false);
        }

        this.itemLevelDrafts[rule.RuleId] = (minText, maxText, parsedMin, parsedMax);
        var changed = parsedMin != rule.MinItemLevel || parsedMax != rule.MaxItemLevel;
        if (changed)
        {
            rule.MinItemLevel = parsedMin;
            rule.MaxItemLevel = parsedMax;
        }

        return (changed, cleared || minCommitted || maxCommitted);
    }

    private static bool TryParseOptionalNonNegativeInt(string text, out int? value)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            value = null;
            return true;
        }

        if (int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private string ResolveUiCategoryLabel(uint uiCategoryId)
    {
        var liveName = this.plugin.Knowledge.GetUiCategoryName(uiCategoryId);
        return string.IsNullOrWhiteSpace(liveName)
            ? ItemCategoryTaxonomy.GetDefaultUiCategoryName(uiCategoryId)
            : liveName;
    }

    private static string TruncateTextToWidth(string text, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || ImGui.CalcTextSize(text).X <= maxWidth)
        {
            return text;
        }

        var len = text.Length;
        while (len > 1 && ImGui.CalcTextSize($"{text[..len]}…").X > maxWidth)
        {
            len--;
        }

        return $"{text[..len]}…";
    }

    private static bool DrawToggleChip(string label, bool active, bool compact = true)
    {
        if (active)
        {
            UiFormat.PushGoldButtonStyle();
        }
        else
        {
            var palette = UiTheme.Current;
            ImGui.PushStyleColor(ImGuiCol.Button, UiTheme.RgbU32(palette.Field));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, UiTheme.RgbU32(palette.Edge));
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, UiTheme.RgbU32(palette.Active));
        }

        var clicked = compact ? ImGui.SmallButton(label) : ImGui.Button(label);
        if (active)
        {
            UiFormat.PopButtonStyle();
        }
        else
        {
            ImGui.PopStyleColor(3);
        }

        return clicked;
    }
}
