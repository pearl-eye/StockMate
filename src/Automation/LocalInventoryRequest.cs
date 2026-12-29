using System;
using StockMate.Inventory;
using StockMate.Ipc;

namespace StockMate.Automation;

/// <summary>主动刷新和 Ensure 缺少鞍囊数据时共用的读取、重试与窗口恢复流程。</summary>
internal sealed class LocalInventoryRequest
{
    private const int StageTimeoutMs = 8000;
    private const int TotalTimeoutMs = 20000;
    private const int CloseTimeoutMs = 2000;
    private const int ReadIntervalMs = 150;
    private const int OpenDelayMs = 250;
    private const int BagTransitionMs = 500;

    private readonly ILocalInventoryRuntime game;
    private readonly long started;
    private readonly LocalInventoryWindow bag;
    private readonly LocalInventoryWindow saddle;
    private long deadline;
    private long nextRead;
    private long? closeDeadline;
    private long? bagHiddenSince;
    private bool readingSaddle;
    private bool verified;
    private bool unlocked;
    private bool premium;
    private string result = "";
    private string message = "";

    internal LocalInventoryRequest(ILocalInventoryRuntime game, LocalInventorySession session, string id)
    {
        this.game = game;
        this.Session = session;
        this.started = game.Now;
        this.deadline = this.started + StageTimeoutMs;
        this.IsRefresh = id.Length > 0;
        this.bag = new(false, this.ReadBagWindow(this.started));
        this.saddle = new(true, game.GetWindow(true));
        this.Status = IpcLocalInventoryStatus.Empty(id, "Pending", "") with { IsRunning = true, Step = "等待开始" };
    }

    internal LocalInventorySession Session { get; }
    internal bool IsRefresh { get; }
    internal bool Cancelled => this.result == "Cancelled";
    internal IpcLocalInventoryStatus Status { get; private set; }

    internal bool OpenForEnsure()
    {
        this.readingSaddle = true;
        this.nextRead = this.started + OpenDelayMs;
        return this.saddle.MayOpen && this.saddle.Show(this.game);
    }

    internal bool Cancel()
    {
        if (!this.Status.IsRunning || this.Cancelled)
        {
            return false;
        }

        this.Finish("Cancelled", "已停止刷新库存。");
        return true;
    }

    internal void Step()
    {
        var now = this.game.Now;
        var session = this.game.Session;
        if (session.Owner != this.Session.Owner || session.StartedUtc != this.Session.StartedUtc)
        {
            this.Complete("CharacterChanged", "角色已切换或离线，已停止刷新库存。");
            return;
        }

        if (session.Territory != this.Session.Territory || this.game.ChangingArea)
        {
            this.Complete("Interrupted", "正在切换地图或退出游戏，已停止刷新库存。");
            return;
        }

        var bagState = this.ReadBagWindow(now);
        var saddleState = this.game.GetWindow(true);
        if (this.saddle.HideSent && this.saddle.NeedsClose && !saddleState.Visible
            && !bagState.Visible && !this.bag.HideSent && !this.bag.RestoreOriginal)
        {
            this.bag.ClosedWithSaddleBag();
        }

        var bagUnchanged = this.bag.Observe(bagState);
        var saddleUnchanged = this.saddle.Observe(saddleState);
        var block = this.game.BlockReason;
        if ((!bagUnchanged || !saddleUnchanged) && !this.Cancelled)
        {
            this.Finish("Interrupted", $"玩家已关闭或切换{(!bagUnchanged ? "背包" : "鞍囊")}窗口。");
        }
        else if ((this.closeDeadline == null || this.result == "Ready") && (block.Length > 0 || this.game.OtherRunning))
        {
            this.Finish("Interrupted", block.Length > 0 ? block : "其他自动任务已启动，已停止刷新库存。");
        }

        if (this.closeDeadline == null)
        {
            if (now >= this.deadline || now - this.started >= TotalTimeoutMs - CloseTimeoutMs)
            {
                this.FailRead("TimedOut", $"刷新库存超时。{this.WaitReason()}");
            }
            else if (now >= this.nextRead && !this.game.PendingOperations)
            {
                this.Read(now, bagState, saddleState);
            }
        }

        if (this.closeDeadline != null)
        {
            this.Restore(now, bagState, saddleState, block);
        }
    }

