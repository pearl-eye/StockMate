using System;

namespace StockMate.Automation;

// 只在 Framework 线程访问运行态。测试用相同的状态机模拟窗口延迟、手动接管和切换失败。
internal interface IOrganizationWindowRuntime
{
    LocalInventorySession Session { get; }
    string BlockReason { get; }
    bool Unlocked { get; }
    bool Premium { get; }
    bool AutoBell { get; }
    bool BellOpen { get; }
    bool BellPending { get; }
    bool BellInteractionSent { get; }
    bool BellCoolingDown { get; }
    string BellMessage { get; }
    InventoryWindow List { get; }
    ulong ActiveRetainer { get; }
    InventoryWindowState Saddle { get; }
    InventoryWindowState Bag { get; }
    bool CanShowSaddle { get; }

    bool CanAct(DateTime now);
    nint FindBell(nint required, bool preview);
    bool StartBell(nint address, bool resume, out string reason);
    void StopBell();
    bool ReturnToList(ulong id, DateTime now, bool begin, out string error);
    void CloseList(DateTime now);
    bool SetSaddleOpen(bool open, DateTime now);
    bool ReadSaddle(bool premium);
    bool RestoreTab(bool saddle, InventoryWindow original, InventoryWindow current);
    bool ShowBag();
}

internal sealed partial class OrganizationWindows(IOrganizationWindowRuntime game)
{
    private enum Mode { Closed, Saddle, Bell }
    private enum Phase { Idle, ClosingList, OpeningBell, SwitchingSaddle }

    private const int TimeoutMs = 15000;
    private LocalInventorySession session;
    private bool needBell;
    private bool needSaddle;
    private bool premium;
    private nint bellAddress;
    private Mode original;
    private Mode current;
    private Phase phase;
    private InventoryWindow originalSaddle;
    private InventoryWindow originalBag;
    private InventoryWindow saddle;
    private InventoryWindow bag;
    private InventoryWindow list;
    private ulong initialRetainer;
    private DateTime entered;
    private DateTime stableSince;
    private DateTime nextRead;
    private SaddleBagWindowGate? gate;
    private bool actionSent;
    private bool saddleAgentSeen;
    private bool listClosed;
    private bool returning;
    private bool saddleLoaded;
    private bool restoreBag;
    private bool showBagSent;
    private bool saddleTabSent;
    private bool bagTabSent;
    private DateTime restoreStarted;

    internal bool CanStart(bool needBell, bool needSaddle, bool premium, out string reason)
    {
        var session = game.Session;
        reason = session.Owner == 0 || session.Territory == 0 ? "请等待角色和地图加载完成。"
            : game.BellPending ? "请等待传唤铃操作结束。"
            : game.BlockReason;
        if (reason.Length > 0)
        {
            return false;
        }

        var bell = game.BellOpen;
        var window = game.Saddle;
        if ((bell && window.Open) || window.MultipleVisible || game.Bag.MultipleVisible
            || (window.Open && (!window.Ready || !window.AgentActive || !window.CanHide)))
        {
            reason = "请等待雇员或鞍囊窗口切换完成。";
            return false;
        }

        if (needSaddle && !this.CanUseSaddle(premium, out reason))
        {
            return false;
        }

        if (needBell && !bell && !game.AutoBell)
        {
            reason = "请先使用传唤铃，或开启自动打开传唤铃。";
            return false;
        }

        // 仅整理背包和鞍囊时不寻找传唤铃。已打开的列表若要临时退出，应能在最后恢复。
        if (((needBell && !bell) || (needSaddle && bell)) && game.FindBell(0, preview: true) == 0)
        {
            reason = "请靠近可用的传唤铃后再开始整理。";
            return false;
        }

        return true;
    }

