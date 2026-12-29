using StockMate.Market;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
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
    private readonly IPluginLog log;
    private readonly ConfigurationStore configStore;
    private readonly object configSaveLock = new();
    private readonly BagContextMenuService bagContextMenu;
    private readonly IStockMateUiHost uiHost;
    private readonly StockMateIpcProvider ipcProvider;

    private bool isDisposed;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IChatGui chatGui,
        IPluginLog log,
        IGameInventory gameInventory,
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
        this.log = log;
        this.TextureProvider = textureProvider;
        this.DataManager = dataManager;
        this.VersionText = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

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
        this.Inventory = new InventoryScanService(
            gameInventory,
            framework,
            clientState,
            playerState,
            dataManager,
            gameGui,
            log,
            store);
        var ownershipReader = new CharacterItemOwnershipReader(dataManager, gameInventory, this.Inventory);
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
            () => this.IsAnyOtherAutomationRunning(this.BellInteract));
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
            this.IsItemProtected);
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
            () => this.Configuration.EnableAutoBellInteract);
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
            this.BellInteract);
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
        this.LocalInventory = new LocalInventoryService(
            new LocalInventoryRuntime(framework, clientState, playerState, condition, gameGui, log, this.Inventory,
                () => this.IsAnyOtherAutomationRunning(this.LocalInventory)),
            this.PrintNotice, ex => log.Error(ex, "[StockMate] 刷新背包和鞍囊时出现异常。"));
        this.ipcProvider = new StockMateIpcProvider(
            pluginInterface,
            this,
            framework,
            gameInventory,
            log,
            ownershipReader,
            this.IpcWithdraw);

        var recipeNoteController = new RecipeNoteRestockController(
            this,
            gameGui,
            gameInventory,
            dataManager,
            pluginInterface);

        this.UiFont = new UiFontService(this.Configuration, pluginInterface.UiBuilder, log);
        this.BellQuickBar = new BellQuickBarController(this.Configuration, gameGui, this.SaveConfiguration);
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

        this.bagContextMenu = new BagContextMenuService(
            contextMenu, clientState, playerState, log, this,
            this.uiHost.OpenItemUsageModal, this.uiHost.LocateItemInPlayerBag);

        pluginInterface.UiBuilder.Draw += this.DrawUi;
        pluginInterface.UiBuilder.OpenConfigUi += this.OpenMainWindow;
        pluginInterface.UiBuilder.OpenMainUi += this.OpenMainWindow;

        commandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = CommandHelp,
        });

        log.Information($"[StockMate] 已构造：{this.Policy.Describe()}");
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

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await this.uiHost.InitializeAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        this.Knowledge.Start();
        this.log.Information($"[StockMate] 加载完成，附着侧边栏引擎：{this.uiHost.ActiveAttachedEngine}。");
    }

    public void PrintNotice(string message)
    {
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

    private void SaveConfiguration(bool userInitiated)
    {
        lock (this.configSaveLock)
        {
            this.Configuration.ApplyPolicy(this.Policy);
            this.Market.NotifyConfigurationChanged(this.Configuration.Market);
            this.Configuration.ApplyManualOverrides(this.ManualOverrides);
            this.Configuration.ApplyOrganizationRules(this.OrganizationRules);
            this.configStore.Save(this.Configuration, userInitiated);
        }
    }

    public void ResetPolicyToDefaults()
    {
        this.Policy.ResetToDefaults();
        this.SaveConfiguration();
        this.PrintNotice("已恢复默认材料评估规则。");
        this.log.Information($"[StockMate] 规则策略已恢复默认：{this.Policy.Describe()}");
    }

    public async ValueTask DisposeAsync()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.isDisposed = true;
        // 即使其他服务清理失败，退出卸载流程前也必须等待所有索引任务结束。
        await using var knowledge = this.Knowledge.ConfigureAwait(false);
        this.pluginInterface.UiBuilder.Draw -= this.DrawUi;
        this.pluginInterface.UiBuilder.OpenConfigUi -= this.OpenMainWindow;
        this.pluginInterface.UiBuilder.OpenMainUi -= this.OpenMainWindow;
        this.commandManager.RemoveHandler(CommandName);
        this.ipcProvider.Dispose();
        await this.LocalInventory.DisposeAsync().ConfigureAwait(false);
        this.IpcWithdraw.Dispose();
        this.bagContextMenu.Dispose();
        this.UiFont.Dispose();

        await this.uiHost.DisposeAsync().ConfigureAwait(false);

        this.RetainerSwap.Dispose();
        this.RetainerOrganization.Dispose();
        this.SaddleBagWithdraw.Dispose();
        this.RecipeRestock.Dispose();
        this.StackMerge.Dispose();
        this.BellInteract.Dispose();
        this.BatchDisposal.Dispose();
        this.RetainerAutoScan.Dispose();
        this.SaveConfiguration(userInitiated: false);
        await this.Market.DisposeAsync().ConfigureAwait(false);
        this.Inventory.Dispose();
        this.log.Information("[StockMate] 已卸载。");
    }

    private void DrawUi()
    {
        this.UiFont.UpdateFrame();
        this.BellQuickBar.UpdateFrame();
        this.uiHost.DrawImGuiFrame();
    }

    private void OpenMainWindow() => this.uiHost.OpenMainWindow();

    private void OnCommand(string command, string arguments)
    {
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
