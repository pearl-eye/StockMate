using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using StockMate.Inventory;
using StockMate.Presentation;

namespace StockMate.Windows;

/// <summary>
/// StockMate 主窗口：左侧导航栏+ 右侧内容区。
/// </summary>
public sealed class MainWindow : Window
{
    private const string WindowId = "StockMate###StockMateMainWindow";
    private const string IconResourceName = "StockMate.icon.png";
    private static float SidebarWidth => UiTheme.Scaled(174f);
    private UiThemeScope activeThemeScope;
    private readonly SettingsView settingsView;

    private readonly Plugin plugin;
    private readonly ISharedImmediateTexture pluginIcon;
    private readonly MarketWorldPricesModal marketModal;
    private readonly DisposalConfirmModal confirmModal;
    private readonly UsageDetailModal usageModal;
    private readonly ManualOverrideNoteModal manualNoteModal;
    private readonly IntroView introView;
    private readonly InventoryView retainerView;
    private readonly InventoryView playerBagView;
    private readonly InventoryView saddleBagView;
    private readonly InventoryView premiumSaddleBagView;
    private readonly FeaturesView featuresView;
    private readonly WhitelistView whitelistView;
    private readonly OrganizationView organizationView;
    private readonly CommandsView commandsView;
    private readonly AchievementArmoireView achievementArmoireView;
    private readonly SpecialWeaponsView specialWeaponsView;

    private NavPage activePage = NavPage.Intro;
    private float sidebarFooterHeight;

    internal MainWindow(Plugin plugin, Func<InventoryScope, InventoryPageModel> getInventoryModel)
        : base(WindowId)
    {
        this.plugin = plugin;
        this.pluginIcon = plugin.TextureProvider.GetFromManifestResource(typeof(Plugin).Assembly, IconResourceName);
        this.marketModal = new MarketWorldPricesModal(plugin);
        this.confirmModal = new DisposalConfirmModal(plugin);
        this.usageModal = new UsageDetailModal(plugin);
        this.manualNoteModal = new ManualOverrideNoteModal(plugin);
        this.introView = new IntroView(plugin);
        this.retainerView = new InventoryView(plugin, getInventoryModel(InventoryScope.Retainer), this.confirmModal, this.usageModal, this.manualNoteModal, this.marketModal);
        this.playerBagView = new InventoryView(plugin, getInventoryModel(InventoryScope.PlayerBag), this.confirmModal, this.usageModal, this.manualNoteModal, this.marketModal);
        this.saddleBagView = new InventoryView(plugin, getInventoryModel(InventoryScope.SaddleBag), this.confirmModal, this.usageModal, this.manualNoteModal, this.marketModal);
        this.premiumSaddleBagView = new InventoryView(plugin, getInventoryModel(InventoryScope.PremiumSaddleBag), this.confirmModal, this.usageModal, this.manualNoteModal, this.marketModal);
        this.featuresView = new FeaturesView(plugin);
        this.whitelistView = new WhitelistView(plugin, this.usageModal, this.manualNoteModal);
        this.organizationView = new OrganizationView(plugin);
        this.settingsView = new SettingsView(plugin);
        this.commandsView = new CommandsView();
        this.achievementArmoireView = new AchievementArmoireView(plugin);
        this.specialWeaponsView = new SpecialWeaponsView(plugin);

        this.Size = new Vector2(1060f, 680f);
        this.SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnClose()
    {
        this.marketModal.Close();
        this.plugin.Market.CancelBackgroundQueue();
        base.OnClose();
    }

    public override void PreDraw()
    {
        this.SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(820f, 540f) * UiTheme.GlobalScale,
            MaximumSize = new Vector2(float.MaxValue, float.MaxValue),
        };
        this.activeThemeScope = UiTheme.Push(this.plugin.Configuration.ThemeMode, this.plugin.UiFont);
    }

    public override void PostDraw()
    {
        this.activeThemeScope.Dispose();
        this.activeThemeScope = default;
    }

    public void OpenPage(NavPage page)
    {
        this.activePage = page;
        this.IsOpen = true;
        this.BringToFront();
    }