    internal void Begin(bool needBell, bool needSaddle, bool premium)
    {
        this.Reset();
        this.session = game.Session;
        this.needBell = needBell;
        this.needSaddle = needSaddle;
        this.premium = premium;
        this.saddle = this.originalSaddle = game.Saddle.Window;
        this.original = this.current = game.BellOpen ? Mode.Bell : this.saddle != default ? Mode.Saddle : Mode.Closed;
        this.originalBag = this.original != Mode.Bell ? game.Bag.Window : default;
        this.bag = this.originalBag;
        this.initialRetainer = this.original == Mode.Bell && game.List == default ? game.ActiveRetainer : 0;
        this.bellAddress = (needBell || this.original == Mode.Bell) && (needSaddle || this.original != Mode.Bell)
            ? game.FindBell(0, preview: false) : 0;
    }

    internal bool CanExtend(bool needBell, bool needSaddle, bool premium, out string reason)
    {
        if (!this.Check(out reason) || (needSaddle && !this.CanUseSaddle(premium, out reason)))
        {
            return false;
        }

        if (((needBell && !game.BellOpen) || (needSaddle && game.BellOpen)) && !this.CanReachBell(out reason))
        {
            return false;
        }

        if (premium && !this.premium)
        {
            this.saddleLoaded = false;
        }

        this.needBell |= needBell;
        this.needSaddle |= needSaddle;
        this.premium |= premium;
        return true;
    }

    internal bool CanReachBell(out string reason)
    {
        if (this.original != Mode.Bell && !game.AutoBell)
        {
            reason = "自动打开传唤铃已关闭。";
            return false;
        }

        var address = game.FindBell(this.bellAddress, preview: false);
        if (address == 0)
        {
            reason = "已离开传唤铃的交互范围，请靠近后重试。";
            return false;
        }

        this.bellAddress = address;
        reason = string.Empty;
        return true;
    }

    private bool CanUseSaddle(bool premium, out string reason)
    {
        reason = !game.Unlocked ? "尚未解锁陆行鸟鞍囊或角色尚未就绪。"
            : premium && !game.Premium ? "高级陆行鸟鞍囊未开通或权限已变化。"
            : string.Empty;
        return reason.Length == 0;
    }

    internal bool Check(out string reason)
    {
        reason = game.Session != this.session ? "角色或地图已切换，已停止整理。" : game.BlockReason;
        if (reason.Length != 0 || (this.restoreStarted == default && this.needSaddle && !this.CanUseSaddle(this.premium, out reason)))
        {
            return false;
        }

        var state = game.Saddle;
        var closing = this.gate is { IsOpenTarget: false } && this.actionSent;
        var opening = this.gate is { IsOpenTarget: true } && this.actionSent;
        if (opening)
        {
            this.saddleAgentSeen |= state.AgentActive;
            if (this.saddle == default && state.Visible)
            {
                this.saddle = state.Window;
            }
        }

        if (this.saddleTabSent && state.Window.TabIndex == this.originalSaddle.TabIndex)
        {
            this.saddle = this.saddle with { TabIndex = this.originalSaddle.TabIndex };
        }

        if (state.MultipleVisible || (opening && this.saddleAgentSeen && !state.AgentActive)
            || (state.Visible && this.saddle != default && !this.saddle.Matches(state.Window))
            || (this.saddle != default && !state.Visible && !closing))
        {
            reason = "鞍囊窗口已关闭或切换，请重新开始整理。";
            return false;
        }

        if (this.current == Mode.Saddle && !closing)
        {
            if (!state.Ready || !state.AgentActive || !state.CanHide || game.BellOpen)
            {
                reason = "鞍囊窗口状态发生变化，已停止整理。";
                return false;
            }

            var bag = game.Bag;
            if (this.bagTabSent && bag.Window.TabIndex == this.originalBag.TabIndex)
            {
                this.bag = this.bag with { TabIndex = this.originalBag.TabIndex };
            }

            if (bag.MultipleVisible || (this.bag != default && !this.bag.Matches(bag.Window)))
            {
                reason = "背包已关闭或切换，已停止整理。";
                return false;
            }

            if (this.bag == default && bag.Ready)
            {
                this.bag = bag.Window;
            }
        }

        if (this.current != Mode.Saddle && state.Open && !opening)
        {
            reason = "检测到其他鞍囊操作，已停止整理。";
            return false;
        }

        // 背包可能随鞍囊或雇员仓库一起收起。只恢复会话开始前存在且由本次窗口切换收起的背包。
        if (this.originalBag != default && !this.restoreBag && this.current != Mode.Saddle && !game.Bag.Visible)
        {
            if (this.current == Mode.Bell || (this.phase == Phase.OpeningBell && this.actionSent))
            {
                this.restoreBag = true;
            }
            else
            {
                reason = "背包已关闭，已停止整理。";
                return false;
            }
        }

        if (this.current == Mode.Bell && !game.BellOpen && !(this.phase == Phase.ClosingList && this.actionSent))
        {
            reason = "传唤铃已关闭，已停止整理。";
            return false;
        }

        if (this.current == Mode.Closed && game.BellOpen
            && !(this.phase == Phase.OpeningBell && this.actionSent && game.BellInteractionSent))
        {
            reason = "检测到其他雇员操作，已停止整理。";
            return false;
        }

        return true;
    }

