using System.Numerics;
using AddonToolkit.Enums;
using AddonToolkit.Internal.Classes;
using AddonToolkit.Nodes;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Classes;

/// <summary>描述单张纹理切片的资源路径、坐标、尺寸与绘制模式，可直接引用界面布局部件并延迟解析。</summary>
public readonly record struct TextureSlice
{
    private readonly string?     texturePath;
    private readonly Vector2     coordinates;
    private readonly Vector2     size;
    private readonly ULDPartRef? uldPart;
    private readonly bool        resolveTheme;

    /// <summary>构造引用具体纹理的切片。</summary>
    /// <param name="texturePath">纹理在游戏资源中的路径。</param>
    /// <param name="coordinates">纹理左上角坐标。</param>
    /// <param name="size">纹理裁剪尺寸。</param>
    /// <param name="wrapMode">纹理绘制模式。</param>
    /// <param name="flipH">是否水平翻转。</param>
    /// <param name="flipV">是否垂直翻转。</param>
    /// <param name="resolveTheme">加载纹理时是否解析当前界面主题。</param>
    public TextureSlice
    (
        string   texturePath,
        Vector2  coordinates,
        Vector2  size,
        WrapMode wrapMode     = WrapMode.Stretch,
        bool     flipH        = false,
        bool     flipV        = false,
        bool     resolveTheme = true
    )
    {
        this.texturePath  = texturePath;
        this.coordinates  = coordinates;
        this.size         = size;
        uldPart           = null;
        this.resolveTheme = resolveTheme;
        WrapMode          = wrapMode;
        FlipH             = flipH;
        FlipV             = flipV;
    }

    private TextureSlice
    (
        ULDPartRef uldPart,
        WrapMode   wrapMode,
        bool       flipH,
        bool       flipV
    )
    {
        texturePath  = null;
        coordinates  = Vector2.Zero;
        size         = Vector2.Zero;
        this.uldPart = uldPart;
        resolveTheme = true;
        WrapMode     = wrapMode;
        FlipH        = flipH;
        FlipV        = flipV;
    }

    /// <summary>获取纹理绘制模式。</summary>
    public WrapMode WrapMode { get; }

    /// <summary>获取是否水平翻转。</summary>
    public bool FlipH { get; }

    /// <summary>获取是否垂直翻转。</summary>
    public bool FlipV { get; }

    /// <summary>获取切片是否未指定任何纹理。</summary>
    public bool IsEmpty =>
        uldPart is null &&
        string.IsNullOrEmpty(texturePath);

    /// <summary>获取纹理在游戏资源中的路径，引用界面布局部件时自动解析。</summary>
    public string TexturePath =>
        uldPart is { } part &&
        ULDPartResolver.TryGetPart(part.ULDPath, part.PartListID, part.PartID, out var partInfo) ?
            partInfo.TexturePath :
            texturePath ?? string.Empty;

    /// <summary>获取纹理左上角坐标，引用界面布局部件时自动解析。</summary>
    public Vector2 Coordinates =>
        uldPart is { } part &&
        ULDPartResolver.TryGetPart(part.ULDPath, part.PartListID, part.PartID, out var partInfo) ?
            new Vector2(partInfo.U, partInfo.V) :
            coordinates;

    /// <summary>获取纹理裁剪尺寸，引用界面布局部件时自动解析。</summary>
    public Vector2 Size =>
        uldPart is { } part &&
        ULDPartResolver.TryGetPart(part.ULDPath, part.PartListID, part.PartID, out var partInfo) ?
            new Vector2(partInfo.Width, partInfo.Height) :
            size;

    /// <summary>构造引用界面布局部件的切片。</summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="partID">部件在部件列表中的索引。</param>
    /// <param name="wrapMode">纹理绘制模式。</param>
    /// <param name="flipH">是否水平翻转。</param>
    /// <param name="flipV">是否垂直翻转。</param>
    /// <param name="resolveTheme">加载纹理时是否解析当前界面主题。</param>
    public static TextureSlice FromULD
    (
        string   uldPath,
        uint     partListID,
        uint     partID,
        WrapMode wrapMode     = WrapMode.Stretch,
        bool     flipH        = false,
        bool     flipV        = false,
        bool     resolveTheme = true
    ) =>
        new(new ULDPartRef(uldPath, partListID, partID, resolveTheme), wrapMode, flipH, flipV);

    /// <summary>将切片转换为原生部件。</summary>
    /// <param name="id">部件在原生部件列表中的标识。</param>
    /// <returns>切片未指定纹理时为空值。</returns>
    public Part? ToPart
    (
        uint id = 0
    )
    {
        if (uldPart is { } part)
            return Part.FromULD(part.ULDPath, part.PartListID, part.PartID, id, part.ResolveTheme);

        return new Part
        {
            ID                 = id,
            TexturePath        = texturePath ?? string.Empty,
            TextureCoordinates = coordinates,
            Size               = size,
            ResolveTheme       = resolveTheme
        };
    }

    internal void ApplyTo(ImageNode node)
    {
        var flags = node.ImageNodeFlags & ~(ImageNodeFlags.AutoFit | ImageNodeFlags.FlipH | ImageNodeFlags.FlipV);

        if (FlipH)
            flags |= ImageNodeFlags.FlipH;

        if (FlipV)
            flags |= ImageNodeFlags.FlipV;

        if (uldPart is { } part)
            node.TryLoadULDPart(part.ULDPath, part.PartListID, part.PartID, part.ResolveTheme);
        else
        {
            var path = texturePath ?? string.Empty;

            if (Path.IsPathRooted(path))
                node.TexturePath = path;
            else
                node.LoadTexture(path, resolveTheme);

            node.TextureCoordinates = coordinates;
            node.TextureSize        = size;
        }

        node.WrapMode       = WrapMode;
        node.ImageNodeFlags = flags;
    }

    internal void ApplyTo(NineGridNode node)
    {
        if (uldPart is { } part)
        {
            node.TryLoadULDPart(part.ULDPath, part.PartListID, part.PartID, part.ResolveTheme);
            return;
        }

        node.LoadTexture(texturePath ?? string.Empty, resolveTheme);
        node.TextureCoordinates = coordinates;
        node.TextureSize        = size;
    }
}
