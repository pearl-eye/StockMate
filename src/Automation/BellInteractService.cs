using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace StockMate.Automation;

public sealed class BellInteractService : IDisposable
{
    private readonly IFramework framework;
    private readonly IObjectTable objects;
    private readonly IClientState clientState;
    private readonly IPlayerState playerState;
    private readonly IDataManager dataManager;
    private readonly IGameGui gameGui;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly Func<bool> isEnabled;
    private readonly Func<bool> isAnyAutomationRunning;
    private readonly BellSession session = new();
    private string? localBellName;
    private long nextPoll;
    private bool allowDuringAutomation;
    private bool overrideEnableActive;
    private bool disposed;

    public BellInteractService(
        IFramework framework,
        IObjectTable objects,
        IClientState clientState,
        IPlayerState playerState,
        IDataManager dataManager,
        IGameGui gameGui,
        ICondition condition,
        IPluginLog log,
        Func<bool> isEnabled,
        Func<bool> isAnyAutomationRunning)
    {
        this.framework = framework;
        this.objects = objects;
        this.clientState = clientState;
        this.playerState = playerState;
        this.dataManager = dataManager;
        this.gameGui = gameGui;
        this.condition = condition;
        this.log = log;
        this.isEnabled = isEnabled;
        this.isAnyAutomationRunning = isAnyAutomationRunning;
        framework.Update += this.OnUpdate;
    }

    public BellPhase Phase => this.session.Phase;
    public bool IsSearching => this.session.IsSearching;
    public bool IsPending => this.session.IsPending;
    public string StatusMessage => this.session.Message;
    public bool IsBellEngaged => this.condition[ConditionFlag.OccupiedSummoningBell]
        || this.Visible("RetainerList") || this.Visible("InventoryRetainer") || this.Visible("InventoryRetainerLarge");

    public bool TryStartAutoOpen(out string reason, bool allowWhenAutomationRunning = false, bool overrideEnabled = false)
    {
        reason = this.disposed ? "自动打开传唤铃的功能已关闭。" : this.IsPending ? "正在寻找或打开传唤铃。"
            : this.IsBellEngaged ? "传唤铃已打开。" : this.GetBlockingReason(allowWhenAutomationRunning, overrideEnabled);
        if (reason.Length != 0)
        {
            return false;
        }

        this.allowDuringAutomation = allowWhenAutomationRunning;
        this.overrideEnableActive = overrideEnabled;
        this.session.Start(Environment.TickCount64, this.playerState.ContentId, this.clientState.TerritoryType);
        this.nextPoll = 0;
        if (this.IsSearching)
        {
            return true;
        }

        this.allowDuringAutomation = false;
        this.overrideEnableActive = false;
        reason = this.StatusMessage;
        return false;
    }

    public void Stop(string reason = "")
    {
        this.allowDuringAutomation = false;
        this.overrideEnableActive = false;
        this.session.Stop(reason);
    }

    public void Dispose()
    {
        this.disposed = true;
        this.framework.Update -= this.OnUpdate;
        this.Stop();
    }

    private bool Visible(string name)
    {
        var addon = this.gameGui.GetAddonByName(name);
        return !addon.IsNull && addon.IsVisible;
    }

