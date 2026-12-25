using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.BaseTypes;

public unsafe partial class NativeAddon
{
    private static Hook<AtkUnitBase.Delegates.FireCallback>? FireCallbackHook;

    internal static void InitializeCloseCallback()
    {
        FireCallbackHook = IGameInteropProvider.Instance().HookFromAddress<AtkUnitBase.Delegates.FireCallback>
            (AtkUnitBase.Addresses.FireCallback.Value, OnFireCallback);
        FireCallbackHook.Enable();
    }

    private static bool OnFireCallback
    (
        AtkUnitBase* thisPtr,
        uint         valueCount,
        AtkValue*    values,
        bool         close
    )
    {
        if (!close ||
            !TryGetByPointer(thisPtr, out var addon))
            return FireCallbackHook!.Original(thisPtr, valueCount, values, close);

        try
        {
            DLog.Verbose($"[{addon.InternalName}] 触发界面关闭回调。");

            if (addon is { RespectCloseAll: true, IsOverlayAddon: false })
                return addon.OnFireCloseCallback(valueCount, values);
        }
        catch (Exception e)
        {
            DLog.Error(e);
        }

        return FireCallbackHook!.Original(thisPtr, valueCount, values, close);
    }

    internal static void DisposeCloseCallback()
    {
        FireCallbackHook?.Dispose();
        FireCallbackHook = null;
    }
}