    public void OpenItemUsageModal(uint itemId)
    {
        this.IsOpen = true;
        this.BringToFront();
        var usage = this.plugin.Knowledge.GetProfile(itemId).Usage;
        if (usage.DirectRecipeCount == 0)
        {
            this.plugin.PrintNotice(this.plugin.Knowledge.IsReady ? "暂未找到直接使用该物品的配方。" : "正在加载配方，请稍后再试。");
        }

        var meta = this.plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(itemId);
        this.usageModal.Open(itemId, meta?.Icon ?? 0, false,
            UiFormat.ResolveItemDisplayName(itemId, meta?.Name.ToString()), usage);
    }

    public void LocateItemInPlayerBag(uint itemId)
    {
        this.IsOpen = true;
        this.BringToFront();
        this.activePage = NavPage.PlayerBag;
        this.playerBagView.FocusItem(itemId);
    }

    public void OpenOrganizationBagReturn()
    {
        this.IsOpen = true;
        this.BringToFront();
        this.activePage = NavPage.Organization;
        this.organizationView.SelectBagReturnTab();
    }

    public override void Draw()
    {
        this.DrawSidebar();
        ImGui.SameLine(0f, UiTheme.Scaled(10f));
        this.DrawContentPane();
        UiFormat.DrawOrnateGoldWindowFrame(compact: false, drawTitleDivider: true);
        UiFormat.DrawCopyToastOverlay();
        this.confirmModal.Draw();
        this.marketModal.Draw();
        this.usageModal.Draw();
        this.manualNoteModal.Draw();
    }

