using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using StockMate.Achievements;
using StockMate.Automation;
using StockMate.Inventory;
using StockMate.Knowledge;
using StockMate.Rules;
using StockMate.Windows;

namespace StockMate;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/stockmate";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
    private readonly WindowSystem windowSystem = new("StockMate");
    private readonly BagContextMenuService bagContextMenu;
    private readonly BellQuickBarWindow bellQuickBar;
    private readonly RecipeNoteOverlay recipeNoteOverlay;
    private readonly MainWindow mainWindow;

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
        IObjectTable objectTable)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.chatGui = chatGui;
        this.log = log;
        this.TextureProvider = textureProvider;
        this.DataManager = dataManager;
        this.VersionText = typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

        this.Configuration = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        this.Configuration.Normalize();
        this.Policy = this.Configuration.CreatePolicy();
        this.ManualOverrides = this.Configuration.CreateManualOverrides();
        this.OrganizationRules = this.Configuration.CreateOrganizationStore();
        this.SaveConfiguration();

        var store = new InventoryCacheStore(pluginInterface.ConfigDirectory.FullName, log);
        this.Knowledge = new ItemKnowledgeService(dataManager, log, pluginInterface.ConfigDirectory.FullName);
        this.Inventory = new InventoryScanService(
            gameInventory,
            framework,
            clientState,
            playerState,
            dataManager,
            gameGui,
            log,
            store);
        this.AchievementArmoire = new AchievementArmoireService(
            dataManager,
            gameInventory,
            log,
            this.Inventory);
        this.RetainerAutoScan = new RetainerAutoScanService(
            framework,
            gameGui,
            condition,
            clientState,
            playerState,
            chatGui,
            log,
            this.Inventory);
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
            this.ManualOverrides.IsProtected);
        this.BellInteract = new BellInteractService(
            framework, objectTable, clientState, playerState, dataManager, gameGui, condition, log,
            () => this.Configuration.EnableAutoBellInteract,
            () => this.IsAnyOtherAutomationRunning(this.BellInteract));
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
            this.ManualOverrides.IsProtected,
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
            () => this.IsAnyOtherAutomationRunning(this.RetainerOrganization));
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

        this.mainWindow = new MainWindow(this);
        this.bagContextMenu = new BagContextMenuService(
            contextMenu, clientState, playerState, log, this,
            this.mainWindow.OpenItemUsageModal, this.mainWindow.LocateItemInPlayerBag);
        this.bellQuickBar = new BellQuickBarWindow(
            this, gameGui, this.mainWindow.OpenOrganizationBagReturn, this.OpenMainWindow);
        this.recipeNoteOverlay = new RecipeNoteOverlay(
            this, gameGui, gameInventory, dataManager, pluginInterface, this.OpenMainWindow);
        this.windowSystem.AddWindow(this.mainWindow);
        pluginInterface.UiBuilder.Draw += this.DrawUi;
        pluginInterface.UiBuilder.OpenConfigUi += this.OpenMainWindow;
        pluginInterface.UiBuilder.OpenMainUi += this.OpenMainWindow;

        commandManager.AddHandler(CommandName, new CommandInfo(this.OnCommand)
        {
            HelpMessage = "打开或关闭主窗口；/stockmate status 在聊天栏查看当前规则策略；/stockmate reset 恢复并保存默认规则策略。",
        });

        log.Information($"[StockMate] 已加载：{this.Policy.Describe()}");
    }

    public Configuration Configuration { get; }

    public RulePolicy Policy { get; private set; }

    public ManualOverrideStore ManualOverrides { get; }

    public RetainerOrganizationStore OrganizationRules { get; }

    public InventoryScanService Inventory { get; }

    public ItemKnowledgeService Knowledge { get; }

    public AchievementArmoireService AchievementArmoire { get; }

    public RetainerAutoScanService RetainerAutoScan { get; }

    public BatchDisposalService BatchDisposal { get; }

    public StackMergeService StackMerge { get; }

    public RecipeRestockService RecipeRestock { get; }

    public RetainerOrganizationService RetainerOrganization { get; }

    public RetainerSwapService RetainerSwap { get; }

    public BellInteractService BellInteract { get; }

    public bool IsAnyAutomationRunning => this.IsAnyOtherAutomationRunning();

    public bool IsAnyOtherAutomationRunning(object? excludeService = null)
        => (!ReferenceEquals(excludeService, this.BellInteract) && this.BellInteract?.IsPending == true)
            || (!ReferenceEquals(excludeService, this.BatchDisposal) && this.BatchDisposal?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.StackMerge) && this.StackMerge?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RecipeRestock) && this.RecipeRestock?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RetainerOrganization) && this.RetainerOrganization?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RetainerSwap) && this.RetainerSwap?.IsRunning == true)
            || (!ReferenceEquals(excludeService, this.RetainerAutoScan) && this.RetainerAutoScan?.IsRunning == true);

    internal IDataManager DataManager { get; }

    public ITextureProvider TextureProvider { get; }

    public string VersionText { get; }

    public void PrintNotice(string message)
    {
        this.chatGui.Print($"[StockMate] {message}");
    }

    public void SaveConfiguration()
    {
        this.Configuration.ApplyPolicy(this.Policy);
        this.Configuration.ApplyManualOverrides(this.ManualOverrides);
        this.Configuration.ApplyOrganizationRules(this.OrganizationRules);
        this.pluginInterface.SavePluginConfig(this.Configuration);
    }

    public void ResetPolicyToDefaults()
    {
        this.Policy.ResetToDefaults();
        this.SaveConfiguration();
        this.chatGui.Print($"[StockMate] 已恢复默认规则策略。{this.Policy.Describe()}");
        this.log.Information($"[StockMate] 规则策略已恢复默认：{this.Policy.Describe()}");
    }

    public void Dispose()
    {
        this.pluginInterface.UiBuilder.Draw -= this.DrawUi;
        this.bagContextMenu.Dispose();
        this.pluginInterface.UiBuilder.OpenConfigUi -= this.OpenMainWindow;
        this.pluginInterface.UiBuilder.OpenMainUi -= this.OpenMainWindow;
        this.windowSystem.RemoveAllWindows();
        this.RetainerSwap.Dispose();
        this.RetainerOrganization.Dispose();
        this.RecipeRestock.Dispose();
        this.StackMerge.Dispose();
        this.BellInteract.Dispose();
        this.BatchDisposal.Dispose();
        this.RetainerAutoScan.Dispose();
        this.Inventory.Dispose();
        this.Knowledge.Dispose();
        this.commandManager.RemoveHandler(CommandName);
        this.log.Information("[StockMate] 已卸载。");
    }

    private void DrawUi()
    {
        this.windowSystem.Draw();
        this.bellQuickBar.Draw();
        this.recipeNoteOverlay.Draw();
    }

    private void OpenMainWindow()
    {
        this.mainWindow.IsOpen = true;
        this.mainWindow.BringToFront();
    }

    private void OnCommand(string command, string arguments)
    {
        switch (arguments.Trim().ToLowerInvariant())
        {
            case "":
                this.mainWindow.Toggle();
                break;

            case "status":
                this.chatGui.Print($"[StockMate] {this.Policy.Describe()}");
                break;

            case "reset":
                this.ResetPolicyToDefaults();
                break;

            default:
                this.chatGui.Print("[StockMate] 用法：/stockmate 打开或关闭主窗口；/stockmate status 在聊天栏查看当前规则策略；/stockmate reset 恢复并保存默认规则策略。");
                break;
        }
    }
}
