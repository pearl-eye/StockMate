using System;
using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using StockMate.Inventory;

namespace StockMate.Windows;

internal sealed partial class SettingsView
{
    private const string CacheModalPopupId = "库存缓存管理###StockMateInventoryCacheModal";
    private const string CacheConfirmPopupId = "确认删除缓存记录###StockMateCacheDeleteConfirm";

    private enum PendingCacheDeleteKind
    {
        Character = 0,
        Retainer = 1,
        PremiumSaddleBag = 2,
    }

    private sealed record PendingCacheDeleteRequest(
        PendingCacheDeleteKind Kind,
        string CharacterKey,
        string CharacterDisplayName,
        string? RetainerKey,
        string? RetainerDisplayName,
        int RetainerCount,
        int StackCount,
        int UniqueItemCount,
        int EquippedCount,
        DateTime? LastUpdatedAtUtc);

    private InventoryCacheManagementService? cacheManagement;
    private bool cacheModalDisposed;
    private bool requestOpenCacheModal;
    private bool cacheModalOpen;
    private bool requestOpenConfirmModal;
    private bool confirmModalOpen;
    private bool sortUpdatedDescending = true;
    private bool forceRefreshCacheView;

    private long cachedCatalogRevision = -1;
    private long cachedSnapshotRevision = -1;
    private int cachedLiveContextSignature;
    private bool? cachedSaddleUnlocked;
    private string? cachedActiveCharacterKey;
    private string? selectedCharacterKey;

    private CacheOverviewModel? cachedOverview;
    private CachedCharacterDetailModel? cachedDetail;
    private PendingCacheDeleteRequest? pendingDelete;
    private (string? Character, DateTime Session) confirmationSession;
    private string? cacheFeedbackMessage;
    private bool cacheFeedbackIsError;

    public void CloseModals(bool isDisposing = false)
    {
        if (isDisposing)
        {
            this.cacheModalDisposed = true;
        }

        this.requestOpenCacheModal = false;
        this.cacheModalOpen = false;
        this.requestOpenConfirmModal = false;
        this.confirmModalOpen = false;
        this.ReleaseCacheManagementViewState();
    }

    private InventoryCacheManagementService GetCacheManagementService() =>
        this.cacheManagement ??= this.plugin.Inventory.CreateCacheManagementService(
            () => this.plugin.IsAnyAutomationRunning,
            () => this.cacheModalDisposed);

    private void OpenCacheManagementModal()
    {
        if (this.cacheModalDisposed)
        {
            return;
        }

        this.requestOpenCacheModal = true;
        this.cacheModalOpen = true;
        this.forceRefreshCacheView = true;
        this.cacheFeedbackMessage = null;
        this.cacheFeedbackIsError = false;
        this.pendingDelete = null;
        this.selectedCharacterKey ??= this.plugin.Inventory.ActiveCharacterKey;
    }

    private void ReleaseCacheManagementViewState()
    {
        this.cachedOverview = null;
        this.cachedDetail = null;
        this.pendingDelete = null;
        this.cacheFeedbackMessage = null;
        this.cacheFeedbackIsError = false;
        this.cachedCatalogRevision = -1;
        this.cachedSnapshotRevision = -1;
        this.cachedLiveContextSignature = 0;
        this.cachedSaddleUnlocked = null;
        this.cachedActiveCharacterKey = null;
        this.forceRefreshCacheView = false;
    }

