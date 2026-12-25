using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.BaseTypes;

public abstract unsafe partial class AttachedAddon
{
    private bool                escListenerRegistered;
    private bool                hasLastPositionSync;
    private AttachmentPlacement lastPlacement;
    private Vector2             lastHostAnchorPos;
    private Vector2             lastHostAnchorSize;
    private Vector2             lastAddonSize;
    private Vector2             lastViewport;
    private float               lastHostScale;
    private short               lastAppliedX;
    private short               lastAppliedY;

    /// <summary>
    ///     计算本次同步使用的放置方式，默认返回 <see cref="Placement" />。
    /// </summary>
    /// <param name="host">宿主界面。</param>
    /// <param name="addon">附着界面。</param>
    protected virtual AttachmentPlacement ResolvePlacement
    (
        AtkUnitBase* host,
        AtkUnitBase* addon
    ) =>
        Placement;

    /// <summary>
    ///     计算用于附着计算的宿主锚定区域，坐标为屏幕坐标，默认取宿主根节点的位置与缩放后尺寸。
    /// </summary>
    /// <param name="host">宿主界面。</param>
    protected virtual (Vector2 Position, Vector2 Size) ResolveHostAnchorRect
    (
        AtkUnitBase* host
    )
    {
        var position = host->RootNode == null ?
                           new Vector2(host->X,           host->Y) :
                           new Vector2(host->RootNode->X, host->RootNode->Y);
        var size = new Vector2(host->GetScaledWidth(true), host->GetScaledHeight(true));

        return (position, size);
    }

    internal override void OnInternalSetupComplete
    (
        AtkUnitBase* addon
    )
    {
        hasLastPositionSync = false;
        SyncWithHost(addon);
        UpdateEscListener(addon);
    }

    internal override void OnInternalUpdate
    (
        AtkUnitBase* addon
    ) =>
        SyncWithHost(addon);

    internal override void OnInternalFinalize
    (
        AtkUnitBase* addon
    )
    {
        UnregisterEscListener(addon);
        hasLastPositionSync = false;

        if (!isClosing)
        {
            IsRequestedOpen = false;
            openCompletion.TrySetCanceled();
        }

        isClosing = true;
    }

    internal override bool TryHandleGlobalEvent
    (
        AtkUnitBase*  addon,
        AtkEventType  eventType,
        int           eventParam,
        AtkEvent*     atkEvent,
        AtkEventData* atkEventData
    )
    {
        if (eventType is AtkEventType.InputReceived &&
            atkEvent->Target == (AtkEventTarget*)AtkStage.Instance())
        {
            if (OpenMode is AttachedOpenMode.Manual &&
                CloseOnESC                          &&
                IsRequestedOpen                     &&
                addon->IsVisible                    &&
                atkEventData->InputData is { InputId: (int)InputId.ESC, State: InputState.Down })
            {
                atkEvent->SetEventIsHandled(true);
                Close();
            }

            return true;
        }

        if (!ForwardInputToHost ||
            eventType is not (AtkEventType.InputReceived or AtkEventType.InputNavigation))
            return false;

        if (isClosing   ||
            hostClosing ||
            !TryGetReadyHost(out var host))
            return false;

        host->ReceiveGlobalEvent(eventType, eventParam, atkEvent, atkEventData);

        return true;
    }

    private void ApplyScale()
    {
        if (!IsAllocated                            ||
            !InternalAddon->IsReady                 ||
            !SyncFlags.HasFlag(HostSyncFlags.Scale) ||
            !TryGetReadyHost(out var host))
            return;

        var scale = host->Scale * ScaleMultiplier;

        InternalAddon->SetScale(scale / AtkUnitBase.GetGlobalUIScale(), true);
    }

    private void ApplyVisibility()
    {
        if (IsAllocated && InternalAddon->IsReady)
            SyncWithHost(InternalAddon);
    }

