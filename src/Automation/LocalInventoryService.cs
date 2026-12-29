using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StockMate.Inventory;
using StockMate.Ipc;

namespace StockMate.Automation;

internal readonly record struct LocalInventorySession(ulong Owner, uint Territory, DateTime StartedUtc);

// 所有游戏接口和状态变更都在 Framework 线程调用。
internal interface ILocalInventoryRuntime
{
    long Now { get; }
    LocalInventorySession Session { get; }
    bool OtherRunning { get; }
    string BlockReason { get; }
    bool ChangingArea { get; }
    bool PendingOperations { get; }
    bool? Unlocked { get; }
    bool? Premium { get; }
    InventoryRefreshScopes PendingScopes { get; }

    bool IsCurrent(bool unlocked, bool premium);
    bool TryCapture(InventoryScope scope, out string reason);
    bool TryEnsureSaddleBags(bool premium);
    InventoryWindowState GetWindow(bool saddleBag);
    bool Show(bool saddleBag);
    bool Hide(bool saddleBag);
    bool RestoreTab(InventoryWindow original, InventoryWindow current);
    void Watch(Action? update, bool suspendPassiveScan);
    Task RunCleanup(Func<bool> step);
}

internal sealed class LocalInventoryService(
    ILocalInventoryRuntime game,
    Action<string> notice,
    Action<Exception> logError) : IAsyncDisposable
{
    private const int HistoryLimit = 32;
    private readonly Queue<(LocalInventorySession Session, IpcLocalInventoryStatus Result)> history = new();
    private LocalInventoryRequest? request;
    private DateTime? ensureFailure;
    private bool disposed;

    internal bool IsRunning => this.request != null;

    internal bool? SaddleBagUnlocked => game.Unlocked;

    internal IpcLocalInventoryStatus? ActiveRefresh =>
        this.request is { IsRefresh: true } active ? active.Status : null;

    internal IpcLocalInventoryStart StartRefresh()
    {
        if (this.disposed || this.IsRunning || game.OtherRunning)
        {
            return new(false, "", "Busy", "请等待其他自动任务结束。");
        }

        var session = game.Session;
        if (session.Owner == 0)
        {
            return new(false, "", "NotReady", "请登录角色并等待库存加载完成。");
        }

        if (game.BlockReason is { Length: > 0 } reason)
        {
            return new(false, "", "Blocked", reason);
        }

        var id = Guid.NewGuid().ToString("N");
        this.Begin(new LocalInventoryRequest(game, session, id));
        return new(true, id, "Pending", "正在等待刷新库存。");
    }

    internal IpcLocalInventoryStatus GetRefreshStatus(string? id)
    {
        if (this.ActiveRefresh is { } active && active.RequestId == id)
        {
            return active;
        }

        foreach (var (session, result) in this.history)
        {
            if (result.RequestId == id)
            {
                // 避免调用方把上一次登录的 Ready 当成当前角色可以查询的结果。
                return result.Status == "Ready" && !SameCharacter(session, game.Session)
                    ? result with { Status = "CharacterChanged", Message = "角色已切换或离线，请重新刷新。" }
                    : result;
            }
        }

        return IpcLocalInventoryStatus.Empty(id ?? "", "NotFound", "请求编号无效或记录已过期。");
    }

    internal bool CancelRefresh(string? id)
    {
        if (this.ActiveRefresh is not { } active || active.RequestId != id || !this.request!.Cancel())
        {
            return false;
        }

        this.Advance();
        return true;
    }

    internal string Ensure()
    {
        if (this.disposed || this.request is { IsRefresh: true })
        {
            return "Busy";
        }

        if (this.request is { } active)
        {
            this.Advance();
            if (this.IsRunning)
            {
                return "Pending";
            }

            if (!active.Cancelled && SameCharacter(active.Session, game.Session))
            {
                this.ensureFailure = null;
                return active.Status.Status == "Ready" ? "Ready" : "Failed";
            }
        }

        var session = game.Session;
        if (this.ensureFailure == session.StartedUtc)
        {
            this.ensureFailure = null;
            return "Failed";
        }

        if (session.Owner == 0 || game.OtherRunning || !game.TryCapture(InventoryScope.PlayerBag, out _)
            || game.Premium is not { } premium || game.Unlocked is not { } unlocked)
        {
            return "Busy";
        }

        if (!unlocked)
        {
            return "Unavailable";
        }

        if (game.TryEnsureSaddleBags(premium))
        {
            return "Ready";
        }

        if (game.BlockReason.Length > 0 || game.GetWindow(true).Open)
        {
            return "Busy";
        }

        var pending = new LocalInventoryRequest(game, session, "");
        if (!pending.OpenForEnsure())
        {
            return "Failed";
        }

        this.Begin(pending);
        return "Pending";
    }

    // 旧 IPC 没有请求编号，只拥有 Ensure 发起的补读。
    internal void Cancel()
    {
        this.ensureFailure = null;
        if (this.request is { IsRefresh: false } active && active.Cancel())
        {
            this.Advance();
        }
    }

    public async ValueTask DisposeAsync()
    {
        this.disposed = true;
        if (this.request is not { } active)
        {
            return;
        }

        try
        {
            await game.RunCleanup(() =>
            {
                active.Cancel();
                active.Step();
                return !active.Status.IsRunning;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logError(ex);
        }
        finally
        {
            this.request = null;
            game.Watch(null, false);
        }
    }

    private static bool SameCharacter(LocalInventorySession a, LocalInventorySession b) =>
        a.Owner == b.Owner && a.StartedUtc == b.StartedUtc;

    private void Begin(LocalInventoryRequest active)
    {
        this.request = active;
        game.Watch(this.Advance, active.IsRefresh);
    }

    private void Advance()
    {
        if (this.disposed || this.request is not { } active)
        {
            return;
        }

        try
        {
            active.Step();
        }
        catch (Exception ex)
        {
            logError(ex);
            active.OnError();
        }

        if (active.Status.IsRunning)
        {
            return;
        }

        this.request = null;
        game.Watch(null, false);
        if (active.IsRefresh)
        {
            if (this.history.Count == HistoryLimit)
            {
                this.history.Dequeue();
            }

            this.history.Enqueue((active.Session, active.Status));
            notice(active.Status.Message);
        }
        else if (!active.Cancelled && active.Status.Status != "Ready")
        {
            this.ensureFailure = active.Session.StartedUtc;
        }
    }
}
