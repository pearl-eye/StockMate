using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using StockMate.Ui;

namespace StockMate.NativeUi;

/// <summary>
/// AddonToolkit 原生附着 UI 后端唯一入口，实现 <see cref="INativeUiBackend"/>：
/// 仅管理附着在游戏原生窗口旁的「传唤铃快捷条（RetainerList）」与「制作笔记备料面板（RecipeNote）」，
/// 将全部 AddonToolkit 与 FFXIVClientStructs.Expansion 细节隔离在 StockMate.NativeUi 命名空间内。
/// </summary>
internal sealed class AddonToolkitUiBackend : INativeUiBackend
{
    private readonly Plugin plugin;
    private readonly IStockMateUiHost uiHost;
    private readonly RecipeNoteRestockController recipeNoteController;
    private readonly Action<string> copyToClipboard;
    private readonly NativeUiLifecycleManager lifecycle;
    private readonly SemaphoreSlim rebuildGate = new(1, 1);

    private NativeWindowStylePreset appliedStylePreset = NativeWindowStylePreset.Standard;
    private NativeWindowStylePreset desiredStylePreset = NativeWindowStylePreset.Standard;
    private bool isActive;
    private bool isDisposed;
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

        var ok = await this.lifecycle.TryInitializeAsync(cancellationToken).ConfigureAwait(false);
        if (!ok || this.isDisposed)
        {
            return false;
        }

        await this.lifecycle.RunOnMainThreadAsync(() =>
        {
            if (this.isDisposed)
            {
                return;
            }

            this.EnsureAddonsCreatedOnMainThread();
        }).ConfigureAwait(false);

        return true;
    }

    public void SetActive(bool active)
    {
        this.isActive = active;
        if (!this.IsReady)
        {
            return;
        }

        this.lifecycle.EnqueueDeferred(() =>
        {
            if (this.isDisposed)
            {
                return;
            }

            if (active)
            {
                this.EnsureAddonsCreatedOnMainThread();
            }

            this.bellQuickBarAddon?.SetActive(active);
            this.recipeNoteAddon?.SetActive(active);
        });
    }

    public void ApplyStylePreset(NativeWindowStylePreset preset)
    {
        this.desiredStylePreset = preset;
        if (!this.IsReady || this.appliedStylePreset == preset)
        {
            return;
        }

        _ = this.DrainStyleRebuildsAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.isDisposed = true;
        this.isActive = false;

        await this.rebuildGate.WaitAsync().ConfigureAwait(false);
        try
        {
            this.bellQuickBarAddon = null;
            this.recipeNoteAddon = null;
            await this.lifecycle.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            this.rebuildGate.Release();
            this.rebuildGate.Dispose();
        }
    }

    private void EnsureAddonsCreatedOnMainThread()
    {
        var style = NativeStyleResolver.Resolve(this.appliedStylePreset);
        if (this.bellQuickBarAddon is null)
        {
            this.bellQuickBarAddon = new BellQuickBarAddon(
                this.plugin,
                this.uiHost,
                this.lifecycle,
                style);
            this.bellQuickBarAddon.SetActive(this.isActive);
            this.lifecycle.TrackAddon(this.bellQuickBarAddon);
        }

        if (this.recipeNoteAddon is null)
        {
            this.recipeNoteAddon = new RecipeNoteAddon(
                this.plugin,
                this.uiHost,
                this.recipeNoteController,
                this.lifecycle,
                style,
                this.copyToClipboard);
            this.recipeNoteAddon.SetActive(this.isActive);
            this.lifecycle.TrackAddon(this.recipeNoteAddon);
        }
    }

    /// <summary>
    /// 串行执行原生附着窗体风格重建，杜绝连续切换风格时并发创建导致旧窗体泄漏残留。
    /// </summary>
    private async Task DrainStyleRebuildsAsync()
    {
        try
        {
            await this.rebuildGate.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            while (!this.isDisposed && this.IsReady && this.appliedStylePreset != this.desiredStylePreset)
            {
                var targetPreset = this.desiredStylePreset;
                var oldBell = this.bellQuickBarAddon;
                var oldRecipe = this.recipeNoteAddon;

                await this.lifecycle.RunOnMainThreadAsync(() =>
                {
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
                }).ConfigureAwait(false);

                if (oldBell is not null)
                {
                    await oldBell.DisposeAsync().ConfigureAwait(false);
                }

                if (oldRecipe is not null)
                {
                    await oldRecipe.DisposeAsync().ConfigureAwait(false);
                }

                if (this.isDisposed || !this.IsReady)
                {
                    return;
                }

                await this.lifecycle.RunOnMainThreadAsync(() =>
                {
                    if (this.isDisposed)
                    {
                        return;
                    }

                    this.appliedStylePreset = targetPreset;
                    var style = NativeStyleResolver.Resolve(targetPreset);

                    this.bellQuickBarAddon = new BellQuickBarAddon(
                        this.plugin,
                        this.uiHost,
                        this.lifecycle,
                        style);
                    this.bellQuickBarAddon.SetActive(this.isActive);
                    this.lifecycle.TrackAddon(this.bellQuickBarAddon);

                    this.recipeNoteAddon = new RecipeNoteAddon(
                        this.plugin,
                        this.uiHost,
                        this.recipeNoteController,
                        this.lifecycle,
                        style,
                        this.copyToClipboard);
                    this.recipeNoteAddon.SetActive(this.isActive);
                    this.lifecycle.TrackAddon(this.recipeNoteAddon);
                }).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!this.isDisposed)
            {
                this.rebuildGate.Release();
            }
        }
    }
}