    private InventoryWindowState ReadBagWindow(long now)
    {
        if (!this.IsRefresh)
        {
            return default;
        }

        var state = this.game.GetWindow(false);
        if (!state.AgentActive || state.Visible)
        {
            this.bagHiddenSince = null;
            return state;
        }

        // 背包窗口出现前和消失后，Agent 仍可能处于活动状态。短暂等待后以实际可见的窗口为准。
        this.bagHiddenSince ??= now;
        return now - this.bagHiddenSince.Value < BagTransitionMs ? state : default;
    }

    private void Read(long now, InventoryWindowState bagState, InventoryWindowState saddleState)
    {
        this.nextRead = now + ReadIntervalMs;
        var pending = this.game.PendingScopes;
        if (this.IsRefresh && (!this.readingSaddle || (pending & InventoryRefreshScopes.PlayerBag) != 0))
        {
            if (!this.WaitForWindow(this.bag, bagState, "背包"))
            {
                return;
            }

            var bagResult = this.Capture(InventoryScope.PlayerBag, this.Status.PlayerBag);
            this.Status = this.Status with { PlayerBag = bagResult };
            if (bagResult.Status != "Ready")
            {
                return;
            }

            if (!this.readingSaddle)
            {
                this.deadline = now + StageTimeoutMs;
                this.readingSaddle = true;
            }

            this.verified = false;
        }

        if (this.game.Unlocked is not { } unlocked)
        {
            this.Progress("等待确认鞍囊解锁状态");
            return;
        }

        this.unlocked = unlocked;
        if (!unlocked)
        {
            if (!this.IsRefresh)
            {
                this.FailRead("Failed", "尚未解锁陆行鸟鞍囊。");
                return;
            }

            this.Status = this.Status with
            {
                SaddleBag = Skip("未解锁陆行鸟鞍囊。"),
                PremiumSaddleBag = Skip("未解锁陆行鸟鞍囊。"),
            };
        }
        else
        {
            if (!this.WaitForWindow(this.saddle, saddleState, "鞍囊"))
            {
                return;
            }

            if (this.Status.SaddleBag.Status != "Ready" || (pending & InventoryRefreshScopes.SaddleBag) != 0)
            {
                this.verified = false;
                this.Status = this.Status with { SaddleBag = this.Capture(InventoryScope.SaddleBag, this.Status.SaddleBag) };
            }

            if (this.game.Premium is not { } premium)
            {
                this.Progress("等待确认高级鞍囊权限");
                return;
            }

            this.premium = premium;
            if (!premium)
            {
                this.Status = this.Status with { PremiumSaddleBag = Skip("未开通高级陆行鸟鞍囊。") };
            }
            else if (this.Status.PremiumSaddleBag.Status != "Ready" || (pending & InventoryRefreshScopes.PremiumSaddleBag) != 0)
            {
                this.verified = false;
                this.Status = this.Status with
                {
                    PremiumSaddleBag = this.Capture(InventoryScope.PremiumSaddleBag, this.Status.PremiumSaddleBag),
                };
            }

            if (this.Status.SaddleBag.Status != "Ready" || (premium && this.Status.PremiumSaddleBag.Status != "Ready"))
            {
                this.Progress(this.Status.SaddleBag.Status != "Ready" ? "等待普通鞍囊数据" : "等待高级鞍囊数据");
                return;
            }
        }

        if (!this.IsRefresh)
        {
            this.Status = this.Status with { PlayerBag = this.Capture(InventoryScope.PlayerBag, this.Status.PlayerBag) };
            if (this.Status.PlayerBag.Status != "Ready")
            {
                return;
            }
        }

        // 等待可能晚于原生读取到达的 InventoryChanged，仅读取期间发生变化的类别。
        this.Progress("核对库存");
        if (!this.game.IsCurrent(this.unlocked, this.premium))
        {
            this.verified = false;
            return;
        }

        if (!this.verified && this.IsRefresh)
        {
            this.verified = true;
            return;
        }

        this.Finish("Ready", this.unlocked ? "已刷新背包和鞍囊库存。" : "已刷新背包库存，鞍囊尚未解锁。");
    }