    private string GetBlockingReason(bool ignoreAutomationLock = false, bool ignoreEnableSetting = false)
    {
        if (!ignoreEnableSetting && !this.overrideEnableActive && !this.isEnabled()) return "自动打开传唤铃的功能已关闭。";
        if (!ignoreAutomationLock && !this.allowDuringAutomation && this.isAnyAutomationRunning()) return "请先停止其他自动任务。";
        if (!this.clientState.IsLoggedIn || !this.playerState.IsLoaded || this.objects.LocalPlayer == null)
            return "请等待角色加载完成。";
        if (this.condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51, ConditionFlag.LoggingOut))
            return "正在切换场景，请稍后重试。";
        if (this.clientState.IsGPosing || this.gameGui.GameUiHidden || this.clientState.IsPvP ||
           this.condition.Any(ConditionFlag.InCombat, ConditionFlag.Unconscious, ConditionFlag.WatchingCutscene,
               ConditionFlag.WatchingCutscene78, ConditionFlag.OccupiedInCutSceneEvent,
               ConditionFlag.Occupied, ConditionFlag.Occupied30, ConditionFlag.Occupied33,
               ConditionFlag.Occupied38, ConditionFlag.Occupied39, ConditionFlag.OccupiedInEvent,
               ConditionFlag.OccupiedInQuestEvent, ConditionFlag.TradeOpen, ConditionFlag.Casting,
               ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.Fishing, ConditionFlag.Jumping,
               ConditionFlag.UsingHousingFunctions, ConditionFlag.Mounted, ConditionFlag.InFlight,
               ConditionFlag.MountOrOrnamentTransition, ConditionFlag.Performing, ConditionFlag.MeldingMateria))
            return this.condition[ConditionFlag.InCombat] ? "请在战斗结束后打开传唤铃。" : "角色正忙，请结束当前操作后重试。";
        if (this.Visible("SelectYesno") || this.Visible("SelectString") || this.Visible("Talk") || this.Visible("SelectIconString"))
            return "请先关闭当前对话窗口。";

        return string.Empty;
    }

    private void OnUpdate(IFramework framework)
    {
        var now = Environment.TickCount64;
        if (this.disposed || now < this.nextPoll)
        {
            return;
        }

        this.nextPoll = now + (this.IsPending ? 150 : 500);
        try
        {
            this.Poll(now);
        }
        catch (Exception ex)
        {
            this.Stop("打开传唤铃失败，请靠近传唤铃后重试。");
            this.log.Error(ex, "[StockMate] 传唤铃交互失败");
        }
    }

    private unsafe void Poll(long now)
    {
        var owner = this.clientState.IsLoggedIn && this.playerState.IsLoaded ? this.playerState.ContentId : 0;
        var zone = this.clientState.TerritoryType;
        var engaged = owner != 0 && this.IsBellEngaged;
        var blocked = this.IsPending && !engaged ? this.GetBlockingReason() : string.Empty;
        if (!this.IsSearching || engaged || blocked.Length != 0)
        {
            this.session.Step(now, owner, zone, engaged, blocked, []);
            if (!this.IsPending)
            {
                this.allowDuringAutomation = false;
                this.overrideEnableActive = false;
            }

            return;
        }

        var self = this.objects.LocalPlayer;
        var events = EventFramework.Instance();
        if (events == null || self == null || self.Address == 0)
        {
            this.Stop("场景尚未加载完成，请稍后重试。");
            return;
        }

        this.localBellName ??= this.dataManager.GetExcelSheet<EObjName>()
            .GetRowOrDefault(2000401)?.Singular.ExtractText().Trim() ?? string.Empty;
        var candidates = new List<BellCandidate>();
        var bells = new List<IGameObject>();
        var origin = self.Position;
        foreach (var obj in this.objects)
        {
            if (obj.ObjectKind is not (ObjectKind.EventObj or ObjectKind.HousingEventObject)
                || obj.Address == 0 || !BellSession.IsBellName(obj.Name.TextValue, this.localBellName))
            {
                continue;
            }

            var targetable = obj.IsTargetable;
            var inRange = targetable && events->CheckInteractRange((NativeObject*)self.Address, (NativeObject*)obj.Address, 1, false);
            candidates.Add(new(bells.Count, Vector3.Distance(origin, obj.Position), targetable, inRange));
            bells.Add(obj);
        }

        var index = this.session.Step(now, owner, zone, false, string.Empty, candidates);
        if (index < 0)
        {
            return;
        }

        var bell = bells[index];
        var targets = TargetSystem.Instance();
        if (targets == null || this.GetBlockingReason().Length != 0 || this.IsBellEngaged
            || this.playerState.ContentId != owner || this.clientState.TerritoryType != zone
            || bell.Address == 0 || !bell.IsTargetable)
        {
            this.Stop("当前无法打开传唤铃，请稍后重试。");
            return;
        }

        targets->InteractWithObject((NativeObject*)bell.Address, true);
    }
}
