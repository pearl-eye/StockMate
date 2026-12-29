using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private void DrawSelectedCharacterDetailSection(bool blocked, string blockReason)
    {
        var detail = this.cachedDetail;
        var cardHeight = MathF.Max(UiTheme.Scaled(180f), ImGui.GetContentRegionAvail().Y);
        if (!UiFormat.BeginCardPanel("##StockMateSelectedCharDetail", new Vector2(0f, cardHeight)))
        {
            UiFormat.EndCardPanel();
            return;
        }

        if (detail is null)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "请在上方选择一个角色以查看库存缓存详情。");
            UiFormat.EndCardPanel();
            return;
        }

        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, $"「{detail.Summary.FullDisplayName}」库存缓存详情");
        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        UiFormat.DrawStatusPill(
            detail.Summary.IsCurrentCharacter ? "当前登录角色" : "历史角色记录",
            detail.Summary.IsCurrentCharacter ? UiFormat.ColorSuccess : UiFormat.ColorMuted);

        if (!detail.Summary.IsCurrentCharacter)
        {
            UiFormat.DrawColoredTextWrapped(
                UiFormat.ColorMuted,
                "当前仅查看已保存的历史数据，不会切换插件正在使用的角色库存快照，也不会影响分仓、备料或其他功能。");
        }
        else if (!string.IsNullOrEmpty(detail.LiveStatusHint))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, detail.LiveStatusHint);
        }

        ImGui.Spacing();
        this.DrawContainerOverviewTable(detail, blocked, blockReason);

        if (!string.IsNullOrEmpty(detail.PremiumSaddleBag.StatusNote))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorMuted, detail.PremiumSaddleBag.StatusNote);
        }

        if (detail.Achievements.HasCachedData || detail.UnlockedItems.HasCachedData)
        {
            UiFormat.DrawColoredText(
                UiFormat.ColorMuted,
                $"其他缓存记录：成就完成 {detail.Achievements.RecordCount:N0} 项 · 已解锁非入柜道具 {detail.UnlockedItems.RecordCount:N0} 项");
        }

        ImGui.Spacing();
        this.DrawRetainerDetailsTable(detail, blocked, blockReason);

        UiFormat.EndCardPanel();
    }

    private void DrawContainerOverviewTable(CachedCharacterDetailModel detail, bool blocked, string blockReason)
    {
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, "角色容器与收藏记录");
        const ImGuiTableFlags flags = ImGuiTableFlags.BordersOuter
            | ImGuiTableFlags.BordersInnerV
            | ImGuiTableFlags.PadOuterX
            | ImGuiTableFlags.RowBg
            | ImGuiTableFlags.SizingFixedFit;

        if (!ImGui.BeginTable("StockMateCharContainersTable"u8, 5, flags))
        {
            return;
        }

        ImGui.TableSetupColumn("容器 / 记录"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(132f));
        ImGui.TableSetupColumn("状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(168f));
        ImGui.TableSetupColumn("已记录数量"u8, ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("最后扫描时间"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(128f));
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(112f));
        ImGui.TableHeadersRow();

        this.DrawSectionRow(detail, detail.PlayerBag, isPremiumSaddleBag: false, blocked, blockReason);
        this.DrawSectionRow(detail, detail.SaddleBag, isPremiumSaddleBag: false, blocked, blockReason);
        this.DrawSectionRow(detail, detail.PremiumSaddleBag, isPremiumSaddleBag: true, blocked, blockReason);
        this.DrawSectionRow(detail, detail.ArmoryAndEquipped, isPremiumSaddleBag: false, blocked, blockReason);
        this.DrawSectionRow(detail, detail.Armoire, isPremiumSaddleBag: false, blocked, blockReason);
        this.DrawSectionRow(detail, detail.GlamourDresser, isPremiumSaddleBag: false, blocked, blockReason);

        ImGui.EndTable();
    }

    private void DrawSectionRow(
        CachedCharacterDetailModel detail,
        CachedSectionSummary section,
        bool isPremiumSaddleBag,
        bool blocked,
        string blockReason)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(section.Title);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(GetStatusColor(section.Status), section.StatusLabel);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(section.RecordSummary);

        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(FormatFriendlyLocalTime(section.LastScannedAtUtc));
        if (ImGui.IsItemHovered() && section.LastScannedAtUtc is { } scanUtc && scanUtc != default)
        {
            ImGui.SetTooltip($"最后扫描时间：{UiFormat.FormatLocalTime(scanUtc)}");
        }

        ImGui.TableNextColumn();
        if (isPremiumSaddleBag && section.CanClear)
        {
            ImGui.BeginDisabled(blocked);
            UiFormat.PushDangerButtonStyle();
            if (ImGui.SmallButton("清除历史记录##clearPremiumSaddle"u8))
            {
                this.RequestDeleteConfirmation(new PendingCacheDeleteRequest(
                    PendingCacheDeleteKind.PremiumSaddleBag,
                    detail.Summary.CharacterKey,
                    detail.Summary.FullDisplayName,
                    RetainerKey: null,
                    RetainerDisplayName: null,
                    RetainerCount: 0,
                    section.RecordCount,
                    section.UniqueItemCount,
                    EquippedCount: 0,
                    section.LastScannedAtUtc));
            }

            UiFormat.PopButtonStyle();
            ImGui.EndDisabled();
            if (blocked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !string.IsNullOrEmpty(blockReason))
            {
                ImGui.SetTooltip(blockReason);
            }
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "—");
        }
    }

    private void DrawRetainerDetailsTable(CachedCharacterDetailModel detail, bool blocked, string blockReason)
    {
        UiFormat.DrawColoredText(UiFormat.ColorTextSoft, $"雇员缓存（共 {detail.Retainers.Count} 名）");
        if (detail.Retainers.Count == 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "该角色暂无已缓存的雇员仓库或装备记录。");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.BordersOuter
            | ImGuiTableFlags.BordersInnerV
            | ImGuiTableFlags.PadOuterX
            | ImGuiTableFlags.RowBg
            | ImGuiTableFlags.SizingFixedFit;

        if (!ImGui.BeginTable("StockMateCharRetainersTable"u8, 6, flags))
        {
            return;
        }

        ImGui.TableSetupColumn("雇员名称"u8, ImGuiTableColumnFlags.WidthStretch, 1.3f);
        ImGui.TableSetupColumn("仓库记录"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(168f));
        ImGui.TableSetupColumn("装备记录"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(76f));
        ImGui.TableSetupColumn("最后扫描时间"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(124f));
        ImGui.TableSetupColumn("状态"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(146f));
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(92f));
        ImGui.TableHeadersRow();

        for (var i = 0; i < detail.Retainers.Count; i++)
        {
            var retainer = detail.Retainers[i];
            ImGui.TableNextRow();
            ImGui.PushID(retainer.RetainerKey);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(retainer.FullDisplayName);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(retainer.FullDisplayName);
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (retainer.IsEquipmentOnly)
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "无仓库页记录");
            }
            else
            {
                ImGui.TextUnformatted($"{retainer.CachedPageCount}/7 页 · {retainer.WarehouseStackCount:N0} 格（{retainer.WarehouseUniqueItemCount:N0} 种）");
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            if (retainer.EquippedItemCount > 0)
            {
                ImGui.TextUnformatted($"{retainer.EquippedItemCount:N0} 件");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "0 件");
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FormatFriendlyLocalTime(retainer.LastScannedAtUtc));
            if (ImGui.IsItemHovered() && retainer.LastScannedAtUtc is { } scanUtc && scanUtc != default)
            {
                ImGui.SetTooltip($"最后扫描时间：{UiFormat.FormatLocalTime(scanUtc)}");
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(GetStatusColor(retainer.Status), retainer.StatusLabel);
            if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(retainer.ActionHint))
            {
                ImGui.SetTooltip(retainer.ActionHint);
            }

            ImGui.TableNextColumn();
            if (retainer.CanDelete)
            {
                ImGui.BeginDisabled(blocked);
                UiFormat.PushDangerButtonStyle();
                if (ImGui.SmallButton("删除记录##deleteRetainer"u8))
                {
                    this.RequestDeleteConfirmation(new PendingCacheDeleteRequest(
                        PendingCacheDeleteKind.Retainer,
                        detail.Summary.CharacterKey,
                        detail.Summary.FullDisplayName,
                        retainer.RetainerKey,
                        retainer.FullDisplayName,
                        RetainerCount: 1,
                        retainer.WarehouseStackCount,
                        retainer.WarehouseUniqueItemCount,
                        retainer.EquippedItemCount,
                        retainer.LastScannedAtUtc));
                }

                UiFormat.PopButtonStyle();
                ImGui.EndDisabled();
                if (blocked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !string.IsNullOrEmpty(blockReason))
                {
                    ImGui.SetTooltip(blockReason);
                }
            }
            else
            {
                ImGui.AlignTextToFramePadding();
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "保留中");
                if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(retainer.ActionHint))
                {
                    ImGui.SetTooltip(retainer.ActionHint);
                }
            }

            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void RequestDeleteConfirmation(PendingCacheDeleteRequest request)
    {
        this.confirmationSession = (this.plugin.Inventory.ActiveCharacterKey, this.plugin.Inventory.SessionStartedAtUtc);
        this.pendingDelete = request;
        this.requestOpenConfirmModal = true;
        this.confirmModalOpen = true;
    }

    private void DrawCacheDeleteConfirmModal(InventoryCacheManagementService service)
    {
        if (this.requestOpenConfirmModal)
        {
            ImGui.OpenPopup(CacheConfirmPopupId);
            this.requestOpenConfirmModal = false;
        }

        if (!this.confirmModalOpen || this.pendingDelete is null)
        {
            return;
        }

        ImGui.SetNextWindowSizeConstraints(
            new Vector2(UiTheme.Scaled(460f), 0f),
            new Vector2(UiTheme.Scaled(580f), float.MaxValue));

        var open = this.confirmModalOpen;
        if (!ImGui.BeginPopupModal(CacheConfirmPopupId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            this.confirmModalOpen = false;
            this.pendingDelete = null;
            return;
        }

        if (!open)
        {
            this.confirmModalOpen = false;
            this.pendingDelete = null;
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var req = this.pendingDelete;
        var title = req.Kind switch
        {
            PendingCacheDeleteKind.Character => "确认删除历史角色库存缓存",
            PendingCacheDeleteKind.Retainer => "确认删除雇员库存缓存",
            _ => "确认清除高级陆行鸟鞍囊历史缓存",
        };
        UiFormat.DrawColoredText(UiFormat.ColorDanger, title);
        ImGui.Separator();

        switch (req.Kind)
        {
            case PendingCacheDeleteKind.Character:
                ImGui.TextWrapped($"目标角色：{req.CharacterDisplayName}");
                ImGui.TextWrapped($"已缓存雇员：{req.RetainerCount} 名");
                ImGui.TextWrapped($"已缓存物品：{req.StackCount:N0} 格（{req.UniqueItemCount:N0} 种）");
                ImGui.TextWrapped($"最后更新：{UiFormat.FormatLocalTime(req.LastUpdatedAtUtc ?? default)}");
                break;

            case PendingCacheDeleteKind.Retainer:
                ImGui.TextWrapped($"所属角色：{req.CharacterDisplayName}");
                ImGui.TextWrapped($"目标雇员：{req.RetainerDisplayName}");
                ImGui.TextWrapped($"将同时删除该雇员的仓库记录（{req.StackCount:N0} 格）与装备记录（{req.EquippedCount:N0} 件）。");
                ImGui.TextWrapped($"最后扫描：{UiFormat.FormatLocalTime(req.LastUpdatedAtUtc ?? default)}");
                break;

            case PendingCacheDeleteKind.PremiumSaddleBag:
                ImGui.TextWrapped($"所属角色：{req.CharacterDisplayName}");
                ImGui.TextWrapped($"已缓存物品：{req.StackCount:N0} 格（{req.UniqueItemCount:N0} 种）");
                ImGui.TextWrapped($"最后扫描：{UiFormat.FormatLocalTime(req.LastUpdatedAtUtc ?? default)}");
                break;
        }

        ImGui.Spacing();
        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorTextSoft,
            "此操作仅删除 StockMate 本地库存记录，不会影响游戏内物品、游戏角色、白名单、分仓规则、备注或市场价格缓存。");
        UiFormat.DrawColoredTextWrapped(
            UiFormat.ColorMuted,
            "删除后若需再次查看对应库存，需在游戏中重新登录角色并扫描库存。");

        // 每次绘制都实时复核目标身份与自动任务状态，防止确认期间切换角色或权限变化导致误删。
        string? dynamicBlockReason = null;
        if (service.IsOperationBlocked(out var serviceBlock))
        {
            dynamicBlockReason = serviceBlock;
        }
        else if (this.confirmationSession != (service.ActiveCharacterKey, this.plugin.Inventory.SessionStartedAtUtc))
        {
            dynamicBlockReason = "登录状态已变化，请取消后重新选择要删除的记录。";
        }
        else if (req.Kind == PendingCacheDeleteKind.Character
            && string.Equals(service.ActiveCharacterKey, req.CharacterKey, StringComparison.Ordinal))
        {
            dynamicBlockReason = "该角色已成为当前登录角色，不能删除其完整库存缓存。";
        }
        else if (req.Kind == PendingCacheDeleteKind.Retainer
            && string.Equals(this.cachedDetail?.Summary.CharacterKey, req.CharacterKey, StringComparison.Ordinal))
        {
            CachedRetainerDetail? matchedRetainer = null;
            for (var i = 0; i < this.cachedDetail!.Retainers.Count; i++)
            {
                if (string.Equals(this.cachedDetail.Retainers[i].RetainerKey, req.RetainerKey, StringComparison.Ordinal))
                {
                    matchedRetainer = this.cachedDetail.Retainers[i];
                    break;
                }
            }

            if (matchedRetainer is null)
            {
                dynamicBlockReason = "目标雇员记录已不存在，请重新核对。";
            }
            else if (!matchedRetainer.CanDelete)
            {
                dynamicBlockReason = matchedRetainer.ActionHint ?? "目标雇员当前不可删除，请重新核对。";
            }
        }
        else if (req.Kind == PendingCacheDeleteKind.PremiumSaddleBag
            && string.Equals(this.cachedDetail?.Summary.CharacterKey, req.CharacterKey, StringComparison.Ordinal)
            && !this.cachedDetail!.PremiumSaddleBag.CanClear)
        {
            dynamicBlockReason = "高级陆行鸟鞍囊状态已变化，暂无法清除。";
        }

        if (!string.IsNullOrEmpty(dynamicBlockReason))
        {
            ImGui.Spacing();
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorDanger, dynamicBlockReason);
        }

        ImGui.Spacing();
        ImGui.Separator();

        var canConfirm = string.IsNullOrEmpty(dynamicBlockReason);
        ImGui.BeginDisabled(!canConfirm);
        UiFormat.PushDangerButtonStyle();
        if (ImGui.Button("确认删除###ConfirmCacheDelete"u8, new Vector2(UiTheme.Scaled(132f), 0f)) && canConfirm)
        {
            var result = req.Kind switch
            {
                PendingCacheDeleteKind.Character => service.TryDeleteHistoricalCharacter(req.CharacterKey),
                PendingCacheDeleteKind.Retainer => service.TryDeleteRetainerCache(req.CharacterKey, req.RetainerKey ?? string.Empty),
                _ => service.TryClearUnavailablePremiumSaddleBag(req.CharacterKey),
            };

            this.cacheFeedbackMessage = result.Message;
            this.cacheFeedbackIsError = !result.Succeeded;
            this.forceRefreshCacheView = true;
            this.confirmModalOpen = false;
            this.pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.PopButtonStyle();
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("取消###CancelCacheDelete"u8, new Vector2(UiTheme.Scaled(112f), 0f)))
        {
            this.confirmModalOpen = false;
            this.pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        ImGui.EndPopup();
    }
}
