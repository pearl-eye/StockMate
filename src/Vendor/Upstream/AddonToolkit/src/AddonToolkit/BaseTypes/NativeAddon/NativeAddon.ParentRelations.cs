using FFXIVClientStructs.FFXIV.Client.UI;
using AtkUnitManager = FFXIVClientStructs.Expansion.FFXIV.Component.GUI.AtkUnitManager;

namespace AddonToolkit.BaseTypes;

public unsafe partial class NativeAddon
{
    /// <summary>
    ///     Applies <see cref="ParentAddonID" /> and <see cref="BlockedParentAddonID" /> to the allocated addon.
    /// </summary>
    /// <remarks>
    ///     The game resolves the target addon through its loaded unit list, so this only runs once the own addon has an ID and
    ///     is registered.
    ///     The matching unblock happens in AtkUnitBase.Hide, which reads BlockedParentId and clears it afterwards.
    /// </remarks>
    private void ApplyParentRelations()
    {
        if (IsOverlayAddon) return;

        if (ParentAddonID is not 0)
            InternalAddon->ParentId = (ushort)ParentAddonID;

        if (BlockedParentAddonID is 0) return;

        InternalAddon->BlockedParentId = (ushort)BlockedParentAddonID;
        ((AtkUnitManager*)RaptureAtkUnitManager.Instance())->SetAddonBlocking((ushort)BlockedParentAddonID, true);
    }
}
