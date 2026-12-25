using System.Numerics;
using AddonToolkit.BaseTypes;
using AddonToolkit.Classes;
using AddonToolkit.Enums;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Nodes;

public class ImageNode : PartsNodeBase<AtkImageNode>
{
    private IDalamudTextureWrap? loadedTexture;
    private bool                 hasExternalKernelTexture;

    public unsafe ImageNode() : base(NodeType.Image) =>
        Node->PartsList = PartsList.InternalPartsList;

    public unsafe uint PartID
    {
        get => Node->PartId;
        set => Node->PartId = (ushort)value;
    }

    public unsafe WrapMode WrapMode
    {
        get => (WrapMode)Node->WrapMode;
        set => Node->WrapMode = (byte)value;
    }

    public unsafe ImageNodeFlags ImageNodeFlags
    {
        get => Node->Flags;
        set => Node->Flags = value;
    }

    /// <summary>获取或设置图像纹理切片，赋值时立即应用纹理路径、坐标、尺寸与翻转模式。</summary>
    public TextureSlice? Texture
    {
        get;
        set
        {
            field = value;

            if (value is { IsEmpty: false } slice)
                slice.ApplyTo(this);
            else
                LoadTexture(string.Empty);
        }
    }

    public bool FitTexture
    {
        set
        {
            if (!value)
                return;

            ImageNodeFlags = ImageNodeFlags.AutoFit;
            WrapMode       = WrapMode.Stretch;
        }
    }

    public uint IconID
    {
        get;
        set
        {
            if (value == field)
                return;

            field = value;
            LoadIcon(value);
        }
    }

    public unsafe uint? LoadedIconID => Node->GetIconID();

    public unsafe Vector4 FillColor
    {
        get => new(AddColor.X, AddColor.Y, AddColor.Z, ResNode->Color.A / 255.0f);
        set
        {
            EnsureCurrentPart();
            FitTexture     = true;
            ResNode->Color = new Vector4(0.0f, 0.0f, 0.0f, value.W).ToByteColor();
            AddColor       = value.ToVector3();
        }
    }

    public ColorHelpers.HsvaColor FillColorHsva
    {
        get => ColorHelpers.RgbaToHsv(FillColor);
        set => FillColor = ColorHelpers.HsvToRgb(value);
    }

    public override string TexturePath
    {
        get => base.TexturePath;
        set
        {
            if (Path.IsPathRooted(value))
            {
                Alpha = 0.0f;

                Task.Run
                (async () =>
                    {
                        var newTexture = await ITextureProvider.Instance().GetFromFile(value).RentAsync();
                        await IFramework.Instance().Run(() => ApplyLoadedTexture(newTexture));
                    }
                );
            }
            else if (IDataManager.Instance().FileExists(value))
                base.LoadTexture(value);
        }
    }

    protected override int ActivePartIndex => (int)PartID;

    public unsafe void LoadTexture
    (
        IDalamudTextureWrap texture
    )
    {
        var part = EnsureCurrentPart();
        if (part is not null)
            part->LoadTexture(texture);

        hasExternalKernelTexture = false;
        loadedTexture?.Dispose();
        loadedTexture = texture;
    }

    public unsafe void SetKernelTexture
    (
        Texture* texture
    )
    {
        var part = EnsureCurrentPart();
        if (part is null ||
            part->UldAsset is null)
            return;

        loadedTexture?.Dispose();
        loadedTexture = null;

        part->UldAsset->AtkTexture.KernelTexture = texture;
        part->UldAsset->AtkTexture.TextureType   = TextureType.KernelTexture;
        hasExternalKernelTexture                 = true;
    }

    protected override unsafe void ClearNativePartsList() =>
        Node->PartsList = null;

    protected override unsafe void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (!disposing)
            return;

        if (hasExternalKernelTexture)
        {
            var part = CurrentPart;

            if (part is not null &&
                part->UldAsset is not null)
            {
                part->UldAsset->AtkTexture.KernelTexture = null;
                part->UldAsset->AtkTexture.TextureType   = 0;
            }

            hasExternalKernelTexture = false;
        }

        base.Dispose(disposing, isNativeDestructor);

        loadedTexture?.Dispose();
        loadedTexture = null;
    }

    private unsafe void ApplyLoadedTexture
    (
        IDalamudTextureWrap newTexture
    )
    {
        if (Node is null)
        {
            newTexture.Dispose();
            return;
        }

        LoadTexture(newTexture);
        TextureSize = newTexture.Size;
        Alpha       = 1.0f;
        MarkDirty();
    }
}
