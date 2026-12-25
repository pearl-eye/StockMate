using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class AttachedAddon
{
    private bool isHostDisposed;
    private bool hostClosing;
    private bool hostOpen;

    /// <summary>
    ///     宿主界面已开启时触发。
    /// </summary>
    protected virtual void OnHostOpened
    (
        AtkUnitBase* host
    )
    {
    }

    /// <summary>
    ///     宿主界面开始关闭或终结时触发。
    /// </summary>
    protected virtual void OnHostClosed()
    {
    }

    /// <summary>
    ///     宿主界面发生任一被订阅的事件时触发。
    /// </summary>
    protected virtual void OnHostEvent
    (
        AddonEvent type,
        AddonArgs? args
    )
    {
    }

    internal override void OnInternalDispose()
    {
        if (isHostDisposed)
            return;

        isHostDisposed = true;

        IsRequestedOpen = false;
        openCompletion.TrySetCanceled();
        IAddonLifecycle.Instance().UnregisterListener(OnHostAddonLifecycle);
    }

    private void RegisterHostEvents
    (
        AddonEvent[] extraHostEvents
    )
    {
        var eventTypes = new List<AddonEvent>(DefaultHostEvents);

        foreach (var eventType in extraHostEvents)
        {
            if (!eventTypes.Contains(eventType))
                eventTypes.Add(eventType);
        }

        foreach (var eventType in eventTypes)
            IAddonLifecycle.Instance().RegisterListener(eventType, HostAddonName, OnHostAddonLifecycle);

        hostOpen = IsHostReady;
    }

    private void OnHostAddonLifecycle
    (
        AddonEvent type,
        AddonArgs? args
    )
    {
        if (args is not null        &&
            args.Addon != nint.Zero &&
            HostAddon is not null   &&
            (nint)HostAddon != args.Addon)
            return;

        OnHostEvent(type, args);

        switch (type)
        {
            case AddonEvent.PostSetup:
            case AddonEvent.PostOpen:
                hostClosing = false;
                if (hostOpen)
                    break;

                hostOpen = true;
                OnHostOpened(HostAddon);
                break;

            case AddonEvent.PostClose:
            case AddonEvent.PreFinalize:
                hostClosing = true;

                if (hostOpen)
                {
                    hostOpen = false;
                    OnHostClosed();
                }

                Close();
                break;

            case AddonEvent.PostHide when args is AddonHideArgs hideArgs:
                if (SyncFlags.HasFlag(HostSyncFlags.Visibility) &&
                    IsAllocated                                 &&
                    !isClosing)
                    InternalAddon->Hide(true, false, hideArgs.SetShowHideFlags);
                break;

            case AddonEvent.PostShow when args is AddonShowArgs showArgs:
                if (SyncFlags.HasFlag(HostSyncFlags.Visibility) &&
                    IsRequestedOpen                             &&
                    IsUserVisible                               &&
                    IsAllocated                                 &&
                    !isClosing)
                    InternalAddon->Show(true, showArgs.UnsetShowHideFlags);
                break;

            case AddonEvent.PostDraw:
                if (!hostClosing &&
                    !hostOpen    &&
                    TryGetReadyHost(out var readyHost))
                {
                    hostOpen = true;
                    OnHostOpened(readyHost);
                }

                if (OpenMode is AttachedOpenMode.Auto)
                {
                    if (CanOpen)
                        Open();
                    else if (IsRequestedOpen)
                        Close();
                }
                else if (IsRequestedOpen &&
                         !IsAllocated)
                    Open();

                break;
        }
    }

    #region 常量

    private static readonly AddonEvent[] DefaultHostEvents =
    [
        AddonEvent.PostSetup,
        AddonEvent.PostOpen,
        AddonEvent.PostDraw,
        AddonEvent.PostShow,
        AddonEvent.PostHide,
        AddonEvent.PostClose,
        AddonEvent.PreFinalize
    ];

    #endregion
}
