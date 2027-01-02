using StockMate.Market;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using StockMate.Achievements;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Ipc;
using StockMate.Knowledge;
using StockMate.NativeUi;
using StockMate.Presentation;
using StockMate.Rules;
using StockMate.SpecialWeapons;
using StockMate.Ui;

namespace StockMate;

public sealed class Plugin : IAsyncDalamudPlugin
{
    private const string CommandName = "/stockmate";
    private const string CommandHelp = "/stockmate 打开或关闭主窗口，/stockmate status 查看状态，/stockmate ui 查看界面切换指令，/stockmate reset 恢复默认材料评估规则。";
    private const string StyleHelp = "/stockmate ui style <风格> 更换游戏原生界面的风格，例如 /stockmate ui style island。可选风格有 standard（标准）、island（无人岛）、occult（新月岛）、bluemage（青魔法典籍）、cosmic（宇宙探索）、lobby（登录大厅）。";
    private const string UiHelp = "/stockmate ui native 切换到游戏原生界面，/stockmate ui imgui 切换到经典界面。" + StyleHelp;

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chatGui;
    private readonly IAddonLifecycle addonLifecycle;
    private readonly IPluginLog log;
    private readonly ConfigurationStore configStore;
    private readonly object configSaveLock = new();
    private readonly PluginShutdownCoordinator shutdownCoordinator;
    private readonly BagContextMenuService bagContextMenu;
    private readonly IStockMateUiHost uiHost;
    private readonly StockMateIpcProvider ipcProvider;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IChatGui chatGui,
        IPluginLog log,
        IGameInventory gameInventory,
        IAddonLifecycle addonLifecycle,
        IFramework framework,
        IClientState clientState,
        IPlayerState playerState,
        IDataManager dataManager,
        IGameGui gameGui,
        ICondition condition,
        ITextureProvider textureProvider,
        IContextMenu contextMenu,
        IObjectTable objectTable,
        ISigScanner sigScanner)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chatGui = chatGui;
        this.addonLifecycle = addonLifecycle;
        this.log = log;
        this.TextureProvider = textureProvider;
        this.DataManager = dataManager;
        this.VersionText = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";
        this.shutdownCoordinator = new PluginShutdownCoordinator(
            (step, ex) => log.Error(ex, $"[StockMate] 卸载步骤 {step} 发生异常，将继续清理其余资源。"));

        var rollback = new ConstructionRollbackScope();
        rollback.Register("ShutdownCoordinator", () => this.shutdownCoordinator.DisposeAsync([], []).AsTask().GetAwaiter().GetResult());
        try
        {
            this.configStore = new ConfigurationStore(
                pluginInterface.ConfigFile.FullName,
                pluginInterface.ConfigDirectory.FullName,
                msg => log.Warning(msg));
            this.Configuration = this.configStore.Load(() => pluginInterface.GetPluginConfig() as Configuration);
            var loadResult = this.configStore.LastLoadResult;
            if (loadResult.Status is not (ConfigurationLoadStatus.LoadedPrimary or ConfigurationLoadStatus.FirstInstall))
            {
                log.Information($"[StockMate] 配置加载状态：{loadResult.Status}（来源：{loadResult.Source}，自动覆写保护：{this.configStore.IsAutomaticOverwriteBlocked}）");
            }

            this.Market = new MarketPriceService(pluginInterface.ConfigDirectory.FullName, this.Configuration.Market, this.VersionText);
            rollback.Register("Market", () => this.Market.Dispose());
            this.Policy = this.Configuration.CreatePolicy();
            this.OrganizationRules = this.Configuration.CreateOrganizationStore();
            this.ManualOverrides = this.Configuration.CreateManualOverrides(this.OrganizationRules);
            this.SaveConfiguration(userInitiated: false);

            var store = new InventoryCacheStore(
                pluginInterface.ConfigDirectory.FullName,
                msg => log.Warning(msg),
                (msg, ex) => log.Error(ex, msg),
                msg => log.Debug(msg));
            var specialWeaponCatalog = SpecialWeaponCatalog.LoadEmbedded();
            this.Knowledge = new ItemKnowledgeService(dataManager, log, pluginInterface.ConfigDirectory.FullName, specialWeaponCatalog);
            rollback.Register("Knowledge", () => this.Knowledge.DisposeAsync().AsTask().GetAwaiter().GetResult());
            this.Inventory = new InventoryScanService(
                gameInventory,
                framework,
                clientState,
                playerState,
                dataManager,
                gameGui,
                log,
                store);
            rollback.Register("Inventory", () => this.Inventory.Dispose());
            var ownershipReader = new CharacterItemOwnershipReader(gameInventory, this.Inventory);
            var achievementReader = new CharacterAchievementReader(this.Inventory, dataManager, log);
            this.AchievementArmoire = new AchievementArmoireService(
                dataManager,
                log,
                this.Inventory,
                ownershipReader,
                achievementReader);
            this.SpecialWeapons = new SpecialWeaponService(
                specialWeaponCatalog,
                dataManager,
                log,
                this.Inventory,
                ownershipReader,
                achievementReader);
            this.BellInteract = new BellInteractService(
                framework, objectTable, clientState, playerState, dataManager, gameGui, condition, log,
                () => this.Configuration.EnableAutoBellInteract,
                () => this.IsAnyOtherAutomationRunning(this.BellInteract),
                this.shutdownCoordinator.ShutdownToken);
            rollback.Register("BellInteract", () => this.BellInteract.Dispose());
            this.RetainerAutoScan = new RetainerAutoScanService(
                framework,
                gameGui,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                this.BellInteract);
            rollback.Register("RetainerAutoScan", () => this.RetainerAutoScan.Dispose());
            this.BatchDisposal = new BatchDisposalService(
                framework,
                gameGui,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                () => this.IsAnyOtherAutomationRunning(this.BatchDisposal),
                gameInventory,
                id => dataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().TryGetRow(id, out var row) ? row.Text.ToString() : string.Empty,
                this.IsItemProtected,
                this.shutdownCoordinator.ShutdownToken);
            rollback.Register("BatchDisposal", () => this.BatchDisposal.Dispose());
            rollback.Register("DisposalGuards", this.UnregisterDisposalGuards);
            this.ManualOverrides.Changed += this.BatchDisposal.OnProtectionChanged;
            this.Configuration.AutoProtectionChanged += this.BatchDisposal.OnProtectionChanged;
            foreach (var evt in new[] { AddonEvent.PreSetup, AddonEvent.PreFinalize, AddonEvent.PreRefresh,
                         AddonEvent.PreOpen, AddonEvent.PreClose, AddonEvent.PreShow, AddonEvent.PreHide })
                addonLifecycle.RegisterListener(evt, DisposalWindows, this.DisposalWindowChanged);
            this.StackMerge = new StackMergeService(
                framework,
                gameGui,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                () => this.IsAnyOtherAutomationRunning(this.StackMerge),
                this.IsItemProtected,
                () => this.Configuration.AutoSwitchSaddleBagWindow,
                this.BellInteract,
                () => this.Configuration.EnableAutoBellInteract,
                id => this.Knowledge.IsReady && dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(id, out var row)
                    && row.CanBeHq && !RetainerOrganizationRule.IsNonMovableUiCategory(id, row.ItemUICategory.RowId)
                    ? this.Knowledge.GetProfile(id).Usage.MaxExpansionBand : null,
                this.shutdownCoordinator.ShutdownToken);
            rollback.Register("StackMerge", () => this.StackMerge.Dispose());
            rollback.Register("StackMergeProtection", this.UnregisterMergeProtection);
            this.ManualOverrides.Changed += this.StackMerge.OnProtectionChanged;
            this.Configuration.AutoProtectionChanged += this.StackMerge.OnProtectionChanged;
            rollback.Register("StackMergePrompt", this.UnregisterLowerPrompt);
            addonLifecycle.RegisterListener(AddonEvent.PreSetup, RetainerAddonHelper.SelectYesnoAddon, this.LowerPromptChanged);
            addonLifecycle.RegisterListener(AddonEvent.PreFinalize, RetainerAddonHelper.SelectYesnoAddon, this.LowerPromptChanged);
            addonLifecycle.RegisterListener(AddonEvent.PreRefresh, RetainerAddonHelper.SelectYesnoAddon, this.LowerPromptChanged);
            this.RecipeRestock = new RecipeRestockService(
                framework,
                gameGui,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                () => this.IsAnyOtherAutomationRunning(this.RecipeRestock),
                this.BellInteract,
                () => this.Configuration.EnableAutoBellInteract);
            rollback.Register("RecipeRestock", () => this.RecipeRestock.Dispose());
            this.SaddleBagWithdraw = new SaddleBagWithdrawService(
                framework,
                gameGui,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                () => this.IsAnyOtherAutomationRunning(this.SaddleBagWithdraw),
                this.BellInteract);
            rollback.Register("SaddleBagWithdraw", () => this.SaddleBagWithdraw.Dispose());
            this.RetainerOrganization = new RetainerOrganizationService(
                framework,
                gameGui,
                dataManager,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                () => this.IsAnyOtherAutomationRunning(this.RetainerOrganization),
                this.BellInteract,
                this.shutdownCoordinator.ShutdownToken);
            rollback.Register("RetainerOrganization", () => this.RetainerOrganization.Dispose());
            this.RetainerSwap = new RetainerSwapService(
                framework,
                gameGui,
                dataManager,
                condition,
                clientState,
                playerState,
                chatGui,
                log,
                this.Inventory,
                this.OrganizationRules,
                this.SaveConfiguration,
                () => this.IsAnyOtherAutomationRunning(this.RetainerSwap));
            rollback.Register("RetainerSwap", () => this.RetainerSwap.Dispose());
            this.RetainerAutoScan.IsOtherTaskRunning = () => this.IsAnyOtherAutomationRunning(this.RetainerAutoScan);
            this.IpcWithdraw = new IpcWithdrawCoordinator(
                framework,
                gameInventory,
                log,
                this.Inventory,
                this.SaddleBagWithdraw,
                this.RecipeRestock,
                this.RetainerAutoScan,
                this.BellInteract,
                () => this.IsAnyOtherAutomationRunning(this.IpcWithdraw));
            rollback.Register("IpcWithdraw", () => this.IpcWithdraw.Dispose());
            this.LocalInventory = new LocalInventoryService(
                new LocalInventoryRuntime(framework, clientState, playerState, condition, gameGui, log, this.Inventory,
                    () => this.IsAnyOtherAutomationRunning(this.LocalInventory)),
                this.PrintNotice, ex => log.Error(ex, "[StockMate] 刷新背包和鞍囊时出现异常。"));
            rollback.Register("LocalInventory", () => this.LocalInventory.DisposeAsync().AsTask().GetAwaiter().GetResult());
            this.ipcProvider = new StockMateIpcProvider(
                pluginInterface,
                this,
                framework,
                gameInventory,
                log,
                ownershipReader,
                this.IpcWithdraw);
            rollback.Register("IpcProvider", () => this.ipcProvider.Dispose());

            var recipeNoteController = new RecipeNoteRestockController(
                this,
                gameGui,
                gameInventory,
                dataManager,
                pluginInterface);

            this.UiFont = new UiFontService(this.Configuration, pluginInterface.UiBuilder, log);
            rollback.Register("UiFont", () => this.UiFont.Dispose());
            this.BellQuickBar = new BellQuickBarController(this.Configuration, gameGui, this.SaveConfiguration);
            rollback.Register("BellQuickBar", () => this.BellQuickBar.Dispose());
            this.uiHost = new StockMateUiHost(
                () => this.Configuration.UiEngine,
                engine => this.Configuration.UiEngine = engine,
                () => this.Configuration.NativeWindowStyle,
                style => this.Configuration.NativeWindowStyle = style,
                () => this.Configuration.RecipeNoteDockMode,
                this.SaveConfiguration,
                this.PrintNotice,
                msg => log.Information(msg),
                msg => log.Warning(msg),
                (getModel, openMain, openOrgBagReturn) => new ImGuiUiHost(
                    this,
                    gameGui,
                    recipeNoteController,
                    getModel,
                    openMain,
                    openOrgBagReturn),
                host => new AddonToolkitUiBackend(
                    this,
                    host,
                    recipeNoteController,
                    text => Dalamud.Bindings.ImGui.ImGui.SetClipboardText(text),
                    pluginInterface,
                    framework,
                    sigScanner,
                    log));
            rollback.Register("UiHost", () => this.uiHost.DisposeAsync().AsTask().GetAwaiter().GetResult());

            this.bagContextMenu = new BagContextMenuService(
                contextMenu, clientState, playerState, log, this,
                this.uiHost.OpenItemUsageModal, this.uiHost.LocateItemInPlayerBag);
            rollback.Register("BagContextMenu", () => this.bagContextMenu.Dispose());

            pluginInterface.UiBuilder.Draw += this.DrawUi;
            rollback.Register("UiBuilder.Draw", () => pluginInterface.UiBuilder.Draw -= this.DrawUi);
            pluginInterface.UiBuilder.OpenConfigUi += this.OpenMainWindow;
            rollback.Register("UiBuilder.OpenConfigUi", () => pluginInterface.UiBuilder.OpenConfigUi -= this.OpenMainWindow);
            pluginInterface.UiBuilder.OpenMainUi += this.OpenMainWindow;
            rollback.Register("UiBuilder.OpenMainUi", () => pluginInterface.UiBuilder.OpenMainUi -= this.OpenMainWindow);

            commandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
            {
                HelpMessage = CommandHelp,
            });
            rollback.Register("CommandHandler", () => commandManager.RemoveHandler(CommandName));

            rollback.Commit();
            log.Information($"[StockMate] 已构造：{this.Policy.Describe()}");
        }
        catch (Exception ex)
        {
            log.Error(ex, "[StockMate] 插件构造失败，正在回滚已创建的资源与事件订阅。");
            rollback.RollbackIfUncommitted((step, cleanupEx) =>
                log.Warning($"[StockMate] 构造回滚步骤 {step} 异常：{cleanupEx.Message}"));
            throw;
        }
    }

    public Configuration Configuration { get; }

    public MarketPriceService Market { get; }

    public RulePolicy Policy { get; private set; }

    public ManualOverrideStore ManualOverrides { get; }

    public RetainerOrganizationStore OrganizationRules { get; }

    public InventoryScanService Inventory { get; }

    internal LocalInventoryService LocalInventory { get; }

    public ItemKnowledgeService Knowledge { get; }

    public AchievementArmoireService AchievementArmoire { get; }

    public SpecialWeaponService SpecialWeapons { get; }

    /// <summary>
    /// 统一保护判定：个人永久白名单 或 已开启特殊武器默认保护且未人工设为强制可精简。
    /// </summary>
    public bool IsItemProtected(uint itemId)
    {
        return ManualOverrideEvaluator.IsProtected(
            this.ManualOverrides.Get(itemId),
            this.Configuration.AutoProtectSpecialWeapons && this.SpecialWeapons.IsSpecialWeapon(itemId));
    }

    public RetainerAutoScanService RetainerAutoScan { get; }

    public BatchDisposalService BatchDisposal { get; }

    public StackMergeService StackMerge { get; }

    public RecipeRestockService RecipeRestock { get; }

    public SaddleBagWithdrawService SaddleBagWithdraw { get; }

    public IpcWithdrawCoordinator IpcWithdraw { get; }

    public RetainerOrganizationService RetainerOrganization { get; }

    public RetainerSwapService RetainerSwap { get; }

    public BellInteractService BellInteract { get; }

    internal IStockMateUiHost UiHost => this.uiHost;

    internal UiFontService UiFont { get; }

    internal BellQuickBarController BellQuickBar { get; }

    public bool IsAnyAutomationRunning => this.IsAnyOtherAutomationRunning();

    public bool IsAnyOtherAutomationRunning(object? excludeService = null)
    {
        var checkingBell = ReferenceEquals(excludeService, this.BellInteract);
        var allowIpcOwned = ReferenceEquals(excludeService, this.IpcWithdraw)
            || ReferenceEquals(excludeService, this.SaddleBagWithdraw)
            || ReferenceEquals(excludeService, this.RecipeRestock)
            || checkingBell;
        return (!checkingBell && this.BellInteract?.IsPending == true)
            || (!ReferenceEquals(excludeService, this.LocalInventory) && this.LocalInventory?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.BatchDisposal) && this.BatchDisposal?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.StackMerge) && this.StackMerge?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RecipeRestock)
                && (this.RecipeRestock?.IsRunning == true || (!checkingBell && this.RecipeRestock?.IsOpeningBell == true)))
            || (!ReferenceEquals(excludeService, this.SaddleBagWithdraw) && this.SaddleBagWithdraw?.IsRunning == true)
            || (!allowIpcOwned && this.IpcWithdraw?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RetainerOrganization) && this.RetainerOrganization?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RetainerSwap) && this.RetainerSwap?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RetainerAutoScan)
                && (this.RetainerAutoScan?.IsRunning == true || (!checkingBell && this.RetainerAutoScan?.IsOpeningBell == true)));
    }

    internal IDataManager DataManager { get; }

    public ITextureProvider TextureProvider { get; }

    public string VersionText { get; }

    public Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!this.shutdownCoordinator.TryBeginLoad(this.LoadCoreAsync, cancellationToken, out var task))
        {
            return Task.CompletedTask;
        }

        return task;
    }

    private async Task LoadCoreAsync(CancellationToken cancellationToken)
    {
        await this.uiHost.InitializeAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (this.shutdownCoordinator.IsShuttingDown)
        {
            return;
        }

        this.Knowledge.Start();
        this.log.Information($"[StockMate] 加载完成，附着侧边栏引擎：{this.uiHost.ActiveAttachedEngine}。");
    }

    public void PrintNotice(string message)
    {
        if (this.shutdownCoordinator.IsShuttingDown)
        {
            return;
        }

        this.chatGui.Print($"[StockMate] {message}");
    }

    internal WhitelistAddResult AddToWhitelist(
        IEnumerable<uint> itemIds,
        string groupId = BuiltInWhitelistGroups.DefaultGroupId,
        string? note = null)
    {
        var result = this.ManualOverrides.AddRangeToGroup(itemIds, groupId, note);
        if (result.Changed)
        {
            this.SaveConfiguration();
        }

        return result;
    }

    public void SaveConfiguration() => this.SaveConfiguration(userInitiated: true);

    private void SaveConfiguration(bool userInitiated, bool notifyMarket = true)
    {
        lock (this.configSaveLock)
        {
            this.Configuration.ApplyPolicy(this.Policy);
            if (notifyMarket && !this.shutdownCoordinator.IsShuttingDown)
            {
                this.Market.NotifyConfigurationChanged(this.Configuration.Market);
            }

            this.Configuration.ApplyManualOverrides(this.ManualOverrides);
            this.Configuration.ApplyOrganizationRules(this.OrganizationRules);
            this.configStore.Save(this.Configuration, userInitiated);
        }
    }

    public void ResetPolicyToDefaults()
    {
        if (this.shutdownCoordinator.IsShuttingDown)
        {
            return;
        }

        this.Policy.ResetToDefaults();
        this.SaveConfiguration();
        this.PrintNotice("已恢复默认材料评估规则。");
        this.log.Information($"[StockMate] 规则策略已恢复默认：{this.Policy.Describe()}");
    }

    private static readonly string[] DisposalWindows =
    [
        RetainerAddonHelper.SelectYesnoAddon, RetainerAddonHelper.ContextMenuAddon, RetainerAddonHelper.TalkAddon,
        RetainerAddonHelper.RetainerSellAddon, "RetainerSellList", RetainerAddonHelper.InventoryRetainerAddon,
        RetainerAddonHelper.InventoryRetainerLargeAddon, RetainerAddonHelper.InventoryBuddyAddon,
        RetainerAddonHelper.InventoryBuddy2Addon, RetainerAddonHelper.InventoryAddon,
        RetainerAddonHelper.InventoryLargeAddon, RetainerAddonHelper.InventoryExpansionAddon,
    ];

    private void DisposalWindowChanged(AddonEvent evt, AddonArgs args) =>
        this.BatchDisposal.OnWindowChanged(args.AddonName, evt == AddonEvent.PreRefresh,
            evt == AddonEvent.PreOpen, evt is AddonEvent.PreClose or AddonEvent.PreHide or AddonEvent.PreFinalize);

    private void UnregisterDisposalGuards()
    {
        this.ManualOverrides.Changed -= this.BatchDisposal.OnProtectionChanged;
        this.Configuration.AutoProtectionChanged -= this.BatchDisposal.OnProtectionChanged;
        this.addonLifecycle.UnregisterListener(this.DisposalWindowChanged);
    }

    // 同一编号可能再次用于同一格的新弹窗。重建、刷新和销毁时撤销已有的自动确认资格。
    private void LowerPromptChanged(AddonEvent _, AddonArgs args) => this.StackMerge.OnLowerPromptChanged();

    private void UnregisterMergeProtection()
    {
        this.ManualOverrides.Changed -= this.StackMerge.OnProtectionChanged;
        this.Configuration.AutoProtectionChanged -= this.StackMerge.OnProtectionChanged;
    }

    private void UnregisterLowerPrompt() => this.addonLifecycle.UnregisterListener(this.LowerPromptChanged);

    public ValueTask DisposeAsync()
    {
        LifecycleCleanupStep[] stopEntryPoints =
        [
            LifecycleCleanupStep.Sync("DisposalGuards", this.UnregisterDisposalGuards),
            LifecycleCleanupStep.Sync("UiBuilder.Draw", () => this.pluginInterface.UiBuilder.Draw -= this.DrawUi),
            LifecycleCleanupStep.Sync("UiBuilder.OpenConfigUi", () => this.pluginInterface.UiBuilder.OpenConfigUi -= this.OpenMainWindow),
            LifecycleCleanupStep.Sync("UiBuilder.OpenMainUi", () => this.pluginInterface.UiBuilder.OpenMainUi -= this.OpenMainWindow),
            LifecycleCleanupStep.Sync("CommandHandler", () => this.commandManager.RemoveHandler(CommandName)),
            LifecycleCleanupStep.Sync("StackMergeProtection", this.UnregisterMergeProtection),
            LifecycleCleanupStep.Sync("StackMergePrompt", this.UnregisterLowerPrompt),
            LifecycleCleanupStep.Sync("IpcProvider", () => this.ipcProvider.Dispose()),
            LifecycleCleanupStep.Sync("BagContextMenu", () => this.bagContextMenu.Dispose()),
        ];

        LifecycleCleanupStep[] teardownSteps =
        [
            // 先释放界面宿主与附着窗体，此时底层库存、知识索引与自动化服务均仍处于有效状态。
            LifecycleCleanupStep.Async("UiHost", () => this.uiHost.DisposeAsync()),
            LifecycleCleanupStep.Sync("UiFont", () => this.UiFont.Dispose()),
            LifecycleCleanupStep.Sync("BellQuickBarFlush", () =>
            {
                var hadPendingMove = this.BellQuickBar.HasPendingSave;
                this.BellQuickBar.Dispose();
                if (hadPendingMove)
                {
                    this.SaveConfiguration(userInitiated: true, notifyMarket: false);
                }
            }),
            LifecycleCleanupStep.Async("LocalInventory", () => this.LocalInventory.DisposeAsync()),
            LifecycleCleanupStep.Sync("IpcWithdraw", () => this.IpcWithdraw.Dispose()),
            // 依赖 BellInteract 与 Inventory 的自动化服务先于两者停止释放。
            LifecycleCleanupStep.Sync("RetainerSwap", () => this.RetainerSwap.Dispose()),
            LifecycleCleanupStep.Sync("RetainerOrganization", () => this.RetainerOrganization.Dispose()),
            LifecycleCleanupStep.Sync("SaddleBagWithdraw", () => this.SaddleBagWithdraw.Dispose()),
            LifecycleCleanupStep.Sync("RecipeRestock", () => this.RecipeRestock.Dispose()),
            LifecycleCleanupStep.Sync("StackMerge", () => this.StackMerge.Dispose()),
            LifecycleCleanupStep.Sync("BatchDisposal", () => this.BatchDisposal.Dispose()),
            LifecycleCleanupStep.Sync("RetainerAutoScan", () => this.RetainerAutoScan.Dispose()),
            LifecycleCleanupStep.Sync("BellInteract", () => this.BellInteract.Dispose()),
            LifecycleCleanupStep.Sync("SaveConfiguration", () => this.SaveConfiguration(userInitiated: false, notifyMarket: false)),
            LifecycleCleanupStep.Async("Market", () => this.Market.DisposeAsync()),
            LifecycleCleanupStep.Sync("Inventory", () => this.Inventory.Dispose()),
            LifecycleCleanupStep.Async("Knowledge", () => this.Knowledge.DisposeAsync()),
            LifecycleCleanupStep.Sync("UnloadLog", () => this.log.Information("[StockMate] 已卸载。")),
        ];

        return this.shutdownCoordinator.DisposeAsync(stopEntryPoints, teardownSteps);
    }

    private void DrawUi()
    {
        if (this.shutdownCoordinator.IsShuttingDown)
        {
            return;
        }

        this.UiFont.UpdateFrame();
        this.BellQuickBar.UpdateFrame();
        this.uiHost.DrawImGuiFrame();
    }

    private void OpenMainWindow()
    {
        if (this.shutdownCoordinator.IsShuttingDown)
        {
            return;
        }

        this.uiHost.OpenMainWindow();
    }

    private void OnCommand(string command, string arguments)
    {
        if (this.shutdownCoordinator.IsShuttingDown)
        {
            return;
        }

        var trimmed = arguments.Trim();
        if (trimmed.Length == 0)
        {
            this.uiHost.ToggleMainWindow();
            return;
        }

        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (parts[0].ToLowerInvariant())
        {
            case "status":
                this.PrintNotice($"{this.GetInterfaceStatus()} 市价查询{(this.Configuration.Market.Enabled ? "已开启" : "已关闭")}。当前材料评估规则：{this.Policy.Describe()}");
                this.PrintNotice(UiHelp);
                break;

            case "reset":
                this.ResetPolicyToDefaults();
                break;

            case "ui":
                this.HandleUiCommand(parts);
                break;

            default:
                this.PrintNotice(CommandHelp);
                break;
        }
    }

    private string GetInterfaceStatus()
    {
        var label = this.uiHost.ActiveAttachedEngine == UiRenderEngine.NativeAddonToolkit
            ? $"游戏原生界面（{NativeStyleCatalog.GetDisplayLabel(this.Configuration.NativeWindowStyle)}）"
            : "经典界面";
        return $"传唤铃快捷栏和制作笔记备料面板当前使用{label}。";
    }

    private void HandleUiCommand(string[] parts)
    {
        if (parts.Length == 1)
        {
            this.PrintNotice(this.GetInterfaceStatus());
            this.PrintNotice(UiHelp);
            return;
        }

        switch (parts[1].ToLowerInvariant())
        {
            case "native" or "atk":
                this.uiHost.SwitchAttachedEngine(UiRenderEngine.NativeAddonToolkit);
                this.PrintNotice("传唤铃快捷栏和制作笔记备料面板已设为游戏原生界面。");
                break;

            case "imgui" or "classic":
                this.uiHost.SwitchAttachedEngine(UiRenderEngine.ImGui);
                this.PrintNotice("传唤铃快捷栏和制作笔记备料面板已切换到经典界面。");
                break;

            case "style" when parts.Length >= 3:
                if (NativeStyleCatalog.TryParseCommandKeyword(parts[2], out var preset))
                {
                    this.uiHost.SwitchNativeStyle(preset);
                    this.PrintNotice($"游戏原生界面的风格已设为「{NativeStyleCatalog.GetDisplayLabel(preset)}」。");
                }
                else
                {
                    this.PrintNotice(StyleHelp);
                }

                break;

            default:
                this.PrintNotice(UiHelp);
                break;
        }
    }
}
