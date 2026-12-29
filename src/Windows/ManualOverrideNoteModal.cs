using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Rules;

namespace StockMate.Windows;

/// <summary>
/// 编辑单个物品的个人永久保护、人工判定覆盖与个人备注的轻量弹窗。
/// </summary>
internal sealed class ManualOverrideNoteModal
{
    private const string PopupId = "白名单与手动标记###StockMateManualOverrideModal";
    private static Vector2 ButtonSize => new(UiTheme.Scaled(116f), 0f);

    private readonly Plugin plugin;
    private bool requestOpen;
    private bool isOpen;
    private uint itemId;
    private uint iconId;
    private string itemName = string.Empty;
    private bool editProtected;
    private HashSet<string> editGroupIds = new(StringComparer.Ordinal);
    private ManualVerdictOverride editVerdict = ManualVerdictOverride.None;
    private string editNote = string.Empty;

    public ManualOverrideNoteModal(Plugin plugin)
    {
        this.plugin = plugin;
    }

    public void Open(uint targetItemId, uint targetIconId, string displayName)
    {
        var current = this.plugin.ManualOverrides.Get(targetItemId);
        this.itemId = targetItemId;
        this.iconId = targetIconId;
        this.itemName = displayName;
        this.editProtected = current?.IsProtected ?? false;
        this.editGroupIds = current is { IsProtected: true }
            ? new HashSet<string>(current.GroupIds, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        if (this.editProtected && this.editGroupIds.Count == 0)
        {
            this.editGroupIds.Add(BuiltInWhitelistGroups.DefaultGroupId);
        }

        this.editVerdict = current?.VerdictOverride ?? ManualVerdictOverride.None;
        this.editNote = current?.Note ?? string.Empty;
        this.requestOpen = true;
        this.isOpen = true;
    }

    public void Draw()
    {
        if (this.requestOpen)
        {
            ImGui.OpenPopup(PopupId);
            this.requestOpen = false;
        }

        if (!ImGui.BeginPopupModal(PopupId, ref this.isOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            return;
        }

        UiFormat.DrawGameIcon(this.plugin.TextureProvider, this.iconId, false, 24f);
        UiFormat.TryCopyItemNameOnClick(this.itemName);
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"{this.itemName}（ID：{this.itemId}）");
        UiFormat.TryCopyItemNameOnClick(this.itemName);
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.Checkbox("加入白名单（禁止在库存页进行 npc商店售卖或丢弃）##modalProt"u8, ref this.editProtected))
        {
            if (this.editProtected)
            {
                if (this.editGroupIds.Count == 0)
                {
                    this.editGroupIds.Add(BuiltInWhitelistGroups.DefaultGroupId);
                }

                if (this.editVerdict == ManualVerdictOverride.ForceLowDifficulty)
                {
                    this.editVerdict = ManualVerdictOverride.None;
                }
            }
            else
            {
                this.editGroupIds.Clear();
            }
        }

        if (this.editProtected)
        {
            ImGui.Indent(UiTheme.Scaled(16f));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "所属分组（可多选，全部取消将解除白名单保护）");
            var groups = this.plugin.ManualOverrides.Groups;
            for (var i = 0; i < groups.Count; i++)
            {
                var grp = groups[i];
                var inGrp = this.editGroupIds.Contains(grp.GroupId);
                if (i > 0 && i % 2 != 0)
                {
                    ImGui.SameLine(0f, UiTheme.Scaled(14f));
                }

                if (ImGui.Checkbox($"{grp.Name}##modalGrp_{grp.GroupId}", ref inGrp))
                {
                    if (inGrp)
                    {
                        this.editGroupIds.Add(grp.GroupId);
                    }
                    else
                    {
                        this.editGroupIds.Remove(grp.GroupId);
                        if (this.editGroupIds.Count == 0)
                        {
                            this.editProtected = false;
                        }
                    }
                }
            }

            ImGui.Unindent(UiTheme.Scaled(16f));
        }

        ImGui.Spacing();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("整理建议：");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(UiTheme.Scaled(200f));
        if (ImGui.BeginCombo("##modalVerdict"u8, ManualOverrideEvaluator.GetOverrideDisplayName(this.editVerdict)))
        {
            if (ImGui.Selectable("沿用自动规则"u8, this.editVerdict == ManualVerdictOverride.None))
            {
                this.editVerdict = ManualVerdictOverride.None;
            }

            ImGui.BeginDisabled(this.editProtected);
            if (ImGui.Selectable("强制可精简"u8, this.editVerdict == ManualVerdictOverride.ForceLowDifficulty))
            {
                this.editVerdict = ManualVerdictOverride.ForceLowDifficulty;
            }

            if (this.editProtected && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            {
                ImGui.SetTooltip("取消勾选「加入白名单」后可选择此项。");
            }

            ImGui.EndDisabled();

            if (ImGui.Selectable("强制建议保留"u8, this.editVerdict == ManualVerdictOverride.ForceHighDifficulty))
            {
                this.editVerdict = ManualVerdictOverride.ForceHighDifficulty;
            }

            ImGui.EndCombo();
        }

        ImGui.Spacing();
        ImGui.TextUnformatted("个人备注（可选，最多 120 字）");
        ImGui.SetNextItemWidth(UiTheme.Scaled(380f));
        ImGui.InputTextWithHint("##modalNote"u8, "例如：留给零式开荒制作爆发药…"u8, ref this.editNote, 120);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (ImGui.Button("保存"u8, ButtonSize))
        {
            this.SaveAndClose();
        }

        ImGui.SameLine();
        if (ImGui.Button("删除本条记录"u8, ButtonSize))
        {
            if (this.plugin.ManualOverrides.Clear(this.itemId))
            {
                this.plugin.SaveConfiguration();
            }

            this.isOpen = false;
            ImGui.CloseCurrentPopup();
        }

        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip("立即将此物品移出所有分组，并清除手动标记和备注。");
        }

        ImGui.SameLine();
        if (ImGui.Button("取消"u8, ButtonSize))
        {
            this.isOpen = false;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        UiFormat.DrawCopyToastOverlay();
        ImGui.EndPopup();
    }

    private void SaveAndClose()
    {
        var store = this.plugin.ManualOverrides;
        var changed = false;

        if (!this.editProtected && this.editVerdict == ManualVerdictOverride.None && string.IsNullOrWhiteSpace(this.editNote))
        {
            changed = store.Clear(this.itemId);
        }
        else
        {
            changed |= store.SetItemGroups(this.itemId, this.editProtected ? this.editGroupIds : []);
            changed |= store.SetVerdictOverride(this.itemId, this.editVerdict);
            changed |= store.SetNote(this.itemId, this.editNote);
        }

        if (changed)
        {
            this.plugin.SaveConfiguration();
        }

        this.isOpen = false;
        ImGui.CloseCurrentPopup();
    }
}