    private void DrawCacheManagementModal()
    {
        if (this.requestOpenCacheModal)
        {
            ImGui.OpenPopup(CacheModalPopupId);
            this.requestOpenCacheModal = false;
        }

        if (!this.cacheModalOpen)
        {
            if (this.cachedOverview is not null || this.cachedDetail is not null)
            {
                this.ReleaseCacheManagementViewState();
            }

            return;
        }

        ImGui.SetNextWindowSize(new Vector2(UiTheme.Scaled(900f), UiTheme.Scaled(600f)), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(
            new Vector2(UiTheme.Scaled(720f), UiTheme.Scaled(450f)),
            new Vector2(float.MaxValue, float.MaxValue));

        var open = this.cacheModalOpen;
        if (!ImGui.BeginPopupModal(CacheModalPopupId, ref open, ImGuiWindowFlags.NoCollapse))
        {
            this.cacheModalOpen = false;
            this.ReleaseCacheManagementViewState();
            return;
        }

        if (!open)
        {
            this.cacheModalOpen = false;
            this.ReleaseCacheManagementViewState();
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var service = this.GetCacheManagementService();
        this.RefreshCacheViewModelsIfNeeded(service);

        var overview = this.cachedOverview!;
        var blocked = service.IsOperationBlocked(out var blockReason);

        this.DrawCacheManagementHeader(overview, blocked, blockReason);
        ImGui.Spacing();
        this.DrawCharacterListSection(overview, blocked, blockReason);
        ImGui.Spacing();
        this.DrawSelectedCharacterDetailSection(blocked, blockReason);

        this.DrawCacheDeleteConfirmModal(service);

        UiFormat.DrawOrnateGoldWindowFrame(compact: true);
        ImGui.EndPopup();
    }

    private void RefreshCacheViewModelsIfNeeded(InventoryCacheManagementService service)
    {
        var inventory = this.plugin.Inventory;
        var catalogRev = service.CacheCatalogRevision;
        var snapRev = service.SnapshotRevision;
        var activeKey = service.ActiveCharacterKey;
        var liveSig = inventory.IsCurrentCharacterReady
            ? InventoryScanService.ComputeLiveContextSignature(inventory.GetLiveContext())
            : 0;
        var saddleUnlocked = inventory.IsCurrentCharacterReady
            ? Automation.LocalInventoryRuntime.IsSaddleBagUnlocked()
            : null;

        var overviewNeedsRebuild = this.forceRefreshCacheView
            || this.cachedOverview is null
            || this.cachedOverview.HasUnsavedChanges != inventory.HasUnsavedChanges
            || this.cachedCatalogRevision != catalogRev
            || this.cachedSnapshotRevision != snapRev
            || this.cachedLiveContextSignature != liveSig
            || this.cachedSaddleUnlocked != saddleUnlocked
            || !string.Equals(this.cachedActiveCharacterKey, activeKey, StringComparison.Ordinal);

        if (overviewNeedsRebuild)
        {
            this.cachedOverview = service.BuildOverview(this.sortUpdatedDescending);
            this.cachedCatalogRevision = catalogRev;
            this.cachedSnapshotRevision = snapRev;
            this.cachedLiveContextSignature = liveSig;
            this.cachedSaddleUnlocked = saddleUnlocked;
            this.cachedActiveCharacterKey = activeKey;
            this.forceRefreshCacheView = false;

            this.EnsureValidSelectedCharacter(this.cachedOverview);
            this.cachedDetail = string.IsNullOrEmpty(this.selectedCharacterKey)
                ? null
                : service.BuildCharacterDetail(this.selectedCharacterKey);
            return;
        }

        if (!string.IsNullOrEmpty(this.selectedCharacterKey)
            && !string.Equals(this.cachedDetail?.Summary.CharacterKey, this.selectedCharacterKey, StringComparison.Ordinal))
        {
            this.cachedDetail = service.BuildCharacterDetail(this.selectedCharacterKey);
        }
    }

    private void EnsureValidSelectedCharacter(CacheOverviewModel overview)
    {
        if (overview.Characters.Count == 0)
        {
            this.selectedCharacterKey = null;
            return;
        }

        if (!string.IsNullOrEmpty(this.selectedCharacterKey))
        {
            for (var i = 0; i < overview.Characters.Count; i++)
            {
                if (string.Equals(overview.Characters[i].CharacterKey, this.selectedCharacterKey, StringComparison.Ordinal))
                {
                    return;
                }
            }
        }

        this.selectedCharacterKey = overview.Characters[0].CharacterKey;
    }

    private void DrawCacheManagementHeader(CacheOverviewModel overview, bool blocked, string blockReason)
    {
        UiFormat.DrawColoredText(UiFormat.ColorGold, "库存缓存管理");
        ImGui.SameLine();
        UiFormat.DrawStatusPill($"已保存角色 {overview.CharacterCount} 个", UiFormat.ColorAccent);
        ImGui.SameLine();
        UiFormat.DrawStatusPill($"缓存大小 {FormatByteSize(overview.CacheFileSizeBytes)}", UiFormat.ColorTextSoft);
        if (overview.HasUnsavedChanges)
        {
            ImGui.SameLine();
            UiFormat.DrawStatusPill("有待保存变更", UiFormat.ColorWarning);
        }

        var refreshWidth = ImGui.CalcTextSize("刷新").X + (ImGui.GetStyle().FramePadding.X * 2f);
        var closeWidth = ImGui.CalcTextSize("关闭").X + (ImGui.GetStyle().FramePadding.X * 2f);
        var rightButtonsWidth = refreshWidth + closeWidth + ImGui.GetStyle().ItemSpacing.X;
        ImGui.SameLine();
        var availRight = ImGui.GetContentRegionAvail().X;
        if (availRight > rightButtonsWidth + UiTheme.Scaled(12f))
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + availRight - rightButtonsWidth);
        }

        if (ImGui.Button("刷新###StockMateCacheRefresh"u8))
        {
            this.forceRefreshCacheView = true;
        }

        ImGui.SameLine();
        if (ImGui.Button("关闭###StockMateCacheClose"u8))
        {
            this.cacheModalOpen = false;
            this.ReleaseCacheManagementViewState();
            ImGui.CloseCurrentPopup();
        }

        if (blocked && !string.IsNullOrEmpty(blockReason))
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, blockReason);
        }

        if (!string.IsNullOrEmpty(this.cacheFeedbackMessage))
        {
            UiFormat.DrawColoredTextWrapped(
                this.cacheFeedbackIsError ? UiFormat.ColorDanger : UiFormat.ColorSuccess,
                this.cacheFeedbackMessage);
        }

        ImGui.Separator();
    }

    private void DrawCharacterListSection(CacheOverviewModel overview, bool blocked, string blockReason)
    {
        ImGui.AlignTextToFramePadding();
        UiFormat.DrawColoredText(UiFormat.ColorGold, "角色列表");
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        var sortLabel = this.sortUpdatedDescending ? "排序：最近更新优先" : "排序：最早更新优先";
        if (ImGui.SmallButton($"{sortLabel}###StockMateCacheSortOrder"))
        {
            this.sortUpdatedDescending = !this.sortUpdatedDescending;
            this.forceRefreshCacheView = true;
        }

        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        UiFormat.DrawColoredText(UiFormat.ColorMuted, "当前登录角色置顶显示，历史记录可查看或单独删除。");

        if (overview.Characters.Count == 0)
        {
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "当前没有已保存的角色库存缓存。");
            return;
        }

        var availHeight = ImGui.GetContentRegionAvail().Y;
        var tableHeight = Math.Clamp(availHeight * 0.34f, UiTheme.Scaled(130f), UiTheme.Scaled(220f));
        const ImGuiTableFlags flags = ImGuiTableFlags.BordersOuter
            | ImGuiTableFlags.BordersInnerV
            | ImGuiTableFlags.PadOuterX
            | ImGuiTableFlags.RowBg
            | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.SizingFixedFit;

        if (!ImGui.BeginTable("StockMateCachedCharactersTable"u8, 5, flags, new Vector2(0f, tableHeight)))
        {
            return;
        }

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("角色名称"u8, ImGuiTableColumnFlags.WidthStretch, 1.8f);
        ImGui.TableSetupColumn("雇员数量"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(80f));
        ImGui.TableSetupColumn("已缓存物品"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(168f));
        ImGui.TableSetupColumn("最后更新"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(128f));
        ImGui.TableSetupColumn("操作"u8, ImGuiTableColumnFlags.WidthFixed, UiTheme.Scaled(146f));
        ImGui.TableHeadersRow();

        var itemCountHovered = false;
        for (var i = 0; i < overview.Characters.Count; i++)
        {
            var row = overview.Characters[i];
            var isSelected = string.Equals(this.selectedCharacterKey, row.CharacterKey, StringComparison.Ordinal);

            ImGui.TableNextRow();
            if (isSelected)
            {
                ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, UiTheme.RgbU32(UiTheme.Current.Accent, 0.14f));
            }

            ImGui.PushID(row.CharacterKey);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            UiFormat.DrawColoredText(row.IsCurrentCharacter ? UiFormat.ColorGold : UiFormat.ColorTextSoft, row.FullDisplayName);
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(row.IsCurrentCharacter ? $"{row.FullDisplayName}（当前登录角色）" : row.FullDisplayName);
            }

            if (row.IsCurrentCharacter)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                UiFormat.DrawStatusPill("当前", UiFormat.ColorSuccess);
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{row.RetainerCount} 名");

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{row.InventoryStackCount:N0} 格（{row.UniqueItemKindCount:N0} 种）");
            if (ImGui.IsItemHovered())
            {
                itemCountHovered = true;
            }

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(FormatFriendlyLocalTime(row.LastUpdatedAtUtc));
            if (ImGui.IsItemHovered() && row.LastUpdatedAtUtc != default)
            {
                ImGui.SetTooltip($"最后更新时间：{UiFormat.FormatLocalTime(row.LastUpdatedAtUtc)}");
            }

            ImGui.TableNextColumn();
            if (isSelected) UiFormat.PushGoldButtonStyle();
            if (ImGui.SmallButton("查看##viewChar"u8))
            {
                this.selectedCharacterKey = row.CharacterKey;
                this.cachedDetail = null;
            }

            if (isSelected) UiFormat.PopButtonStyle();

            if (row.CanDelete)
            {
                ImGui.SameLine(0f, UiTheme.Scaled(6f));
                ImGui.BeginDisabled(blocked);
                UiFormat.PushDangerButtonStyle();
                if (ImGui.SmallButton("删除记录##deleteChar"u8))
                {
                    this.RequestDeleteConfirmation(new PendingCacheDeleteRequest(
                        PendingCacheDeleteKind.Character,
                        row.CharacterKey,
                        row.FullDisplayName,
                        RetainerKey: null,
                        RetainerDisplayName: null,
                        row.RetainerCount,
                        row.InventoryStackCount,
                        row.UniqueItemKindCount,
                        EquippedCount: 0,
                        row.LastUpdatedAtUtc == default ? null : row.LastUpdatedAtUtc));
                }

                UiFormat.PopButtonStyle();
                ImGui.EndDisabled();
                if (blocked && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && !string.IsNullOrEmpty(blockReason))
                {
                    ImGui.SetTooltip(blockReason);
                }
            }

            ImGui.PopID();
        }

        ImGui.EndTable();

        if (itemCountHovered)
        {
            ImGui.SetTooltip("统计口径：背包、普通/高级陆行鸟鞍囊与雇员仓库的已缓存占用格数与去重物品种类数（不含兵装库、收藏柜与投影台）。");
        }
    }

    private static Vector4 GetStatusColor(CacheContainerCategoryStatus status) => status switch
    {
        CacheContainerCategoryStatus.CurrentSession => UiFormat.ColorSuccess,
        CacheContainerCategoryStatus.PartialSession => UiFormat.ColorGold,
        CacheContainerCategoryStatus.Unavailable
            or CacheContainerCategoryStatus.Removed
            or CacheContainerCategoryStatus.NotInEmptyRoster => UiFormat.ColorWarning,
        CacheContainerCategoryStatus.Historical => UiFormat.ColorTextSoft,
        _ => UiFormat.ColorMuted,
    };

    private static string FormatByteSize(long? bytes)
    {
        if (!bytes.HasValue) return "尚未生成";
        var value = bytes.Value;
        if (value < 1024) return $"{value} B";
        if (value < 1024 * 1024) return $"{value / 1024d:0.0} KB";
        return $"{value / (1024d * 1024d):0.00} MB";
    }

    private static string FormatFriendlyLocalTime(DateTime? utc) =>
        !utc.HasValue || utc.Value == default ? "暂无记录" : FormatFriendlyLocalTime(utc.Value);

    private static string FormatFriendlyLocalTime(DateTime utc)
    {
        if (utc == default) return "暂无记录";
        var local = utc.ToLocalTime();
        var today = DateTime.Now.Date;
        if (local.Date == today) return $"今天 {local:HH:mm}";
        if (local.Date == today.AddDays(-1)) return $"昨天 {local:HH:mm}";
        if (local.Year == today.Year) return local.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
        return local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
