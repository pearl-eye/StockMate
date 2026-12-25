using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using AddonToolkit.Classes;
using AddonToolkit.Internal.Services;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;

namespace AddonToolkit.Extensions;

public static unsafe class AtkUldPartExtension
{
    internal static readonly ConcurrentDictionary<string, bool> FileExistsCache   = new(StringComparer.OrdinalIgnoreCase);
    internal static readonly Dictionary<nint, string>           ThemeTexturePaths = [];

    extension
    (
        scoped ref AtkUldPart part
    )
    {
        public string? ThemeTexturePath =>
            ThemeTexturePaths.GetValueOrDefault((nint)part.UldAsset);

        public void ClearThemeBinding() =>
            ThemeTexturePaths.Remove((nint)part.UldAsset);

        public bool IsTextureReady
        {
            get
            {
                if (part.UldAsset is null)
                    return false;

                var texture = &part.UldAsset->AtkTexture;

                return texture->TextureType switch
                {
                    TextureType.Resource      => texture->Resource      != null && texture->Resource->TexFileResourceHandle != null && texture->IsTextureReady(),
                    TextureType.Crest         => texture->Crest         != null && texture->IsTextureReady(),
                    TextureType.KernelTexture => texture->KernelTexture != null && texture->IsTextureReady(),
                    _                         => false
                };
            }
        }

        public Vector2 LoadedTextureSize =>
            part.GetActualTextureSize();

        public string LoadedPath =>
            part.GetLoadedPath();

        public void LoadTexture
        (
            string path,
            bool   resolveTheme = true
        )
        {
            try
            {
                if (part.UldAsset is null)
                    return;

                ThemeTexturePaths.Remove((nint)part.UldAsset);
                part.TryUnloadTexture();

                if (path is "")
                    return;

                var texturePath = path.Replace("_hr1", string.Empty);

                if (resolveTheme                                                             &&
                    texturePath.StartsWith("ui/uld/img", StringComparison.OrdinalIgnoreCase) &&
                    texturePath.Length > 13                                                  &&
                    texturePath[10] is >= '0' and <= '9'                                     &&
                    texturePath[11] is >= '0' and <= '9'                                     &&
                    texturePath[12] == '/')
                    texturePath = texturePath.Remove(7, 6);

                var resolvedPath = ResolveTexturePath(texturePath, resolveTheme);

                if (IsFileExists(resolvedPath))
                {
                    var scale = ResolveTextureScale(resolvedPath);
                    part.UldAsset->AtkTexture.LoadTexture(resolvedPath, scale);

                    if (resolveTheme && texturePath.StartsWith("ui/uld/", StringComparison.OrdinalIgnoreCase))
                        ThemeTexturePaths[(nint)part.UldAsset] = texturePath;
                }
            }
            catch (Exception e)
            {
                DLog.Error("加载原生界面纹理部件失败。", e);
            }
        }

        public void LoadIcon
        (
            uint iconID
        )
        {
            ThemeTexturePaths.Remove((nint)part.UldAsset);
            part.UldAsset->AtkTexture.LoadIconTexture(iconID, GetIconSubFolder(iconID));
        }

        public bool TryLoadFromULD
        (
            string uldPath,
            uint   partListID,
            uint   partID,
            bool   resolveTheme = true
        )
        {
            if (!ULDPartResolver.TryGetPart(uldPath, partListID, partID, out var partInfo) ||
                partInfo.TexturePath.Length is 0)
                return false;

            part.ApplyULDPart(partInfo, resolveTheme);
            return true;
        }

        public void ApplyULDPart
        (
            ULDPartInfo partInfo,
            bool        resolveTheme = true
        )
        {
            part.U      = partInfo.U;
            part.V      = partInfo.V;
            part.Width  = partInfo.Width;
            part.Height = partInfo.Height;

            part.LoadTexture(partInfo.TexturePath, resolveTheme && partInfo.SupportsTheme);
        }

        public void LoadTexture
        (
            Texture* texture
        )
        {
            if (part.UldAsset is null)
                return;

            ThemeTexturePaths.Remove((nint)part.UldAsset);
            part.TryUnloadTexture();
            part.UldAsset->AtkTexture.KernelTexture = texture;
            part.UldAsset->AtkTexture.TextureType   = TextureType.KernelTexture;
        }

        public void LoadTexture
        (
            IDalamudTextureWrap textureWrap
        )
        {
            var texturePointer = (Texture*)ITextureProvider.Instance().ConvertToKernelTexture(textureWrap, true);
            if (texturePointer is null)
                return;

            part.LoadTexture(texturePointer);
        }

        private string GetLoadedPath()
        {
            if (part.UldAsset is null)
                return string.Empty;
            if (part.UldAsset->AtkTexture.TextureType is not TextureType.Resource)
                return string.Empty;
            if (part.UldAsset->AtkTexture.Resource is null)
                return string.Empty;
            return part.UldAsset->AtkTexture.Resource->TexFileResourceHandle is null ?
                       string.Empty :
                       part.UldAsset->AtkTexture.Resource->TexFileResourceHandle->FileName.ToString();
        }

        private void TryUnloadTexture()
        {
            if (part.UldAsset is null)
                return;
            if (part.UldAsset->AtkTexture.TextureType is 0)
                return;

            part.UldAsset->AtkTexture.ReleaseTexture();
            part.UldAsset->AtkTexture.KernelTexture = null;
            part.UldAsset->AtkTexture.TextureType   = 0;
        }

        private Vector2 GetActualTextureSize()
        {
            if (!part.IsTextureReady)
                return Vector2.Zero;

            var width  = part.UldAsset->AtkTexture.GetTextureWidth();
            var height = part.UldAsset->AtkTexture.GetTextureHeight();
            return new Vector2(width, height);
        }
    }

    private static IconSubFolder GetIconSubFolder
    (
        uint iconID
    )
    {
        var        textureManager = AtkStage.Instance()->AtkTextureResourceManager;
        Span<byte> buffer         = stackalloc byte[0x100];
        buffer.Clear();
        var bytePointer = (byte*)Unsafe.AsPointer(ref buffer[0]);

        var textureScale = textureManager->DefaultTextureScale;
        var targetFolder = (IconSubFolder)textureManager->IconLanguage;

        AtkTexture.GetIconPath(bytePointer, iconID, textureScale, targetFolder);
        var pathResult = new CStringPointer(bytePointer).ToString();

        return IsFileExists(pathResult) ?
                   targetFolder :
                   IconSubFolder.None;
    }

    public static string ResolveTexturePath
    (
        string path,
        bool   resolveTheme
    )
    {
        var theme = AtkStage.Instance()->AtkUIColorHolder->ActiveColorThemeType;
        if (!resolveTheme ||
            theme == 0    ||
            !path.StartsWith("ui/uld/", StringComparison.OrdinalIgnoreCase))
            return path;

        var themedPath = path.Insert(7, $"img{theme:00}/");
        return IsFileExists(themedPath) ?
                   themedPath :
                   path;
    }

    private static int ResolveTextureScale
    (
        string path
    )
    {
        var defaultScale = AtkStage.Instance()->AtkTextureResourceManager->DefaultTextureScale;
        if (defaultScale <= 1)
            return defaultScale;

        var dotIndex = path.LastIndexOf('.');
        if (dotIndex <= 0)
            return 1;

        var hrPath = path.Insert(dotIndex, "_hr1");
        return IsFileExists(hrPath) ?
                   defaultScale :
                   1;
    }

    private static bool IsFileExists
    (
        string path
    ) =>
        FileExistsCache.GetOrAdd(path, static filePath => IDataManager.Instance().FileExists(filePath));
}
