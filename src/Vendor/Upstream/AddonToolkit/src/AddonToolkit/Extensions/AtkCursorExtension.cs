using AddonToolkit.Internal.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using ExpansionCursor = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkCursor;

namespace AddonToolkit.Extensions;

/// <summary>
///     针对 <see cref="AtkCursor" /> 的扩展方法集合。
/// </summary>
public static unsafe class AtkCursorExtension
{
    extension(scoped ref AtkCursor cursor)
    {
        public static AtkCursor* Instance() =>
            &AtkStage.Instance()->AtkCursor;

        public void SetOverride(AtkCursor.CursorType cursorType) =>
            AtkCursorManager.SetOverride(cursorType);

        public void ResetOverride() =>
            AtkCursorManager.ResetOverride();
    }

    extension(scoped ref ExpansionCursor cursor)
    {
        public void SetOverride(AtkCursor.CursorType cursorType) =>
            AtkCursorManager.SetOverride(cursorType);

        public void ResetOverride() =>
            AtkCursorManager.ResetOverride();
    }
}
