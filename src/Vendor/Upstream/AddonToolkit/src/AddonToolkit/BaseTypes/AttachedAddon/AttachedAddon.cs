using System.Numerics;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Classes;
using AddonToolkit.Enums;

namespace AddonToolkit.BaseTypes;

/// <summary>
///     附着在另一个原生界面旁的界面基类。
/// </summary>
/// <remarks>
///     宿主界面的开启、关闭、可见性、缩放、透明度与深度层级由基类负责同步，派生类只需构建自身内容。
///     无需在重写的方法中调用 <c>base</c>，基类依赖内部钩子完成同步。
/// </remarks>
public abstract unsafe partial class AttachedAddon : NativeAddon
{
    /// <summary>
    ///     宿主界面的内部名称。
    /// </summary>
    public string HostAddonName { get; }

    /// <summary>
    ///     同名宿主界面中的索引，从 1 开始。
    /// </summary>
    public int HostAddonIndex { get; init; } = 1;

    /// <summary>
    ///     相对宿主的放置方式，可在运行期修改并立即生效。
    /// </summary>
    public AttachmentPlacement Placement { get; set; } = AttachmentPlacement.LeftTop;

    /// <summary>
    ///     当前实际使用的边；启用翻转越界处理后可能与 <see cref="AttachmentPlacement.Side" /> 不同。
    /// </summary>
    public AttachSide ActiveSide { get; private set; } = AttachSide.Left;

    /// <summary>
    ///     实际使用的边发生变化时触发。
    /// </summary>
    public event Action<AttachSide>? ActiveSideChanged;

    /// <summary>
    ///     开启方式，默认为随宿主自动开启。
    /// </summary>
    public AttachedOpenMode OpenMode
    {
        get;
        set
        {
            field = value;
            UpdateEscListener();
        }
    } = AttachedOpenMode.Auto;

    /// <summary>
    ///     需要与宿主界面保持一致的属性，默认全部同步。
    /// </summary>
    public HostSyncFlags SyncFlags { get; set; } = HostSyncFlags.All;

    /// <summary>
    ///     尺寸跟随宿主界面的方式，默认不跟随。
    /// </summary>
    public HostSizeSyncMode SizeSyncMode { get; set; } = HostSizeSyncMode.None;

    /// <summary>
    ///     相对于宿主界面缩放的倍率，修改后立即生效。
    /// </summary>
    public float ScaleMultiplier
    {
        get;
        set
        {
            field = value > 0.0f ?
                        value :
                        1.0f;
            ApplyScale();
        }
    } = 1.0f;

    /// <summary>
    ///     手动开启时是否响应 ESC 关闭，默认为否。
    /// </summary>
    public bool CloseOnESC
    {
        get;
        set
        {
            field = value;
            UpdateEscListener();
        }
    }

    /// <summary>
    ///     是否将输入事件转发给宿主界面，默认为是。
    /// </summary>
    public bool ForwardInputToHost { get; set; } = true;

    /// <summary>
    ///     是否已请求打开，包括等待宿主就绪或旧窗口完成关闭的情况。
    /// </summary>
    public bool IsRequestedOpen { get; private set; }

    /// <summary>
    ///     用户期望的可见性，关闭时保留原生分配，仅隐藏窗口。
    /// </summary>
    public bool IsUserVisible { get; private set; } = true;

    /// <summary>
    ///     宿主界面是否已就绪。
    /// </summary>
    public bool IsHostReady =>
        TryGetReadyHost(out _);

    /// <summary>
    ///     当前宿主界面，未就绪时为 null。
    /// </summary>
    protected AtkUnitBase* HostAddon =>
        RaptureAtkUnitManager.Instance()->GetAddonByName(HostAddonName, HostAddonIndex);

    /// <summary>
    ///     自动开启方式下是否满足开启条件，默认始终满足。
    /// </summary>
    protected virtual bool CanOpen =>
        true;

    /// <summary>
    ///     附着界面不保存独立的窗口位置与缩放配置。
    /// </summary>
    protected override bool UsesWindowConfiguration =>
        false;

    /// <summary>
    ///     隐藏后保留原生分配，以便随宿主再次显示时无需重新创建。
    /// </summary>
    protected override bool CloseOnHide =>
        false;

    /// <summary>
    ///     内容区域的起始位置。
    /// </summary>
    /// <remarks>
    ///     显示窗口标题栏时沿用原生窗口的布局，否则以四向内边距与内缩量计算。
    /// </remarks>
    public override Vector2 ContentStartPosition
    {
        get
        {
            if (ShowWindowHeader)
                return base.ContentStartPosition;

            if (WindowNode is not null)
                return WindowNode.ContentStartPosition + ContentPadding;

            var insets = Style.WindowMetrics.ContentInsets;
            return new Vector2(insets.X, insets.Y) + ContentPadding;
        }
    }