    internal bool Ensure(bool saddle, DateTime now, out string step, out string error)
    {
        step = string.Empty;
        if (saddle ? !this.needSaddle : !this.needBell)
        {
            error = "尚未确认目标仓库可以使用。";
            return false;
        }

        return this.SwitchTo(saddle ? Mode.Saddle : Mode.Bell, now, out step, out error);
    }

    private bool SwitchTo(Mode target, DateTime now, out string step, out string error)
    {
        step = "等待仓库窗口就绪";
        if (!this.Check(out error))
        {
            return false;
        }

        if (this.phase == Phase.Idle)
        {
            if (this.current == target && (target != Mode.Saddle || this.saddleLoaded || this.restoreStarted != default))
            {
                if (target == Mode.Bell)
                {
                    // 后续雇员访问及返回列表由分仓执行器管理。
                    this.initialRetainer = 0;
                }

                step = string.Empty;
                return true;
            }

            this.entered = now;
            this.actionSent = false;
            this.stableSince = default;
            this.list = default;
            this.listClosed = false;
            this.saddleAgentSeen = false;
            this.returning = false;
            if (this.current == Mode.Bell)
            {
                if ((this.original == Mode.Bell || this.needBell && this.restoreStarted == default)
                    && !this.CanReachBell(out error))
                {
                    return false;
                }

                this.phase = Phase.ClosingList;
            }
            else if (this.current == Mode.Saddle || target == Mode.Saddle)
            {
                this.phase = Phase.SwitchingSaddle;
                this.nextRead = now;
                this.gate = new(target == Mode.Saddle ? SaddleBagTarget.OpenSaddleBag : SaddleBagTarget.CloseSaddleBag,
                    this.session.Owner, this.session.Territory, now.Ticks / TimeSpan.TicksPerMillisecond, TimeoutMs);
            }
            else
            {
                this.phase = Phase.OpeningBell;
            }
        }

        if ((now - this.entered).TotalMilliseconds >= TimeoutMs)
        {
            error = this.phase == Phase.SwitchingSaddle ? "切换陆行鸟鞍囊超时。" : "切换传唤铃超时。";
            return false;
        }

        // 完成本次开关后下一帧再核对目标，处理关闭与打开之间的取消请求。
        switch (this.phase)
        {
            case Phase.ClosingList:
                this.CloseBell(now, out step, out error);
                break;
            case Phase.OpeningBell:
                this.OpenBell(now, out step, out error);
                break;
            case Phase.SwitchingSaddle:
                this.SwitchSaddle(now, out step, out error);
                break;
        }

        return false;
    }

