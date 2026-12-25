using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Overlay;

internal static class OverlayHost
{
    private static readonly Dictionary<OverlayLayer, LayerState> Layers = [];

    private static bool IsInitialized;
    private static bool IsDisposing;
    private static bool IsHudReady;

    internal static void Initialize()
    {
        if (IsInitialized)
            return;

        IsInitialized = true;
        IsDisposing   = false;

        foreach (var layer in Enum.GetValues<OverlayLayer>())
            Layers[layer] = new LayerState();

        var lifecycle = IAddonLifecycle.Instance();
        lifecycle.RegisterListener(AddonEvent.PostSetup,   NAMEPLATE_ADDON_NAME, OnNamePlatePostSetup);
        lifecycle.RegisterListener(AddonEvent.PreFinalize, NAMEPLATE_ADDON_NAME, OnNamePlatePreFinalize);

        IsHudReady = CheckNamePlateReady();
    }

    internal static async Task DisposeAsync()
    {
        var addonsToDispose = await IFramework.Instance().Run
                              (() =>
                                  {
                                      if (!IsInitialized)
                                          return [];

                                      IsDisposing   = true;
                                      IsInitialized = false;
                                      IsHudReady    = false;

                                      IAddonLifecycle.Instance().UnregisterListener(OnNamePlatePostSetup, OnNamePlatePreFinalize);

                                      var pendingAddons = new List<OverlayAddon>();

                                      foreach (var state in Layers.Values)
                                      {
                                          state.PreUpdateCallbacks.Clear();
                                          state.PreUpdateSnapshot.Clear();

                                          foreach (var node in state.Nodes.ToArray())
                                          {
                                              node.IsRegisteredInOverlay = false;
                                              node.Dispose();
                                          }

                                          state.Nodes.Clear();
                                          state.NodeSnapshot.Clear();

                                          if (state.Addon is not null)
                                          {
                                              pendingAddons.Add(state.Addon);
                                              state.Addon = null;
                                          }
                                      }

                                      Layers.Clear();
                                      return pendingAddons.ToArray();
                                  }
                              ).ConfigureAwait(false);

        if (addonsToDispose.Length > 0)
        {
            await Task.WhenAll
            (
                addonsToDispose.Select(static addon => addon.DisposeAsync().AsTask())
            ).ConfigureAwait(false);
        }

        IsDisposing = false;
    }

    internal static void RegisterPreUpdate
    (
        OverlayLayer layer,
        Action       callback
    )
    {
        if (IsDisposing)
            return;

        if (!IsInitialized)
            Initialize();

        var state = Layers[layer];
        if (state.PreUpdateCallbacks.Contains(callback))
            return;

        state.PreUpdateCallbacks.Add(callback);

        if (IsHudReady)
            EnsureLayerAddon(layer, state);
    }

    internal static void UnregisterPreUpdate
    (
        OverlayLayer layer,
        Action       callback
    )
    {
        if (!IsInitialized || !Layers.TryGetValue(layer, out var state))
            return;

        state.PreUpdateCallbacks.Remove(callback);
        TryReleaseIdleLayerAddon(state);
    }

    internal static void RegisterNode
    (
        OverlayNode node
    )
    {
        if (IsDisposing)
            return;

        if (!IsInitialized)
            Initialize();

        var state = Layers[node.Layer];
        if (node.IsRegisteredInOverlay)
            return;

        node.IsRegisteredInOverlay = true;
        state.Nodes.Add(node);
        node.UpdateGlobalScale();

        if (state.Addon is { IsOverlayReady: true } readyAddon)
        {
            AttachNodeToAddon(readyAddon, node);
            return;
        }

        if (IsHudReady)
            EnsureLayerAddon(node.Layer, state);
    }

    internal static void UnregisterNode
    (
        OverlayNode node,
        bool        disposeNode
    )
    {
        if (!IsInitialized || !Layers.TryGetValue(node.Layer, out var state))
        {
            node.IsRegisteredInOverlay = false;

            if (disposeNode)
                node.Dispose();

            return;
        }

        node.IsRegisteredInOverlay = false;
        state.Nodes.Remove(node);

        if (disposeNode)
            node.Dispose();
        else
            node.DetachNode();

        TryReleaseIdleLayerAddon(state);
    }

    internal static void OnAddonReady
    (
        OverlayAddon addon
    )
    {
        if (!IsInitialized || IsDisposing)
            return;

        if (!Layers.TryGetValue(addon.Layer, out var state) || state.Addon != addon)
            return;

        foreach (var node in state.Nodes)
            AttachNodeToAddon(addon, node);
    }

    internal static void OnAddonFinalizing
    (
        OverlayAddon addon
    )
    {
        if (!Layers.TryGetValue(addon.Layer, out var state) || state.Addon != addon)
            return;

        state.Addon = null;
        DetachLayerNodes(state);
    }