    /// <summary>
    ///     内容区域的大小。
    /// </summary>
    /// <remarks>
    ///     显示窗口标题栏时沿用原生窗口的布局，否则以四向内边距与内缩量计算。
    /// </remarks>
    public override Vector2 ContentSize
    {
        get
        {
            if (ShowWindowHeader)
                return base.ContentSize;

            if (WindowNode is not null)
                return Vector2.Max(Vector2.Zero, WindowNode.ContentSize - (ContentPadding * 2.0f));

            var insets = Style.WindowMetrics.ContentInsets;
            return Vector2.Max
            (
                Vector2.Zero,
                Size - new Vector2(insets.X + insets.Z, insets.Y + insets.W) - (ContentPadding * 2.0f)
            );
        }
    }

    private TaskCompletionSource openCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private bool isClosing;

    /// <summary>
    ///     创建附着界面并订阅宿主生命周期。
    /// </summary>
    /// <param name="hostAddonName">宿主界面的内部名称。</param>
    /// <param name="extraHostEvents">在默认监听之外额外订阅的宿主事件。</param>
    protected AttachedAddon
    (
        string              hostAddonName,
        params AddonEvent[] extraHostEvents
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostAddonName);

        HostAddonName = hostAddonName;

        HasWindowNode           = true;
        ShowWindowHeader        = false;
        ContentPadding          = new Vector2(8.0f, 8.0f);
        RememberClosePosition   = false;
        OpenInBounds            = false;
        EnableContextMenu       = false;
        RespectCloseAll         = false;
        OpenWindowSoundEffectID = 0;

        RegisterHostEvents(extraHostEvents);
    }

    /// <summary>
    ///     请求打开；宿主尚未就绪或不可见时保留请求，待宿主可显示后自动分配。
    /// </summary>
    public override void Open()
    {
        ObjectDisposedException.ThrowIf(isHostDisposed, this);

        if (!IsRequestedOpen)
            openCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        IsRequestedOpen = true;

        if (IsAllocated                    ||
            hostClosing                    ||
            !TryGetReadyHost(out var host) ||
            !host->IsVisible)
            return;

        isClosing = false;
        AllocateAddon();

        if (InternalAddon == null)
        {
            IsRequestedOpen = false;
            openCompletion.TrySetException(new InvalidOperationException("无法分配附着界面。"));
            return;
        }

        InternalAddon->DisableFocusOnShow          = true;
        InternalAddon->DisableCloseOnLoadScreen    = true;
        InternalAddon->DisableShowHideSoundEffects = true;
        InternalAddon->UiFlags                     = host->UiFlags;
        InternalAddon->IgnoreUIDisplayMode         = host->IgnoreUIDisplayMode;
        InternalAddon->Open(host->DepthLayer);
    }

    /// <summary>
    ///     在游戏主线程打开，并等待原生界面完成初始化。
    /// </summary>
    public override Task OpenAsync() =>
        OpenAsync(CancellationToken.None);

    /// <summary>
    ///     取消打开请求并关闭当前原生分配，实例仍可再次打开。
    /// </summary>
    public override void Close()
    {
        IsRequestedOpen = false;
        openCompletion.TrySetCanceled();

        if (!IsAllocated || isClosing)
            return;

        isClosing = true;
        base.Close();
    }

    /// <summary>
    ///     在打开与关闭之间切换。
    /// </summary>
    public override void Toggle()
    {
        if (IsRequestedOpen)
            Close();
        else
            Open();
    }

    /// <summary>
    ///     允许窗口随宿主显示，保留原生分配。
    /// </summary>
    public void Show()
    {
        IsUserVisible = true;
        ApplyVisibility();
    }

    /// <summary>
    ///     隐藏窗口但保留原生分配。
    /// </summary>
    public void Hide()
    {
        IsUserVisible = false;
        ApplyVisibility();
    }

    /// <summary>
    ///     立即按宿主当前状态同步一次，跳过等待下一帧更新。
    /// </summary>
    public void SyncNow()
    {
        if (IsAllocated && InternalAddon->IsReady)
            SyncWithHost(InternalAddon);
    }

    /// <summary>
    ///     获取已就绪的宿主界面。
    /// </summary>
    protected bool TryGetReadyHost
    (
        out AtkUnitBase* host
    )
    {
        var addon = HostAddon;

        if (!addon->IsAddonAndNodesReady())
        {
            host = null;
            return false;
        }

        host = addon;
        return true;
    }
}
