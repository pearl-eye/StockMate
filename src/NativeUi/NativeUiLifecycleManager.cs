using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AddonToolkit;
using AddonToolkit.BaseTypes;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Expansion;
using StockMate.Presentation;

namespace StockMate.NativeUi;

/// <summary>
/// 统一管理 FFXIVClientStructs.Expansion 签名解析、AddonToolkit 异步启停、
/// 活跃原生窗体注册表与主线程延迟动作队列（避免在节点回调中同步销毁窗体导致游戏崩溃）。
/// </summary>
internal sealed class NativeUiLifecycleManager : IAsyncDisposable
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IFramework framework;
    private readonly ISigScanner sigScanner;
    private readonly IPluginLog log;
    private readonly ConcurrentQueue<Action> deferredActions = new();
    private readonly List<NativeAddon> trackedAddons = [];

    private bool expansionInitialized;
    private bool toolkitInitialized;
    private bool updateSubscribed;
    private bool isDisposed;

    public NativeUiLifecycleManager(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        ISigScanner sigScanner,
        IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.framework = framework;
        this.sigScanner = sigScanner;
        this.log = log;
    }

    public bool IsReady => this.toolkitInitialized && !this.isDisposed;

    public string? FailureReason { get; private set; }

    public int NonCriticalUnresolvedCount { get; private set; }

    public async Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
    {
        if (this.isDisposed)
        {
            this.FailureReason = "原生生命周期管理器已释放。";
            return false;
        }

        if (this.toolkitInitialized)
        {
            return true;
        }

        try
        {
            this.FailureReason = null;

            // 1. 解析 FFXIVClientStructs.Expansion 签名，并对 AddonToolkit 强依赖的 Component.GUI 签名做严格健康检查。
            var unresolved = await Task.Run(
                () =>
                {
                    ExpansionInterop.Init(this.sigScanner.SearchBase, out var missing);
                    return missing;
                },
                cancellationToken).ConfigureAwait(false);
            this.expansionInitialized = true;

            var (critical, nonCritical) = NativeSignatureHealth.Classify(unresolved);
            this.NonCriticalUnresolvedCount = nonCritical.Count;

            if (nonCritical.Count > 0)
            {
                this.log.Debug(
                    $"[StockMate][NativeUi] FFXIVClientStructs.Expansion 有 {nonCritical.Count} 条非 GUI 签名未解析（不影响 AddonToolkit）。");
            }

            if (critical.Count > 0)
            {
                var sample = string.Join(", ", critical.Count <= 3 ? critical : [critical[0], critical[1], critical[2]]);
                this.FailureReason = $"检测到 {critical.Count} 条关键原生 GUI 签名未解析（{sample}），可能与当前国服客户端版本不匹配。";
                this.log.Warning($"[StockMate][NativeUi] {this.FailureReason}");
                await this.CleanupPartialInitAsync().ConfigureAwait(false);
                return false;
            }

            // 2. 初始化 AddonToolkit 原生界面库。
            await AddonToolkitLibrary.InitAsync(this.pluginInterface, cancellationToken).ConfigureAwait(false);
            this.toolkitInitialized = true;

            // 3. 挂载主线程延迟执行队列。
            await this.framework.Run(
                () =>
                {
                    if (!this.updateSubscribed && !this.isDisposed)
                    {
                        this.framework.Update += this.OnFrameworkUpdate;
                        this.updateSubscribed = true;
                    }
                },
                cancellationToken).ConfigureAwait(false);

            this.log.Information(
                $"[StockMate][NativeUi] AddonToolkit 原生渲染底座初始化完成（非关键未解析签名：{this.NonCriticalUnresolvedCount}）。");
            return true;
        }
        catch (OperationCanceledException)
        {
            await this.CleanupPartialInitAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            this.FailureReason = $"AddonToolkit 初始化异常：{ex.Message}";
            this.log.Error(ex, "[StockMate][NativeUi] AddonToolkit 初始化失败，准备回退 ImGui。");
            await this.CleanupPartialInitAsync().ConfigureAwait(false);
            return false;
        }
    }

    public void TrackAddon(NativeAddon addon)
    {
        if (!this.trackedAddons.Contains(addon))
        {
            this.trackedAddons.Add(addon);
        }
    }

    public void UntrackAddon(NativeAddon addon)
        => this.trackedAddons.Remove(addon);

    /// <summary>
    /// 将可能引起节点/窗体关闭、切换或销毁的操作推迟至下一游戏帧主线程执行，避免回调内自毁。
    /// </summary>
    public void EnqueueDeferred(Action action)
    {
        if (this.isDisposed)
        {
            return;
        }

        this.deferredActions.Enqueue(action);
    }

    public Task RunOnMainThreadAsync(Action action)
        => this.framework.Run(action);

    public async ValueTask DisposeAsync()
    {
        if (this.isDisposed)
        {
            return;
        }

        this.isDisposed = true;
        while (this.deferredActions.TryDequeue(out _))
        {
        }

        if (this.updateSubscribed)
        {
            try
            {
                await this.framework.Run(() =>
                {
                    if (this.updateSubscribed)
                    {
                        this.framework.Update -= this.OnFrameworkUpdate;
                        this.updateSubscribed = false;
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.log.Warning($"[StockMate][NativeUi] 注销延迟队列监听时出现异常：{ex.Message}");
            }
        }

        var addonsToDispose = this.trackedAddons.ToArray();
        this.trackedAddons.Clear();
        foreach (var addon in addonsToDispose)
        {
            try
            {
                await addon.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.log.Warning($"[StockMate][NativeUi] 释放原生窗体 {addon.InternalName} 时出现异常：{ex.Message}");
            }
        }

        await this.CleanupPartialInitAsync().ConfigureAwait(false);
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (this.isDisposed)
        {
            return;
        }

        var budget = 16;
        while (budget-- > 0 && this.deferredActions.TryDequeue(out var action))
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                this.log.Error(ex, "[StockMate][NativeUi] 执行延迟原生 UI 动作时发生异常。");
            }
        }
    }

    private async Task CleanupPartialInitAsync()
    {
        if (this.toolkitInitialized)
        {
            this.toolkitInitialized = false;
            try
            {
                await AddonToolkitLibrary.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.log.Warning($"[StockMate][NativeUi] 释放 AddonToolkitLibrary 时出现异常：{ex.Message}");
            }
        }

        if (this.expansionInitialized)
        {
            this.expansionInitialized = false;
            try
            {
                await this.framework.Run(ExpansionInterop.Uninit).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                this.log.Warning($"[StockMate][NativeUi] 释放 FFXIVClientStructs.Expansion 时出现异常：{ex.Message}");
            }
        }
    }
}
