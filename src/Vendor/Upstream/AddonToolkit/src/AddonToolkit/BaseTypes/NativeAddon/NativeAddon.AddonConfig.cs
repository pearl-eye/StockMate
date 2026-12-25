using System.Numerics;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AddonToolkit.Internal.Classes;

namespace AddonToolkit.BaseTypes;

public unsafe partial class NativeAddon
{
    private AddonConfig LoadAddonConfig()
    {
        if (AddonToolkitLibrary.AddonConfigFile is null)
        {
            DLog.Error("无法加载 AddonConfig 文件。可能是因为还没有调用 AddonToolkit.InitAsync 或调用失败了。");
            return new AddonConfig();
        }

        return AddonToolkitLibrary.AddonConfigFile.GetAddonConfig(InternalName);
    }

    private void SaveAddonConfig()
    {
        if (AddonToolkitLibrary.AddonConfigFile is null)
        {
            DLog.Error("无法保存 AddonConfig 文件。可能是因为还没有调用 AddonToolkit.InitAsync 或调用失败了。");
            return;
        }

        var addonConfig = LoadAddonConfig();
        addonConfig.Position = new Vector2(InternalAddon->X, InternalAddon->Y);
        addonConfig.Scale    = InternalAddon->Scale / AtkUnitBase.GetGlobalUIScale();

        AddonToolkitLibrary.AddonConfigFile.ScheduleSave();
    }
}
