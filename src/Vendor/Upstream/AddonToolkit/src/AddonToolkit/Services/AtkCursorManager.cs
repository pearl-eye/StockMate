using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Services;

public sealed unsafe class AtkCursorManager
{
    private static Hook<AtkUnitManager.Delegates.UpdateCursor>? UpdateCursorHook;
    private static AtkCursor.CursorType?                        CursorOverride;

    internal static void Initialize()
    {
        UpdateCursorHook ??= IGameInteropProvider.Instance().HookFromAddress<AtkUnitManager.Delegates.UpdateCursor>
        (
            (nint)AtkUnitManager.MemberFunctionPointers.UpdateCursor,
            UpdateCursorDetour
        );
        UpdateCursorHook.Enable();
    }

    internal static void Dispose()
    {
        CursorOverride = null;
        UpdateCursorHook?.Disable();
        UpdateCursorHook?.Dispose();
        UpdateCursorHook = null;
    }

    internal static void SetOverride(AtkCursor.CursorType cursorType) => 
        CursorOverride = cursorType;

    internal static void ResetOverride() => 
        CursorOverride = null;

    private static void UpdateCursorDetour(AtkUnitManager* thisPtr)
    {
        try
        {
            var atkStage = AtkStage.Instance();

            if (CursorOverride is { } target &&
                atkStage != null)
            {
                ref var atkCursor = ref atkStage->AtkCursor;
                if (atkCursor.Type != target)
                    atkCursor.SetCursorType(target, true);

                return;
            }
        }
        catch (Exception ex)
        {
            DLog.Error("覆盖游戏光标时发生异常。", ex);
        }

        UpdateCursorHook?.OriginalDisposeSafe(thisPtr);
    }
}
