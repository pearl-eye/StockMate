using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using StockMate.Presentation;
using StockMate.Ui;

namespace StockMate.NativeUi;

/// <summary>
/// AddonToolkit 原生附着 UI 后端唯一入口，实现 <see cref="INativeUiBackend"/>：
/// 仅管理附着在游戏原生窗口旁的「传唤铃快捷条（RetainerList）」与「制作笔记备料面板（RecipeNote）」，
/// 将全部 AddonToolkit 与 FFXIVClientStructs.Expansion 细节隔离在 StockMate.NativeUi 命名空间内。
/// </summary>
internal sealed class AddonToolkitUiBackend : INativeUiBackend
{
    private static readonly TimeSpan DisposeWaitTimeout = TimeSpan.FromSeconds(3);

    private readonly Plugin plugin;
    private readonly IStockMateUiHost uiHost;
    private readonly RecipeNoteRestockController recipeNoteController;
    private readonly Action<string> copyToClipboard;
    private readonly NativeUiLifecycleManager lifecycle;
    private readonly IPluginLog log;
    private readonly object stateLock = new();
    private readonly SemaphoreSlim rebuildGate = new(1, 1);
    private readonly CancellationTokenSource disposeCts = new();

    private NativeWindowStylePreset appliedStylePreset = NativeWindowStylePreset.Standard;
    private NativeWindowStylePreset desiredStylePreset = NativeWindowStylePreset.Standard;
    private bool isActive;
    private bool isRebuildingStyle;
    private bool isDisposed;
    private Task? activeRebuildTask;
    private Task? disposeTask;
    private BellQuickBarAddon? bellQuickBarAddon;
    private RecipeNoteAddon? recipeNoteAddon;

    public AddonToolkitUiBackend(
        Plugin plugin,
        IStockMateUiHost uiHost,
        RecipeNoteRestockController recipeNoteController,
        Action<string> copyToClipboard,
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        ISigScanner sigScanner,
        IPluginLog log)
    {
        this.plugin = plugin;
        this.uiHost = uiHost;
        this.recipeNoteController = recipeNoteController;
        this.copyToClipboard = copyToClipboard;
        this.log = log;
        this.lifecycle = new NativeUiLifecycleManager(pluginInterface, framework, sigScanner, log);
        this.appliedStylePreset = plugin.Configuration.NativeWindowStyle;
        this.desiredStylePreset = plugin.Configuration.NativeWindowStyle;
    }

    public bool IsReady => this.lifecycle.IsReady && !this.isDisposed;

    public bool IsBellQuickBarVisible => this.bellQuickBarAddon is { IsOpen: true };

    public bool IsRecipeNoteVisible => this.recipeNoteAddon is { IsOpen: true };

    public string? FailureReason => this.lifecycle.FailureReason;

    public async Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
    {
        if (this.isDisposed)
        {
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, this.disposeCts.Token);
        var token = linked.Token;

        var ok = await this.lifecycle.TryInitializeAsync(token).ConfigureAwait(false);
        if (!ok || this.isDisposed)
        {
            return false;
        }

        try
        {
            await this.lifecycle.RunOnMainThreadAsync(() =>
            {
                if (this.isDisposed || token.IsCancellationRequested)
                {
                    return;
                }

                this.EnsureAddonsCreatedOnMainThread();
            }, token).ConfigureAwait(false);

            if (this.isDisposed)
            {
                return false;
            }

            token.ThrowIfCancellationRequested();
            return this.IsReady;
        }
        catch (OperationCanceledException)
        {
            await this.RollbackAddonInitAsync(failureReason: null).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            this.log.Error(ex, "[StockMate][NativeUi] 创建原生附着窗体失败，正在回滚部分初始化状态。");
            await this.RollbackAddonInitAsync($"原生附着窗体创建异常：{ex.Message}").ConfigureAwait(false);
            return false;
        }
    }