    private void CloseBell(DateTime now, out string step, out string error)
    {
        step = "正在关闭传唤铃";
        error = string.Empty;
        if (this.actionSent)
        {
            var remaining = game.List;
            if (remaining != default && (remaining != this.list || this.listClosed))
            {
                error = "雇员列表已由玩家重新打开。";
                return;
            }

            this.listClosed = remaining == default;
            if (!game.BellOpen)
            {
                this.current = Mode.Closed;
                this.phase = Phase.Idle;
            }

            return;
        }

        if (this.initialRetainer != 0)
        {
            step = "正在返回雇员列表";
            if (!game.ReturnToList(this.initialRetainer, now, !this.returning, out error))
            {
                this.returning = true;
                return;
            }

            this.initialRetainer = 0;
            this.returning = false;
            if (this.restoreStarted != default && this.original == Mode.Bell)
            {
                this.phase = Phase.Idle;
                return;
            }
        }

        var currentList = game.List;
        if (this.list != default && this.list != currentList)
        {
            error = "雇员列表已关闭或切换。";
            return;
        }

        if (currentList == default)
        {
            step = "等待雇员列表就绪";
            return;
        }

        this.list = currentList;
        if (game.ActiveRetainer != 0)
        {
            if (this.stableSince != default)
            {
                error = "雇员操作已切换。";
            }

            return;
        }

        if (this.stableSince == default)
        {
            this.stableSince = now;
        }

        if ((now - this.stableSince).TotalMilliseconds >= 350 && game.CanAct(now))
        {
            this.actionSent = true;
            game.CloseList(now);
        }
    }

    private void OpenBell(DateTime now, out string step, out string error)
    {
        step = "正在打开传唤铃";
        error = string.Empty;
        if (!this.actionSent)
        {
            if (!game.CanAct(now) || game.BellCoolingDown || !this.CanReachBell(out error))
            {
                return;
            }

            this.actionSent = game.StartBell(this.bellAddress, this.original == Mode.Bell, out error);
            return;
        }

        var currentList = game.List;
        if (game.ActiveRetainer != 0 || (this.list != default && this.list != currentList))
        {
            error = "雇员界面已由玩家接管。";
            return;
        }

        this.list = currentList;
        if (game.BellPending)
        {
            return;
        }

        if (!game.BellOpen)
        {
            error = game.BellMessage.Length > 0 ? game.BellMessage : "未能打开传唤铃。";
            return;
        }

        if (currentList != default)
        {
            this.current = Mode.Bell;
            this.phase = Phase.Idle;
        }
    }

    private void SwitchSaddle(DateTime now, out string step, out string error)
    {
        var gate = this.gate!;
        step = gate.StatusDescription;
        var state = game.Saddle;
        var blocked = !game.CanAct(now);
        if (gate.IsOpenTarget)
        {
            blocked |= state.Open ? !state.CanHide : !game.CanShowSaddle;
            if (state.Ready && (this.saddle == default || this.saddle.TabIndex < 0))
            {
                this.saddle = state.Window;
            }

            if (state.Ready && state.AgentActive && this.stableSince == default)
            {
                this.stableSince = now;
                this.nextRead = now.AddMilliseconds(250);
            }
        }
        else
        {
            blocked |= !this.actionSent && !state.CanHide;
            if (this.actionSent && this.originalBag != default && !game.Bag.Visible)
            {
                this.restoreBag = true;
            }
        }

        var loaded = false;
        if (gate.IsOpenTarget && this.restoreStarted != default)
        {
            // 取消时只等本次已发出的显示生效，库存未加载也可以安全收回窗口。
            loaded = state.Ready;
        }
        else if (gate.IsOpenTarget && !blocked && state.Ready && state.AgentActive && now >= this.nextRead)
        {
            this.nextRead = now.AddMilliseconds(150);
            loaded = game.ReadSaddle(this.premium);
        }

        var action = gate.Step(now.Ticks / TimeSpan.TicksPerMillisecond, this.session.Owner, this.session.Territory,
            game.BellOpen, state.Visible, state.AgentActive, loaded, blocked, out error);
        if (action is SaddleBagGateAction.ShowSaddleBag or SaddleBagGateAction.HideSaddleBag)
        {
            this.actionSent = game.SetSaddleOpen(gate.IsOpenTarget, now);
            if (!this.actionSent)
            {
                error = gate.IsOpenTarget ? "无法打开陆行鸟鞍囊。" : "无法关闭陆行鸟鞍囊。";
            }
            else if (gate.IsOpenTarget)
            {
                var after = game.Saddle;
                this.saddle = after.Window;
                this.saddleAgentSeen = after.AgentActive;
            }

            return;
        }

        if (action == SaddleBagGateAction.Ready)
        {
            this.current = gate.IsOpenTarget ? Mode.Saddle : Mode.Closed;
            this.saddleLoaded = gate.IsOpenTarget;
            this.saddle = state.Window;
            this.bag = gate.IsOpenTarget ? game.Bag.Window : default;
            this.phase = Phase.Idle;
            this.gate = null;
        }
    }

