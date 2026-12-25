using System.Numerics;
using AddonToolkit.Internal.Classes;
using AddonToolkit.Nodes;

namespace AddonToolkit.Classes;

/// <summary>描述单图九宫格或多图 9-Part 九宫格的完整绘制规格。</summary>
public sealed record NineGridSpec
{
    private readonly TextureSlice?                singlePart;
    private readonly IReadOnlyList<TextureSlice>? parts;
    private readonly ULDPartListRef?              uldPartList;

    private NineGridSpec
    (
        Vector4                      offsets,
        byte                         partsRenderType,
        TextureSlice?                singlePart,
        IReadOnlyList<TextureSlice>? parts,
        ULDPartListRef?              uldPartList
    )
    {
        Offsets          = offsets;
        PartsRenderType  = partsRenderType;
        this.singlePart  = singlePart;
        this.parts       = parts;
        this.uldPartList = uldPartList;
    }

    /// <summary>获取九宫格四边偏移，分别对应上、下、左、右。</summary>
    public Vector4 Offsets { get; }

    /// <summary>获取多部件渲染模式。</summary>
    public byte PartsRenderType { get; }

    /// <summary>构造基于单张纹理切片的常规九宫格规格。</summary>
    public static NineGridSpec Single
    (
        string  texturePath,
        Vector2 coordinates,
        Vector2 size,
        Vector4 offsets,
        byte    partsRenderType = 0
    ) =>
        new(offsets, partsRenderType, new TextureSlice(texturePath, coordinates, size), null, null);

    /// <summary>构造基于现有纹理切片的常规九宫格规格。</summary>
    public static NineGridSpec Single
    (
        TextureSlice slice,
        Vector4      offsets,
        byte         partsRenderType = 0
    ) =>
        new(offsets, partsRenderType, slice, null, null);

    /// <summary>构造基于界面布局单个部件的九宫格规格。</summary>
    public static NineGridSpec FromULD
    (
        string  uldPath,
        uint    partListID,
        uint    partID,
        Vector4 offsets,
        byte    partsRenderType = 0,
        bool    resolveTheme    = true
    ) =>
        new
        (
            offsets,
            partsRenderType,
            TextureSlice.FromULD(uldPath, partListID, partID, resolveTheme: resolveTheme),
            null,
            null
        );

    /// <summary>构造基于界面布局部件列表的九宫格规格。</summary>
    public static NineGridSpec FromULDPartList
    (
        string  uldPath,
        uint    partListID,
        Vector4 offsets,
        byte    partsRenderType = 17,
        bool    resolveTheme    = true
    ) =>
        new(offsets, partsRenderType, null, null, new ULDPartListRef(uldPath, partListID, resolveTheme));

    /// <summary>构造基于多个纹理切片的多图九宫格规格。</summary>
    public static NineGridSpec MultiPart
    (
        IReadOnlyList<TextureSlice> parts,
        Vector4                     offsets,
        byte                        partsRenderType = 17
    ) =>
        new(offsets, partsRenderType, null, parts, null);

    /// <summary>构造 FFXIV 标准四贴图（Corner / H / V / HV）9-Part 九宫格规格。</summary>
    public static NineGridSpec FourTextureGrid
    (
        string  cornerPath,
        string  horizontalPath,
        string  verticalPath,
        string  centerPath,
        Vector2 topCornerSize,
        Vector2 bottomCornerSize,
        Vector2 horizontalSize,
        Vector2 verticalSize,
        Vector2 centerSize,
        Vector4 offsets,
        byte    partsRenderType = 17
    ) =>
        new
        (
            offsets,
            partsRenderType,
            null,
            [
                new(cornerPath, Vector2.Zero, topCornerSize),
                new(horizontalPath, Vector2.Zero, new Vector2(horizontalSize.X, topCornerSize.Y)),
                new
                (
                    cornerPath,
                    topCornerSize with
                    {
                        Y = 0.0f
                    },
                    topCornerSize
                ),
                new(verticalPath, Vector2.Zero, new Vector2(topCornerSize.X, verticalSize.Y)),
                new(centerPath, Vector2.Zero, centerSize),
                new
                (
                    verticalPath,
                    topCornerSize with
                    {
                        Y = 0.0f
                    },
                    new Vector2(topCornerSize.X, verticalSize.Y)
                ),
                new
                (
                    cornerPath,
                    topCornerSize with
                    {
                        X = 0.0f
                    },
                    bottomCornerSize
                ),
                new
                (
                    horizontalPath,
                    topCornerSize with
                    {
                        X = 0.0f
                    },
                    new Vector2(horizontalSize.X, bottomCornerSize.Y)
                ),
                new(cornerPath, topCornerSize, bottomCornerSize)
            ],
            null
        );

    internal void ApplyTo(NineGridNode node)
    {
        node.Offsets         = Offsets;
        node.PartsRenderType = PartsRenderType;
        node.PartID          = 0;

        if (uldPartList is { } list)
        {
            node.TryLoadULDPartList(list.ULDPath, list.PartListID, list.ResolveTheme);
            return;
        }

        if (parts is { Count: > 0 })
        {
            node.PartsList.Clear();

            var created = new Part[parts.Count];

            for (var index = 0; index < parts.Count; index++)
                created[index] = parts[index].ToPart((uint)index) ??
                                 new Part
                                 {
                                     ID = (uint)index
                                 };

            node.PartsList.Add(created);
            return;
        }

        if (singlePart is not { } single)
            return;

        if (node.PartsList.Count > 1)
            node.PartsList.Clear();

        single.ApplyTo(node);
    }
}