    public void SetActive(bool active)
    {
        bool shouldRebuildForStyle;
        lock (this.stateLock)
        {
            if (this.isDisposed)
            {
                return;
            }

            this.isActive = active;
            shouldRebuildForStyle = active && this.IsReady && this.appliedStylePreset != this.desiredStylePreset;
        }

        if (!this.IsReady)
        {
            return;
        }

        this.lifecycle.EnqueueDeferred(() =>
        {
            if (this.isDisposed || !this.lifecycle.IsReady)
            {
                return;
            }

            bool rebuilding;
            lock (this.stateLock)
            {
                rebuilding = this.isRebuildingStyle;
            }

            if (active && !rebuilding)
            {
                this.EnsureAddonsCreatedOnMainThread();
            }

            this.bellQuickBarAddon?.SetActive(active);
            this.recipeNoteAddon?.SetActive(active);
        });

        if (shouldRebuildForStyle)
        {
            this.StartStyleRebuildIfNeeded();
        }
    }

    public void ApplyStylePreset(NativeWindowStylePreset preset)
    {
        bool shouldStartRebuild;
        lock (this.stateLock)
        {
            if (this.isDisposed)
            {
                return;
            }

            this.desiredStylePreset = preset;
            shouldStartRebuild = this.IsReady && this.isActive && this.appliedStylePreset != preset;
        }

        if (shouldStartRebuild)
        {
            this.StartStyleRebuildIfNeeded();
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (this.stateLock)
        {
            if (this.disposeTask is not null)
            {
                return new ValueTask(this.disposeTask);
            }

            this.isDisposed = true;
            this.isActive = false;
            var pendingRebuild = this.activeRebuildTask;
            this.disposeTask = this.DisposeCoreAsync(pendingRebuild);
            return new ValueTask(this.disposeTask);
        }
    }

    private async Task DisposeCoreAsync(Task? pendingRebuild)
    {
        try
        {
            await this.disposeCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
        }

        if (pendingRebuild is { IsCompleted: false })
        {
            try
            {
                await pendingRebuild.WaitAsync(DisposeWaitTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                this.log.Warning("[StockMate][NativeUi] 等待原生窗体风格重建退出超时，继续释放底层资源。");
            }
            catch (Exception)
            {
            }
        }

        this.bellQuickBarAddon = null;
        this.recipeNoteAddon = null;
        await this.lifecycle.DisposeAsync().ConfigureAwait(false);

        try
        {
            this.disposeCts.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private async Task RollbackAddonInitAsync(string? failureReason)
    {
        this.bellQuickBarAddon = null;
        this.recipeNoteAddon = null;
        if (!this.isDisposed)
        {
            await this.lifecycle.ResetAfterFailureAsync(failureReason).ConfigureAwait(false);
        }
    }

    private void StartStyleRebuildIfNeeded()
    {
        lock (this.stateLock)
        {
            if (this.isDisposed || !this.IsReady || this.activeRebuildTask is { IsCompleted: false })
            {
                return;
            }

            this.activeRebuildTask = this.DrainStyleRebuildsAsync();
        }
    }

    private void EnsureAddonsCreatedOnMainThread()
    {
        NativeWindowStylePreset preset;
        bool active;
        lock (this.stateLock)
        {
            preset = this.desiredStylePreset;
            this.appliedStylePreset = preset;
            active = this.isActive;
        }

        var style = NativeStyleResolver.Resolve(preset);
        if (this.bellQuickBarAddon is null)
        {
            var bell = new BellQuickBarAddon(
                this.plugin,
                this.uiHost,
                this.lifecycle,
                style);
            this.lifecycle.TrackAddon(bell);
            bell.SetActive(active);
            this.bellQuickBarAddon = bell;
        }

        if (this.recipeNoteAddon is null)
        {
            var recipe = new RecipeNoteAddon(
                this.plugin,
                this.uiHost,
                this.recipeNoteController,
                this.lifecycle,
                style,
                this.copyToClipboard);
            this.lifecycle.TrackAddon(recipe);
            recipe.SetActive(active);
            this.recipeNoteAddon = recipe;
        }
    }

    /// <summary>
    /// 串行执行原生附着窗体风格重建，杜绝连续切换风格时并发创建导致旧窗体泄漏残留；
    /// 无论是否进入卸载态均确保释放 rebuildGate，避免与 DisposeAsync 互相阻塞。
    /// </summary>
    private async Task DrainStyleRebuildsAsync()
    {
        var token = this.disposeCts.Token;
        var acquired = false;
        try
        {
            await this.rebuildGate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;

            while (!this.isDisposed && !token.IsCancellationRequested && this.IsReady)
            {
                NativeWindowStylePreset targetPreset;
                lock (this.stateLock)
                {
                    if (!this.isActive || this.appliedStylePreset == this.desiredStylePreset)
                    {
                        return;
                    }

                    targetPreset = this.desiredStylePreset;
                }

                BellQuickBarAddon? oldBell = null;
                RecipeNoteAddon? oldRecipe = null;

                lock (this.stateLock)
                {
                    this.isRebuildingStyle = true;
                }

                await this.lifecycle.RunOnMainThreadAsync(() =>
                {
                    oldBell = this.bellQuickBarAddon;
                    oldRecipe = this.recipeNoteAddon;
                    if (oldBell is not null)
                    {
                        oldBell.SetActive(false);
                        this.lifecycle.UntrackAddon(oldBell);
                        this.bellQuickBarAddon = null;
                    }

                    if (oldRecipe is not null)
                    {
                        oldRecipe.SetActive(false);
                        this.lifecycle.UntrackAddon(oldRecipe);
                        this.recipeNoteAddon = null;
                    }
                }, token).ConfigureAwait(false);

                if (oldBell is not null)
                {
                    await oldBell.DisposeAsync().AsTask().WaitAsync(DisposeWaitTimeout, token).ConfigureAwait(false);
                }

                if (oldRecipe is not null)
                {
                    await oldRecipe.DisposeAsync().AsTask().WaitAsync(DisposeWaitTimeout, token).ConfigureAwait(false);
                }

                if (this.isDisposed || token.IsCancellationRequested || !this.IsReady)
                {
                    return;
                }

                await this.lifecycle.RunOnMainThreadAsync(() =>
                {
                    if (this.isDisposed || token.IsCancellationRequested || !this.lifecycle.IsReady)
                    {
                        return;
                    }

                    bool activeNow;
                    lock (this.stateLock)
                    {
                        this.appliedStylePreset = targetPreset;
                        activeNow = this.isActive;
                    }

                    var style = NativeStyleResolver.Resolve(targetPreset);

                    if (this.bellQuickBarAddon is null)
                    {
                        var newBell = new BellQuickBarAddon(
                            this.plugin,
                            this.uiHost,
                            this.lifecycle,
                            style);
                        this.lifecycle.TrackAddon(newBell);
                        newBell.SetActive(activeNow);
                        this.bellQuickBarAddon = newBell;
                    }

                    if (this.recipeNoteAddon is null)
                    {
                        var newRecipe = new RecipeNoteAddon(
                            this.plugin,
                            this.uiHost,
                            this.recipeNoteController,
                            this.lifecycle,
                            style,
                            this.copyToClipboard);
                        this.lifecycle.TrackAddon(newRecipe);
                        newRecipe.SetActive(activeNow);
                        this.recipeNoteAddon = newRecipe;
                    }

                    lock (this.stateLock)
                    {
                        this.isRebuildingStyle = false;
                    }
                }, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            this.log.Warning($"[StockMate][NativeUi] 重建原生附着窗体风格时出现异常：{ex.Message}");
        }
        finally
        {
            if (acquired)
            {
                this.rebuildGate.Release();
            }

            bool restartNeeded;
            lock (this.stateLock)
            {
                this.isRebuildingStyle = false;
                this.activeRebuildTask = null;
                restartNeeded = !this.isDisposed && this.IsReady && this.isActive && this.appliedStylePreset != this.desiredStylePreset;
            }

            if (restartNeeded)
            {
                this.StartStyleRebuildIfNeeded();
            }
        }
    }
}