    // 传唤铃先收到下一帧的更新。点击停止时立即撤销本次尚未发出的交互，保留恢复原窗口的请求。
    internal void CancelPendingBell()
    {
        if (this.restoreStarted == default && this.phase == Phase.OpeningBell && this.actionSent
            && game.BellPending && !game.BellInteractionSent && !game.BellOpen)
        {
            game.StopBell();
            this.actionSent = false;
        }
    }

    internal bool Restore(DateTime now, out string step, out string error)
    {
        if (this.restoreStarted == default)
        {
            this.CancelPendingBell();
            this.restoreStarted = now;
            if (!this.actionSent && !this.returning)
            {
                this.gate = null;
                this.phase = Phase.Idle;
            }
        }

        if ((now - this.restoreStarted).TotalMilliseconds >= TimeoutMs)
        {
            step = string.Empty;
            error = "恢复仓库窗口超时，请检查背包和鞍囊。";
            return false;
        }

        if (!this.SwitchTo(this.original, now, out step, out error))
        {
            return false;
        }

        step = "正在恢复原有窗口";
        if (this.originalSaddle != default && this.saddle.Layout != this.originalSaddle.Layout)
        {
            error = "鞍囊界面已切换，请手动检查。";
            return false;
        }

        if (this.originalSaddle.TabIndex >= 0 && this.originalSaddle != default && this.saddle.TabIndex != this.originalSaddle.TabIndex)
        {
            if (!this.saddleTabSent && game.CanAct(now))
            {
                this.saddleTabSent = game.RestoreTab(true, this.originalSaddle, this.saddle);
                if (!this.saddleTabSent)
                {
                    error = "未能恢复原鞍囊页签。";
                }
            }

            return false;
        }

        if (!this.restoreBag)
        {
            return true;
        }

        var bag = game.Bag;
        if (!bag.Open && !this.showBagSent && game.CanAct(now))
        {
            this.showBagSent = game.ShowBag();
            if (!this.showBagSent)
            {
                error = "未能恢复原背包窗口。";
            }
        }

        if (!bag.Ready)
        {
            return false;
        }

        if (bag.Window.Layout != this.originalBag.Layout
            || (this.bagTabSent && !this.bag.Matches(bag.Window with { TabIndex = -1 })))
        {
            error = "背包界面已切换，请手动检查。";
            return false;
        }

        if (this.originalBag.TabIndex >= 0 && bag.Window.TabIndex != this.originalBag.TabIndex)
        {
            if (!this.bagTabSent && game.CanAct(now))
            {
                this.bagTabSent = game.RestoreTab(false, this.originalBag, bag.Window);
                if (!this.bagTabSent)
                {
                    error = "未能恢复原背包页签。";
                }
                else
                {
                    this.bag = bag.Window;
                }
            }

            return false;
        }

        return true;
    }

    internal void Reset()
    {
        if (this.phase == Phase.OpeningBell && this.actionSent && game.BellPending)
        {
            game.StopBell();
        }

        this.phase = Phase.Idle;
        this.gate = null;
        this.actionSent = this.returning = this.saddleLoaded = false;
        this.restoreBag = this.showBagSent = this.saddleTabSent = this.bagTabSent = false;
        this.restoreStarted = default;
    }
}