    private void DrawSidebar()
    {
        if (ImGui.BeginChild("StockMateSidebar"u8, new Vector2(SidebarWidth, 0f), true, ImGuiWindowFlags.None))
        {
            this.DrawSidebarBrand();
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();

            this.DrawNavButton(NavPage.Intro, "介绍", 0);

            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(6f)));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "查看库存");
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(2f)));
            this.DrawNavButton(NavPage.RetainerInventory, "雇员库存", this.retainerView.SelectedCount);
            this.DrawNavButton(NavPage.PlayerBag, "背包", this.playerBagView.SelectedCount);
            this.DrawNavButton(NavPage.SaddleBag, "陆行鸟鞍囊", this.saddleBagView.SelectedCount);
            this.DrawNavButton(NavPage.PremiumSaddleBag, "高级陆行鸟鞍囊", this.premiumSaddleBagView.SelectedCount);

            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(6f)));
            UiFormat.DrawColoredText(UiFormat.ColorMuted, "整理工具");
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(2f)));
            this.DrawNavButton(NavPage.Features, "功能", 0);
            this.DrawNavButton(NavPage.Whitelist, "白名单", this.plugin.ManualOverrides.Count);
            this.DrawNavButton(NavPage.Organization, "分仓整理", 0);
            this.DrawNavButton(
                NavPage.AchievementArmoire,
                "成就收藏柜",
                this.plugin.AchievementArmoire.GetReport().ActionableCount);
            this.DrawNavButton(NavPage.SpecialWeapons, "特殊武器", 0);
            this.DrawNavButton(NavPage.Settings, "设置", 0);
            this.DrawNavButton(NavPage.Commands, "指令", 0);

            // 底部简要角色与任务状态（按实际渲染高度贴底，避免内容未溢出时出现多余滚动条）
            var autoScan = this.plugin.RetainerAutoScan;
            var disposal = this.plugin.BatchDisposal;
            var stackMerge = this.plugin.StackMerge;
            var restock = this.plugin.RecipeRestock;
            var orgExec = this.plugin.RetainerOrganization;
            var swapExec = this.plugin.RetainerSwap;

            var style = ImGui.GetStyle();
            var navBottomY = ImGui.GetCursorPosY();
            var safeBottomY = ImGui.GetWindowContentRegionMax().Y - style.ChildBorderSize - 2f;
            var estimatedFooterHeight = this.sidebarFooterHeight > 0f
                ? this.sidebarFooterHeight
                : MathF.Ceiling((ImGui.GetTextLineHeightWithSpacing() * 3f) + ImGui.GetFrameHeight() + UiTheme.Scaled(12f));
            var targetFooterTopY = MathF.Floor(safeBottomY - estimatedFooterHeight);
            if (targetFooterTopY > navBottomY)
            {
                ImGui.SetCursorPosY(targetFooterTopY);
            }

            var footerStartY = ImGui.GetCursorPosY();
            ImGui.Separator();
            var snapshot = this.plugin.Inventory.CurrentSnapshot;
            if (snapshot is not null)
            {
                ImGui.TextUnformatted($"角色：{snapshot.CharacterName}");
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "角色：未登录");
            }

            if (!string.IsNullOrEmpty(this.plugin.Inventory.ActiveRetainerName))
            {
                UiFormat.DrawColoredText(UiFormat.ColorSuccess, $"雇员：{this.plugin.Inventory.ActiveRetainerName}");
            }
            else
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorMuted,
                    this.plugin.Inventory.IsRetainerListOpen ? "传唤铃：已打开" : "传唤铃：未打开");
            }

            if (disposal.IsRunning)
            {
                var label = disposal.ActiveAction == StockMate.Automation.BatchDisposalAction.SellToNpcForGil
                    ? "npc商店售卖"
                    : "批量丢弃";
                UiFormat.DrawColoredText(
                    UiFormat.ColorWarning,
                    $"{label}：{disposal.ProcessedSlots}/{disposal.TotalPlannedSlots}");
                if (ImGui.Button("停止处理###SidebarStopDisposal"u8, new Vector2(-1f, 0f)))
                {
                    disposal.Stop();
                }
            }
            else if (stackMerge.IsRunning)
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorGold,
                    $"已移动 {stackMerge.CompletedMoves} 次\n节省 {stackMerge.ActualSlotsSaved} 格");
                if (ImGui.Button("停止合并###SidebarStopMerge"u8, new Vector2(-1f, 0f)))
                {
                    stackMerge.Stop();
                }
            }
            else if (restock.IsRunning)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, $"提取材料：{restock.CompletedMoves}/{restock.TotalPlannedMoves}");
                if (ImGui.Button("停止提取###SidebarStopRestock"u8, new Vector2(-1f, 0f)))
                {
                    restock.Stop();
                }
            }
            else if (orgExec.IsRunning)
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorGold,
                    $"分仓整理：已移动 {orgExec.CompletedMoves} 次");
                if (ImGui.Button("停止整理###SidebarStopOrg"u8, new Vector2(-1f, 0f)))
                {
                    orgExec.Stop();
                }
            }
            else if (swapExec.IsRunning)
            {
                UiFormat.DrawColoredText(UiFormat.ColorGold, $"仓库互换：{swapExec.CompletedMoves}/{swapExec.TotalPlannedMoves}");
                if (ImGui.Button("停止互换###SidebarStopSwap"u8, new Vector2(-1f, 0f)))
                {
                    swapExec.Stop();
                }
            }
            else if (autoScan.IsRunning)
            {
                UiFormat.DrawColoredText(
                    UiFormat.ColorAccent,
                    $"自动扫描：{autoScan.ProcessedCount}/{autoScan.TotalCount}");
                if (ImGui.Button("停止扫描###SidebarStop"u8, new Vector2(-1f, 0f)))
                {
                    autoScan.Stop();
                }
            }
            else if (this.plugin.BellInteract.IsPending)
            {
                UiFormat.DrawColoredTextWrapped(UiFormat.ColorGold, this.plugin.BellInteract.StatusMessage);
                if (ImGui.Button("停止打开传唤铃###SidebarStopBell"u8, new Vector2(-1f, 0f)))
                {
                    this.plugin.BellInteract.Stop();
                }
            }
            else if (this.plugin.Configuration.EnableAutoBellInteract && !this.plugin.BellInteract.IsBellEngaged)
            {
                if (ImGui.Button("自动打开传唤铃###SidebarOpenBell"u8, new Vector2(-1f, 0f))
                    && !this.plugin.BellInteract.TryStartAutoOpen(out var reason))
                {
                    this.plugin.PrintNotice(reason);
                }

                if (this.plugin.BellInteract.StatusMessage.Length > 0)
                {
                    UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, this.plugin.BellInteract.StatusMessage);
                }
            }
            else
            {
                UiFormat.DrawColoredText(UiFormat.ColorMuted, "自动任务：空闲");
            }

            var footerEndY = ImGui.GetItemRectMax().Y - ImGui.GetWindowPos().Y + ImGui.GetScrollY();
            this.sidebarFooterHeight = MathF.Max(0f, MathF.Ceiling(footerEndY - footerStartY));
        }

        ImGui.EndChild();
    }

    private void DrawSidebarBrand()
    {
        var miniIconSize = UiTheme.Scaled(22f);
        var drawSize = new Vector2(miniIconSize, miniIconSize);
        if (this.pluginIcon.TryGetWrap(out var wrap, out _))
        {
            ImGui.Image(wrap.Handle, drawSize);
        }
        else
        {
            var pos = ImGui.GetCursorScreenPos();
            ImGui.Dummy(drawSize);
            ImGui.GetWindowDrawList().AddRectFilled(
                pos,
                pos + drawSize,
                UiTheme.RgbU32(UiTheme.Current.Field),
                UiTheme.Scaled(4f));
        }

        ImGui.SameLine(0f, UiTheme.Scaled(8f));
        var textOffsetY = MathF.Max(0f, (miniIconSize - ImGui.GetTextLineHeight()) * 0.5f);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + textOffsetY);
        UiFormat.DrawColoredText(UiFormat.ColorGold, "StockMate");
    }

    private void DrawNavButton(NavPage page, string label, int selectedBadgeCount)
    {
        var isSelected = this.activePage == page;
        var display = selectedBadgeCount > 0 ? $"{label} ({selectedBadgeCount})" : label;

        ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.10f, 0.5f));
        ImGui.PushStyleColor(ImGuiCol.Header, UiTheme.Rgb(UiTheme.Current.Accent, 0.16f));
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, UiTheme.Rgb(UiTheme.Current.Accent, 0.24f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, UiTheme.Rgb(UiTheme.Current.Accent, 0.32f));
        ImGui.PushStyleColor(ImGuiCol.Text, isSelected ? UiFormat.ColorGold : UiFormat.ColorTextSoft);

        if (ImGui.Selectable($"{display}###nav_{(int)page}", isSelected, ImGuiSelectableFlags.None, new Vector2(0f, UiTheme.Scaled(30f))))
        {
            this.activePage = page;
        }

        if (isSelected)
        {
            var min = ImGui.GetItemRectMin();
            var max = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddRectFilled(
                new Vector2(min.X, min.Y + UiTheme.Scaled(4f)),
                new Vector2(min.X + UiTheme.Scaled(3f), max.Y - UiTheme.Scaled(4f)),
                ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGold),
                UiTheme.Scaled(1.5f));
        }

        ImGui.PopStyleColor(4);
        ImGui.PopStyleVar();
    }

    private void DrawContentPane()
    {
        if (ImGui.BeginChild("StockMateContentPane"u8, Vector2.Zero, true, ImGuiWindowFlags.None))
        {
            switch (this.activePage)
            {
                case NavPage.Intro:
                    this.introView.Draw();
                    break;

                case NavPage.RetainerInventory:
                    this.retainerView.Draw();
                    break;

                case NavPage.PlayerBag:
                    this.playerBagView.Draw();
                    break;

                case NavPage.SaddleBag:
                    this.saddleBagView.Draw();
                    break;

                case NavPage.PremiumSaddleBag:
                    this.premiumSaddleBagView.Draw();
                    break;

                case NavPage.Features:
                    this.featuresView.Draw();
                    break;

                case NavPage.Whitelist:
                    this.whitelistView.Draw();
                    break;

                case NavPage.Organization:
                    this.organizationView.Draw();
                    break;

                case NavPage.AchievementArmoire:
                    this.achievementArmoireView.Draw();
                    break;

                case NavPage.SpecialWeapons:
                    this.specialWeaponsView.Draw();
                    break;

                case NavPage.Settings:
                    this.settingsView.Draw();
                    break;

                case NavPage.Commands:
                    this.commandsView.Draw();
                    break;
            }
        }

        ImGui.EndChild();
    }
}
