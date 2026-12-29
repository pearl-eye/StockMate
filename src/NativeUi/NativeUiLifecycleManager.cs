using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AddonToolkit;
using AddonToolkit.BaseTypes;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.Expansion;

namespace StockMate.NativeUi;

/// <summary>
/// 统一管理 FFXIVClientStructs.Expansion 签名解析、AddonToolkit 异步启停、
/// 活跃原生窗体注册表与主线程延迟动作队列（避免在节点回调中同步销毁窗体导致游戏崩溃）。
/// 核心状态机与并发控制由纯 C# 的 <see cref="NativeUiLifecycleCore"/> 实现。
/// </summary>
internal sealed class NativeUiLifecycleManager : IAsyncDisposable
{
    private readonly NativeUiLifecycleCore core;

    public NativeUiLifecycleManager(
        IDalamudPluginInterface pluginInterface,
        IFramework framework,
        ISigScanner sigScanner,
        IPluginLog log)
    {
        var adapter = new DalamudNativeUiPlatformAdapter(pluginInterface, framework, sigScanner);
        this.core = new NativeUiLifecycleCore(
            adapter,
            msg => log.Debug(msg),
            msg => log.Information(msg),
            msg => log.Warning(msg),
            (ex, msg) => log.Error(ex, msg));
    }

    public bool IsReady => this.core.IsReady;

    public bool IsDisposed => this.core.IsDisposed;

    public string? FailureReason => this.core.FailureReason;

    public int NonCriticalUnresolvedCount => this.core.NonCriticalUnresolvedCount;

    public Task<bool> TryInitializeAsync(CancellationToken cancellationToken)
        => this.core.TryInitializeAsync(cancellationToken);

    public Task ResetAfterFailureAsync(string? failureReason = null)
        => this.core.ResetAfterFailureAsync(failureReason);

    public void TrackAddon(NativeAddon addon)
        => this.core.TrackAddon(addon);

    public Task CloseForRebuildAsync(CancellationToken token, params NativeAddon?[] addons)
        => this.core.CloseForRebuildAsync(token, addons);

    public void EnqueueDeferred(Action action)
        => this.core.EnqueueDeferred(action);

    public Task RunOnMainThreadAsync(Action action, CancellationToken cancellationToken = default)
        => this.core.RunOnMainThreadAsync(action, cancellationToken);

    public ValueTask DisposeAsync()
        => this.core.DisposeAsync();

    private sealed class DalamudNativeUiPlatformAdapter : INativeUiPlatformAdapter
    {
        private readonly IDalamudPluginInterface pluginInterface;
        private readonly IFramework framework;
        private readonly ISigScanner sigScanner;
        private readonly object subscriptionLock = new();
        private IFramework.OnUpdateDelegate? registeredDelegate;

        public DalamudNativeUiPlatformAdapter(
            IDalamudPluginInterface pluginInterface,
            IFramework framework,
            ISigScanner sigScanner)
        {
            this.pluginInterface = pluginInterface;
            this.framework = framework;
            this.sigScanner = sigScanner;
        }

        public bool IsFrameworkUnloading => this.framework.IsFrameworkUnloading;

        public Task<IReadOnlyList<string>> InitExpansionAsync(CancellationToken cancellationToken)
            => Task.Run<IReadOnlyList<string>>(
                () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ExpansionInterop.Init(this.sigScanner.SearchBase, out var missing);
                    return missing;
                },
                cancellationToken);

        public void UninitExpansion() => ExpansionInterop.Uninit();

        public Task InitToolkitAsync(CancellationToken cancellationToken)
            => AddonToolkitLibrary.InitAsync(this.pluginInterface, cancellationToken);

        public Task DisposeToolkitAsync() => AddonToolkitLibrary.DisposeAsync();

        public void SubscribeFrameworkUpdate(Action callback)
        {
            lock (this.subscriptionLock)
            {
                if (this.registeredDelegate is not null)
                {
                    return;
                }

                this.registeredDelegate = _ => callback();
                this.framework.Update += this.registeredDelegate;
            }
        }

        public void UnsubscribeFrameworkUpdate(Action callback)
        {
            lock (this.subscriptionLock)
            {
                if (this.registeredDelegate is null)
                {
                    return;
                }

                this.framework.Update -= this.registeredDelegate;
                this.registeredDelegate = null;
            }
        }

        public Task RunOnMainThreadAsync(Action action, CancellationToken cancellationToken)
            => this.framework.Run(action, cancellationToken);
    }
}