    private bool WaitForWindow(LocalInventoryWindow window, InventoryWindowState state, string name)
    {
        if (window.MayOpen)
        {
            if (!window.Show(this.game))
            {
                this.FailRead("Failed", $"游戏当前无法打开{name}窗口。");
                return false;
            }

            this.nextRead = this.game.Now + OpenDelayMs;
        }

        this.Progress(state.Ready ? $"等待{name}数据" : $"等待{name}窗口");
        return state.Ready && state.Window != default;
    }

    private IpcLocalInventoryScope Capture(InventoryScope scope, IpcLocalInventoryScope previous)
    {
        if (this.game.TryCapture(scope, out var reason))
        {
            return new("Ready", previous.TotalPages, previous.TotalPages, "");
        }

        return new("Waiting", 0, previous.TotalPages, reason);
    }

    private static IpcLocalInventoryScope Skip(string reason) => new("Skipped", 0, 2, reason);

    private void Progress(string step)
    {
        this.Status = this.Status with { Status = "Running", Step = step };
    }

    private string WaitReason()
    {
        if (this.game.PendingOperations)
        {
            return "游戏仍在处理库存操作。";
        }

        foreach (var scope in new[] { this.Status.PlayerBag, this.Status.SaddleBag, this.Status.PremiumSaddleBag })
        {
            if (scope.Status == "Waiting")
            {
                return scope.Message;
            }
        }

        return $"{this.Status.Step}未完成。";
    }

    private void FailRead(string failure, string reason)
    {
        var partial = this.Status.PlayerBag.Status == "Ready" || this.Status.SaddleBag.Status == "Ready"
            || this.Status.PremiumSaddleBag.Status == "Ready";
        this.Finish(partial ? "PartialFailure" : failure, reason);
    }

    private void Finish(string status, string reason)
    {
        this.result = status;
        this.message = reason;
        this.closeDeadline ??= Math.Min(this.game.Now + CloseTimeoutMs, this.started + TotalTimeoutMs);
        this.Status = this.Status with { Status = this.Cancelled ? "Cancelling" : "Running", Step = "恢复窗口" };
    }

    private void Restore(long now, InventoryWindowState bagState, InventoryWindowState saddleState, string block)
    {
        var done = this.saddle.Close(this.game, saddleState);
        if (done)
        {
            done = this.bag.RestoreOriginal
                ? block.Length == 0 && !this.game.PendingOperations && !this.bag.Changed
                    && this.bag.RestorePlayerBag(this.game, bagState)
                : this.bag.Close(this.game, bagState);
        }

        if (this.result == "Ready" && (this.bag.Changed || this.saddle.Changed))
        {
            this.Finish("Interrupted", "库存窗口已变化，无法确认窗口恢复。");
        }

        if (!done)
        {
            if (now >= this.closeDeadline)
            {
                // 即使鞍囊没有响应关闭指令，也尽量收起仍能确认归属的背包。
                this.bag.Close(this.game, bagState);
                this.Complete(this.result == "Ready" ? "TimedOut" : this.result,
                    (this.result == "Ready" ? "" : this.message) + "恢复库存窗口超时，请检查背包和鞍囊。");
            }

            return;
        }

        if (this.result == "Ready" && (this.game.Unlocked != this.unlocked || !this.game.IsCurrent(this.unlocked, this.premium)))
        {
            this.Complete("Interrupted", "恢复窗口期间库存或鞍囊权限发生变化，请重新刷新。");
            return;
        }

        this.Complete(this.result, this.message);
    }

    private void Complete(string status, string reason)
    {
        IpcLocalInventoryScope EndScope(IpcLocalInventoryScope scope) => scope.Status switch
        {
            "Ready" or "Skipped" => scope,
            "Waiting" => scope with { Status = "Failed" },
            _ => scope with { Message = reason },
        };

        this.Status = this.Status with
        {
            IsRunning = false,
            Status = status,
            Step = "已结束",
            Message = reason,
            PlayerBag = EndScope(this.Status.PlayerBag),
            SaddleBag = EndScope(this.Status.SaddleBag),
            PremiumSaddleBag = EndScope(this.Status.PremiumSaddleBag),
        };
    }

    internal void OnError()
    {
        const string error = "读取或恢复库存窗口时出现异常，请查看插件日志。";
        if (this.closeDeadline == null)
        {
            this.FailRead("Failed", error);
        }
        else
        {
            this.Complete("Failed", error);
        }
    }
}