    internal static void OnLayerUpdate
    (
        OverlayLayer layer
    )
    {
        if (!IsInitialized || IsDisposing || !Layers.TryGetValue(layer, out var state))
            return;

        if (state.PreUpdateCallbacks.Count > 0)
        {
            state.PreUpdateSnapshot.Clear();
            state.PreUpdateSnapshot.AddRange(state.PreUpdateCallbacks);

            try
            {
                foreach (var callback in state.PreUpdateSnapshot)
                {
                    if (!state.PreUpdateCallbacks.Contains(callback))
                        continue;

                    try
                    {
                        callback();
                    }
                    catch (Exception e)
                    {
                        DLog.Error(e);
                    }
                }
            }
            finally
            {
                state.PreUpdateSnapshot.Clear();
            }
        }

        if (state.Nodes.Count == 0)
            return;

        var hiddenMask = QueryHiddenMask();

        state.NodeSnapshot.Clear();
        state.NodeSnapshot.AddRange(state.Nodes);

        try
        {
            foreach (var node in state.NodeSnapshot)
            {
                if (!node.IsRegisteredInOverlay || node.IsDisposed)
                    continue;

                node.Update(hiddenMask);
            }
        }
        finally
        {
            state.NodeSnapshot.Clear();
        }
    }

    internal static void OnLayerScaleChanged
    (
        OverlayLayer layer
    )
    {
        if (!IsInitialized || IsDisposing || !Layers.TryGetValue(layer, out var state))
            return;

        foreach (var node in state.Nodes)
            node.UpdateGlobalScale();
    }

    internal static unsafe OverlayVisibility QueryHiddenMask()
    {
        var unitManager = RaptureAtkUnitManager.Instance();
        if (unitManager is null)
            return OverlayVisibility.HideWithNativeUI;

        var mask = OverlayVisibility.Always;

        if ((unitManager->UiFlags & UiFlags.Nameplates) != 0)
            mask |= OverlayVisibility.HideWithNativeUI;

        if (unitManager->Flags.HasFlag(AtkUnitManagerFlags.UiHidden))
            mask |= OverlayVisibility.HideWithUIToggled;

        if (unitManager->IsEditingHudLayout)
            mask |= OverlayVisibility.HideDuringHudEdit;

        if (unitManager->IsUiFading)
            mask |= OverlayVisibility.HideDuringFade;

        return mask;
    }

    private static void OnNamePlatePostSetup
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (!IsInitialized || IsDisposing)
            return;

        IsHudReady = true;

        foreach (var (layer, state) in Layers)
        {
            if (state.Nodes.Count == 0 && state.PreUpdateCallbacks.Count == 0)
                continue;

            EnsureLayerAddon(layer, state);
        }
    }

    private static void OnNamePlatePreFinalize
    (
        AddonEvent type,
        AddonArgs  args
    )
    {
        if (!IsInitialized || IsDisposing)
            return;

        IsHudReady = false;
    }

    private static void TryReleaseIdleLayerAddon
    (
        LayerState state
    )
    {
        if (IsDisposing                             ||
            state.Nodes.Count is not 0              ||
            state.PreUpdateCallbacks.Count is not 0 ||
            state.Addon is null)
            return;

        var addon = state.Addon;
        state.Addon = null;
        addon.Dispose();
    }

    private static void EnsureLayerAddon
    (
        OverlayLayer layer,
        LayerState   state
    )
    {
        if (state.Addon is not null)
            return;

        var addon = OverlayAddon.Create(layer);
        state.Addon = addon;
        addon.Open();

        if (!addon.IsAllocated)
            state.Addon = null;
    }

    private static void AttachNodeToAddon
    (
        OverlayAddon addon,
        OverlayNode  node
    )
    {
        if (node.IsDisposed || node.ParentNode == addon.RootNode)
            return;

        node.UpdateGlobalScale();
        node.AttachNode(addon);
    }

    private static unsafe void DetachLayerNodes
    (
        LayerState state
    )
    {
        foreach (var node in state.Nodes)
        {
            if (!node.IsDisposed && node.ParentAddon is not null)
                node.DetachNode();
        }
    }

    private static unsafe bool CheckNamePlateReady()
    {
        var nameplate = RaptureAtkUnitManager.Instance()->GetAddonByName(NAMEPLATE_ADDON_NAME);
        return nameplate is not null && nameplate->IsReady;
    }

    private sealed class LayerState
    {
        public readonly List<Action>      PreUpdateCallbacks = [];
        public readonly List<Action>      PreUpdateSnapshot  = [];
        public readonly List<OverlayNode> Nodes              = [];
        public readonly List<OverlayNode> NodeSnapshot       = [];

        public OverlayAddon? Addon;
    }

    #region 常量

    private const string NAMEPLATE_ADDON_NAME = "NamePlate";

    #endregion
}