    private void SyncWithHost
    (
        AtkUnitBase* addon
    )
    {
        if (isClosing   ||
            hostClosing ||
            !TryGetReadyHost(out var host))
            return;

        if (SyncFlags.HasFlag(HostSyncFlags.UIFlags))
        {
            addon->UiFlags             = host->UiFlags;
            addon->IgnoreUIDisplayMode = host->IgnoreUIDisplayMode;
        }

        if (SyncFlags.HasFlag(HostSyncFlags.DepthLayer) &&
            addon->DepthLayer != host->DepthLayer)
            addon->SetDepthLayer(host->DepthLayer);

        if (SyncFlags.HasFlag(HostSyncFlags.Scale))
        {
            var scale = host->Scale * ScaleMultiplier;

            if (MathF.Abs(addon->Scale - scale) > SCALE_EPSILON)
                addon->SetScale(scale / AtkUnitBase.GetGlobalUIScale(), true);
        }

        if (SyncFlags.HasFlag(HostSyncFlags.Alpha) &&
            addon->Alpha != host->Alpha)
            addon->SetAlpha(host->Alpha);

        if (SyncFlags.HasFlag(HostSyncFlags.Visibility) &&
            !host->IsVisible)
        {
            if (addon->IsVisible)
                addon->Hide(true, false, 1);

            return;
        }

        if (!IsRequestedOpen || !IsUserVisible)
        {
            if (addon->IsVisible)
                addon->Hide(true, false, 1);

            return;
        }

        if (!addon->IsVisible)
            addon->Show(true, 1);

        if (!addon->IsReady)
            return;

        openCompletion.TrySetResult();

        SyncSize(addon, host);

        if (!SyncFlags.HasFlag(HostSyncFlags.Position))
            return;

        var placement  = ResolvePlacement(host, addon);
        var anchorRect = ResolveHostAnchorRect(host);
        var addonSize  = new Vector2(addon->GetScaledWidth(true), addon->GetScaledHeight(true));
        var viewport   = (Vector2)AtkStage.Instance()->ScreenSize;
        var hostScale  = host->Scale;

        if (hasLastPositionSync                       &&
            placement           == lastPlacement      &&
            anchorRect.Position == lastHostAnchorPos  &&
            anchorRect.Size     == lastHostAnchorSize &&
            addonSize           == lastAddonSize      &&
            viewport            == lastViewport       &&
            hostScale.Equals(lastHostScale)           &&
            addon->X == lastAppliedX                  &&
            addon->Y == lastAppliedY)
            return;

        var (position, side) = placement.Compute
        (
            anchorRect.Position,
            anchorRect.Size,
            addonSize,
            hostScale,
            viewport
        );

        if (side != ActiveSide)
        {
            ActiveSide = side;
            ActiveSideChanged?.Invoke(side);
        }

        var x = (short)MathF.Round(position.X);
        var y = (short)MathF.Round(position.Y);

        if (addon->X != x ||
            addon->Y != y)
            SetWindowPosition(new Vector2(x, y));

        lastPlacement       = placement;
        lastHostAnchorPos   = anchorRect.Position;
        lastHostAnchorSize  = anchorRect.Size;
        lastAddonSize       = addonSize;
        lastViewport        = viewport;
        lastHostScale       = hostScale;
        lastAppliedX        = x;
        lastAppliedY        = y;
        hasLastPositionSync = true;
    }

    private void SyncSize
    (
        AtkUnitBase* addon,
        AtkUnitBase* host
    )
    {
        if (SizeSyncMode is HostSizeSyncMode.None ||
            addon->Scale <= 0.0f)
            return;

        var hostSize = new Vector2(host->GetScaledWidth(true), host->GetScaledHeight(true)) / addon->Scale;
        var target   = Size;

        if (SizeSyncMode.HasFlag(HostSizeSyncMode.Width))
            target.X = hostSize.X;

        if (SizeSyncMode.HasFlag(HostSizeSyncMode.Height))
            target.Y = hostSize.Y;

        if (MathF.Abs(target.X - Size.X) > SIZE_EPSILON ||
            MathF.Abs(target.Y - Size.Y) > SIZE_EPSILON)
            SetWindowSize(target);
    }

    private void UpdateEscListener()
    {
        if (IsAllocated && InternalAddon->IsReady)
            UpdateEscListener(InternalAddon);
    }

    private void UpdateEscListener
    (
        AtkUnitBase* addon
    )
    {
        var shouldRegister = OpenMode is AttachedOpenMode.Manual && CloseOnESC;

        if (shouldRegister == escListenerRegistered)
            return;

        var stage = AtkStage.Instance();

        if (shouldRegister)
        {
            stage->ViewportEventManager.RegisterEvent
            (
                AtkEventType.InputReceived,
                0,
                null,
                (AtkEventTarget*)stage,
                (AtkEventListener*)addon,
                true
            );
            escListenerRegistered = true;
        }
        else
        {
            stage->ViewportEventManager.UnregisterEvent(AtkEventType.InputReceived, 0, (AtkEventListener*)addon, true);
            escListenerRegistered = false;
        }
    }

    private void UnregisterEscListener
    (
        AtkUnitBase* addon
    )
    {
        if (!escListenerRegistered)
            return;

        AtkStage.Instance()->ViewportEventManager.UnregisterEvent(AtkEventType.InputReceived, 0, (AtkEventListener*)addon, true);
        escListenerRegistered = false;
    }

    #region 常量

    private const float SCALE_EPSILON = 0.0001f;

    private const float SIZE_EPSILON = 0.5f;

    #endregion
}
