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
public sealed class MainWindow : Window, IDisposable
{
    private const string WindowId = "StockMate###StockMateMainWindow";
    private const string IconResourceName = "StockMate.icon.png";
    private const string RefreshLabel = "刷新背包鸟包库存";
    private static float FooterPaddingX => UiTheme.Scaled(8f);
    private static float StatusDotWidth => UiTheme.Scaled(11f);
    private readonly string brandVersionText = SidebarUiHelpers.FormatBrandVersion(typeof(Plugin).Assembly.GetName().Version);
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
    private bool disposed;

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
        this.DeactivateInventoryView(this.activePage);
        this.confirmModal.Close();
        this.marketModal.Close();
        this.settingsView.CloseModals(isDisposing: false);
        this.plugin.Market.CancelBackgroundQueue();
        base.OnClose();
    }

    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;
        this.IsOpen = false;
        this.retainerView.OnDeactivated();
        this.playerBagView.OnDeactivated();
        this.saddleBagView.OnDeactivated();
        this.premiumSaddleBagView.OnDeactivated();
        this.confirmModal.Close();
        this.marketModal.Close();
        this.settingsView.CloseModals(isDisposing: true);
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
        this.SwitchActivePage(page);
        this.IsOpen = true;
        this.BringToFront();
    }

    public void OpenItemUsageModal(uint itemId)
    {
        this.IsOpen = true;
        this.BringToFront();
        var meta = this.plugin.Inventory.GetItemMetadata(itemId);
        this.usageModal.Open(itemId, meta.IconId, false, UiFormat.ResolveItemDisplayName(itemId, meta.Name));
    }

    public void LocateItemInPlayerBag(uint itemId)
    {
        this.IsOpen = true;
        this.BringToFront();
        this.SwitchActivePage(NavPage.PlayerBag);
        this.playerBagView.FocusItem(itemId);
    }

    public void OpenOrganizationBagReturn()
    {
        this.IsOpen = true;
        this.BringToFront();
        this.SwitchActivePage(NavPage.Organization);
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
        var style = ImGui.GetStyle();
        var padding = style.WindowPadding.X + style.FramePadding.X + style.ChildBorderSize + FooterPaddingX;
        var buttonWidth = MathF.Max(ImGui.CalcTextSize(RefreshLabel).X, ImGui.CalcTextSize("自动打开传唤铃").X);
        var sidebarWidth = MathF.Max(UiTheme.Scaled(196f), MathF.Ceiling(buttonWidth + (2f * padding)));
        if (ImGui.BeginChild("StockMateSidebar"u8, new Vector2(sidebarWidth, 0f), true, ImGuiWindowFlags.None))
        {
            this.DrawSidebarContent();
        }

        ImGui.EndChild();
    }

    private void DrawSidebarNavigation(float footerHeight)
    {
        // 根据当前字体和文字换行预留底栏，空间不足时单独滚动导航。
        var style = ImGui.GetStyle();
        var startY = ImGui.GetCursorPosY();
        var gap = UiTheme.Scaled(8f);
        var bottom = startY + ImGui.GetContentRegionAvail().Y - style.ChildBorderSize - UiTheme.Scaled(2f);
        var footerY = SidebarUiHelpers.ComputeFooterTopY(startY + ImGui.GetFrameHeight(), bottom, footerHeight, gap);
        var height = footerY - startY - gap;
        if (ImGui.BeginChild("StockMateNavigation"u8, new Vector2(0f, height), false, ImGuiWindowFlags.None))
        {
            this.DrawSidebarBrand();
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(3f)));
            ImGui.Separator();
            ImGui.Dummy(new Vector2(0f, UiTheme.Scaled(3f)));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(style.ItemSpacing.X, UiTheme.Scaled(2f)));

            DrawNavGroupHeader("查看库存", firstGroup: true);
            this.DrawNavButton(NavPage.RetainerInventory, "雇员库存");
            this.DrawNavButton(NavPage.PlayerBag, "背包");
            this.DrawNavButton(NavPage.SaddleBag, "陆行鸟鞍囊");
            this.DrawNavButton(NavPage.PremiumSaddleBag, "高级陆行鸟鞍囊");

            DrawNavGroupHeader("整理与收藏", firstGroup: false);
            this.DrawNavButton(NavPage.Features, "功能");
            this.DrawNavButton(NavPage.Whitelist, "白名单");
            this.DrawNavButton(NavPage.Organization, "分仓整理");
            this.DrawNavButton(NavPage.AchievementArmoire, "成就收藏柜");
            this.DrawNavButton(NavPage.SpecialWeapons, "特殊武器");

            DrawNavGroupHeader("帮助与设置", firstGroup: false);
            this.DrawNavButton(NavPage.Settings, "设置");
            this.DrawNavButton(NavPage.Commands, "指令");
            this.DrawNavButton(NavPage.Intro, "介绍");

            ImGui.PopStyleVar();
        }

        ImGui.EndChild();
        ImGui.SetCursorPosY(footerY);
    }

    private void DrawSidebarContent()
    {
        var cardWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var padX = FooterPaddingX;
        var padY = UiTheme.Scaled(7f);
        var innerWidth = MathF.Max(UiTheme.Scaled(48f), cardWidth - (padX * 2f));
        var snapshot = this.plugin.Inventory.CurrentSnapshot;
        var character = snapshot is null ? "角色：未登录" : $"角色：{snapshot.CharacterName}";
        var bellStatus = SidebarUiHelpers.ResolveBellStatus(
            this.plugin.Inventory.ActiveRetainerName,
            this.plugin.Inventory.IsRetainerListOpen);
        var task = this.GetSidebarTask();
        var busy = task is not null || this.plugin.IsAnyAutomationRunning;
        var showBell = task is null && this.plugin.Configuration.EnableAutoBellInteract && !this.plugin.BellInteract.IsBellEngaged;
        var bellWarning = showBell ? this.plugin.BellInteract.StatusMessage : string.Empty;
        var status = task?.Text ?? (busy ? "自动任务：忙碌" : "自动任务：空闲");
        var hasDot = task?.ShowDot ?? true;
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        var separator = UiTheme.Scaled(2f);

        float TextHeight(string text, bool dot = false) =>
            ImGui.CalcTextSize(text, false, innerWidth - (dot ? StatusDotWidth : 0f)).Y;

        // 上下留白、角色、传唤铃状态、分隔、任务提示或传唤铃按钮、操作按钮。
        var footerHeight = (2f * padY) + (6f * spacing) + separator
            + TextHeight(character) + TextHeight(bellStatus.Text, true)
            + (showBell ? ImGui.GetFrameHeight() : TextHeight(status, hasDot)) + ImGui.GetFrameHeight();
        if (bellWarning.Length > 0)
        {
            footerHeight += spacing + TextHeight(bellWarning);
        }

        this.DrawSidebarNavigation(footerHeight);

        var draw = ImGui.GetWindowDrawList();
        var cardMin = ImGui.GetCursorScreenPos();
        Action? pendingAction = null;
        draw.ChannelsSplit(2);
        draw.ChannelsSetCurrent(1);
        ImGui.BeginGroup();
        ImGui.Dummy(new Vector2(cardWidth, padY));
        ImGui.Indent(padX);
        var wrapX = ImGui.GetCursorPosX() + innerWidth;
        ImGui.PushTextWrapPos(wrapX);

        UiFormat.DrawColoredTextWrapped(snapshot is null ? UiFormat.ColorMuted : UiFormat.ColorTextSoft, character);
        var bellDotColor = bellStatus.Indicator == SidebarBellIndicator.Closed
            ? UiFormat.ColorMuted
            : UiFormat.ColorSuccess;
        var bellTextColor = bellStatus.Indicator == SidebarBellIndicator.RetainerActive
            ? UiFormat.ColorSuccess
            : bellStatus.Indicator == SidebarBellIndicator.BellOpen
                ? UiFormat.ColorTextSoft
                : UiFormat.ColorMuted;
        DrawStatusDotLine(bellStatus.Text, bellDotColor, bellTextColor, wrapX);

        ImGui.Dummy(new Vector2(0f, separator));
        var btnSize = new Vector2(innerWidth, 0f);
        if (showBell)
        {
            ImGui.BeginDisabled(busy);
            if (ImGui.Button("自动打开传唤铃###SidebarOpenBell"u8, btnSize))
            {
                pendingAction = this.OpenBell;
            }

            ImGui.EndDisabled();
        }
        else
        {
            var color = task?.Color ?? UiFormat.ColorMuted;
            if (hasDot)
            {
                DrawStatusDotLine(status, color, color, wrapX);
            }
            else
            {
                UiFormat.DrawColoredTextWrapped(color, status);
            }
        }

        if (task is { } running)
        {
            ImGui.BeginDisabled(running.Disabled);
            if (ImGui.Button(running.Button, btnSize))
            {
                pendingAction = running.Stop;
            }

            ImGui.EndDisabled();
        }
        else
        {
            ImGui.BeginDisabled(busy || ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left));
            if (ImGui.Button(RefreshLabel + "###SidebarRefreshInventory", btnSize))
            {
                pendingAction = this.StartInventoryRefresh;
            }

            ImGui.EndDisabled();
        }

        if (bellWarning.Length > 0)
        {
            UiFormat.DrawColoredTextWrapped(UiFormat.ColorWarning, bellWarning);
        }

        ImGui.PopTextWrapPos();
        ImGui.Unindent(padX);
        ImGui.Dummy(new Vector2(0f, padY));
        ImGui.EndGroup();

        var cardMax = new Vector2(cardMin.X + cardWidth, ImGui.GetItemRectMax().Y);
        draw.ChannelsSetCurrent(0);
        var p = UiTheme.Current;
        var cardBg = Vector4.Lerp(UiTheme.Rgb(p.Base), UiTheme.Rgb(p.Field), 0.55f);
        draw.AddRectFilled(cardMin, cardMax, ImGui.ColorConvertFloat4ToU32(cardBg), UiTheme.Scaled(6f));
        draw.AddRect(cardMin, cardMax, UiTheme.RgbU32(p.Edge, 0.55f), UiTheme.Scaled(6f));
        draw.ChannelsMerge();

        pendingAction?.Invoke();
    }

    private void OpenBell()
    {
        if (!this.plugin.BellInteract.TryStartAutoOpen(out var reason))
        {
            this.plugin.PrintNotice(reason);
        }
    }

    private void StartInventoryRefresh()
    {
        var result = this.plugin.LocalInventory.StartRefresh();
        if (!result.Started)
        {
            this.plugin.PrintNotice(result.Message);
        }
    }

    private readonly record struct SidebarTask(
        string Text, Vector4 Color, string Button, Action Stop, bool Disabled = false, bool ShowDot = true);

    private SidebarTask? GetSidebarTask()
    {
        if (this.plugin.LocalInventory.ActiveRefresh is { } refresh)
        {
            // 刷新与停止共用一个位置，双击刷新时忽略第二次按下。
            var requestId = refresh.RequestId;
            return new($"正在刷新库存…\n{refresh.Step}", UiFormat.ColorGold,
                $"停止刷新###SidebarStopRefresh_{requestId}",
                () => this.plugin.LocalInventory.CancelRefresh(requestId),
                Disabled: refresh.Status == "Cancelling" || ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left));
        }

        var disposal = this.plugin.BatchDisposal;
        if (disposal.IsRunning)
        {
            var label = disposal.ActiveAction == StockMate.Automation.BatchDisposalAction.SellToNpcForGil
                ? "npc商店售卖"
                : "批量丢弃";
            return new($"{label}：{disposal.ProcessedSlots}/{disposal.TotalPlannedSlots}", UiFormat.ColorWarning,
                "停止处理###SidebarStopDisposal", () => this.plugin.BatchDisposal.Stop());
        }

        var stackMerge = this.plugin.StackMerge;
        if (stackMerge.IsRunning)
        {
            return new($"合并：{stackMerge.CompletedMoves} 次 / 节省 {stackMerge.ActualSlotsSaved} 格", UiFormat.ColorGold,
                "停止合并###SidebarStopMerge", () => this.plugin.StackMerge.Stop());
        }

        var restock = this.plugin.RecipeRestock;
        if (restock.IsRunning)
        {
            return new($"提取材料：{restock.CompletedMoves}/{restock.TotalPlannedMoves}", UiFormat.ColorGold,
                "停止提取###SidebarStopRestock", () => this.plugin.RecipeRestock.Stop());
        }

        if (this.plugin.RetainerOrganization.IsRunning)
        {
            return new($"分仓整理：已移动 {this.plugin.RetainerOrganization.CompletedMoves} 次", UiFormat.ColorGold,
                "停止整理###SidebarStopOrg", () => this.plugin.RetainerOrganization.Stop());
        }

        if (this.plugin.RetainerSwap.IsRunning)
        {
            return new($"仓库互换：{this.plugin.RetainerSwap.CompletedMoves}/{this.plugin.RetainerSwap.TotalPlannedMoves}", UiFormat.ColorGold,
                "停止互换###SidebarStopSwap", () => this.plugin.RetainerSwap.Stop());
        }

        var autoScan = this.plugin.RetainerAutoScan;
        if (autoScan.IsRunning)
        {
            return new($"自动扫描：{autoScan.ProcessedCount}/{autoScan.TotalCount}", UiFormat.ColorAccent,
                "停止扫描###SidebarStop", () => this.plugin.RetainerAutoScan.Stop());
        }

        if (this.plugin.BellInteract.IsPending)
        {
            return new(this.plugin.BellInteract.StatusMessage, UiFormat.ColorGold,
                "停止打开传唤铃###SidebarStopBell", () => this.plugin.BellInteract.Stop(), ShowDot: false);
        }

        return null;
    }

    private static void DrawStatusDotLine(string text, Vector4 dotColor, Vector4 textColor, float wrapX)
    {
        var pos = ImGui.GetCursorScreenPos();
        var lineH = ImGui.GetTextLineHeight();
        var radius = UiTheme.Scaled(3.2f);
        var dotSlot = StatusDotWidth;
        var draw = ImGui.GetWindowDrawList();
        var center = new Vector2(pos.X + radius + UiTheme.Scaled(0.5f), pos.Y + (lineH * 0.5f));
        draw.AddCircleFilled(center, radius, ImGui.ColorConvertFloat4ToU32(dotColor));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + dotSlot);
        ImGui.PushTextWrapPos(wrapX);
        UiFormat.DrawColoredTextWrapped(textColor, text);
        ImGui.PopTextWrapPos();
    }

    private void DrawSidebarBrand()
    {
        var iconSize = UiTheme.Scaled(28f);
        var titleHeight = ImGui.GetTextLineHeight();
        var font = ImGui.GetFont();
        var verFontSize = MathF.Max(10f, ImGui.GetFontSize() * 0.80f);
        var gap = UiTheme.Scaled(1f);
        var hasVersion = !string.IsNullOrEmpty(this.brandVersionText);
        var blockH = hasVersion ? titleHeight + gap + verFontSize : titleHeight;
        var headerH = MathF.Max(iconSize, MathF.Ceiling(blockH));
        var availW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        var startPos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(availW, headerH));

        var draw = ImGui.GetWindowDrawList();
        var iconMin = new Vector2(startPos.X, startPos.Y + MathF.Max(0f, (headerH - iconSize) * 0.5f));
        var iconMax = iconMin + new Vector2(iconSize, iconSize);
        if (this.pluginIcon.TryGetWrap(out var wrap, out _))
        {
            draw.AddImageRounded(wrap.Handle, iconMin, iconMax, Vector2.Zero, Vector2.One, 0xFFFFFFFFu, UiTheme.Scaled(4f));
        }
        else
        {
            draw.AddRectFilled(iconMin, iconMax, UiTheme.RgbU32(UiTheme.Current.Field), UiTheme.Scaled(4f));
        }

        var textX = startPos.X + iconSize + UiTheme.Scaled(9f);
        var blockTop = startPos.Y + MathF.Max(0f, (headerH - blockH) * 0.5f);
        draw.AddText(new Vector2(textX, blockTop), ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGold), "StockMate");
        if (hasVersion)
        {
            draw.AddText(font, verFontSize, new Vector2(textX, blockTop + titleHeight + gap), ImGui.ColorConvertFloat4ToU32(UiFormat.ColorMuted), this.brandVersionText);
        }
    }

    private static void DrawNavGroupHeader(string title, bool firstGroup)
    {
        var availW = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        if (!firstGroup)
        {
            var sepPos = ImGui.GetCursorScreenPos();
            var sepH = UiTheme.Scaled(10f);
            ImGui.Dummy(new Vector2(availW, sepH));
            var midY = sepPos.Y + (sepH * 0.5f);
            ImGui.GetWindowDrawList().AddLine(
                new Vector2(sepPos.X + UiTheme.Scaled(4f), midY),
                new Vector2(sepPos.X + availW - UiTheme.Scaled(4f), midY),
                UiTheme.RgbU32(UiTheme.Current.Edge, 0.35f),
                1f);
        }

        var font = ImGui.GetFont();
        var fontSize = MathF.Max(11f, ImGui.GetFontSize() * 0.90f);
        var pos = ImGui.GetCursorScreenPos();
        var height = MathF.Ceiling(fontSize + UiTheme.Scaled(3f));
        ImGui.Dummy(new Vector2(availW, height));
        ImGui.GetWindowDrawList().AddText(
            font,
            fontSize,
            new Vector2(pos.X + UiTheme.Scaled(8f), pos.Y + UiTheme.Scaled(1f)),
            ImGui.ColorConvertFloat4ToU32(UiFormat.ColorMuted),
            title);
    }

    private void DrawNavButton(NavPage page, string label)
    {
        var isSelected = this.activePage == page;
        var buttonSize = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), MathF.Max(UiTheme.Scaled(27f), ImGui.GetTextLineHeight()));
        if (ImGui.InvisibleButton($"###nav_{(int)page}", buttonSize))
        {
            this.SwitchActivePage(page);
        }

        var hovered = ImGui.IsItemHovered();
        var held = ImGui.IsItemActive();
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var draw = ImGui.GetWindowDrawList();
        var rounding = UiTheme.Scaled(5f);

        if (isSelected)
        {
            var bgAlpha = held ? 0.28f : hovered ? 0.22f : 0.16f;
            draw.AddRectFilled(min, max, UiTheme.RgbU32(UiTheme.Current.Accent, bgAlpha), rounding);
            draw.AddRectFilled(
                new Vector2(min.X + UiTheme.Scaled(1.5f), min.Y + UiTheme.Scaled(4.5f)),
                new Vector2(min.X + UiTheme.Scaled(4.5f), max.Y - UiTheme.Scaled(4.5f)),
                ImGui.ColorConvertFloat4ToU32(UiFormat.ColorGold),
                UiTheme.Scaled(1.5f));
        }
        else if (hovered || held)
        {
            draw.AddRectFilled(min, max, UiTheme.RgbU32(UiTheme.Current.Accent, held ? 0.16f : 0.10f), rounding);
        }

        var fgColorVec = isSelected
            ? UiFormat.ColorGold
            : hovered
                ? UiTheme.Rgb(UiTheme.Current.Ink)
                : UiFormat.ColorTextSoft;
        var fgCol = ImGui.ColorConvertFloat4ToU32(fgColorVec);
        var iconSize = UiTheme.Scaled(14f);
        var iconOrigin = new Vector2(
            min.X + UiTheme.Scaled(10f),
            min.Y + MathF.Max(0f, (max.Y - min.Y - iconSize) * 0.5f));
        draw.PushClipRect(min, max, true);
        SidebarIcons.Draw(draw, page, iconOrigin, iconSize, fgCol);

        var textY = min.Y + MathF.Max(0f, (max.Y - min.Y - ImGui.GetTextLineHeight()) * 0.5f);
        draw.AddText(new Vector2(min.X + UiTheme.Scaled(30f), textY), fgCol, label);
        draw.PopClipRect();
    }

    private void SwitchActivePage(NavPage nextPage)
    {
        if (this.activePage == nextPage)
        {
            return;
        }

        this.DeactivateInventoryView(this.activePage);
        this.confirmModal.Close();
        this.activePage = nextPage;
        this.plugin.Market.CancelVisibleQueue();
    }

    private void DeactivateInventoryView(NavPage page)
    {
        switch (page)
        {
            case NavPage.RetainerInventory:
                this.retainerView.OnDeactivated();
                break;

            case NavPage.PlayerBag:
                this.playerBagView.OnDeactivated();
                break;

            case NavPage.SaddleBag:
                this.saddleBagView.OnDeactivated();
                break;

            case NavPage.PremiumSaddleBag:
                this.premiumSaddleBagView.OnDeactivated();
                break;
        }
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
