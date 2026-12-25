using System.Numerics;

namespace AddonToolkit.Classes;

/// <summary>
///     描述原生图像部件的纹理路径、纹理坐标与尺寸。
/// </summary>
public class Part
{
    /// <summary>
    ///     获取或设置纹理裁剪宽度。
    /// </summary>
    public float Width { get; set; }

    /// <summary>
    ///     获取或设置纹理裁剪高度。
    /// </summary>
    public float Height { get; set; }

    /// <summary>
    ///     获取或设置纹理裁剪尺寸。
    /// </summary>
    public Vector2 Size
    {
        get => new(Width, Height);
        set
        {
            Width  = value.X;
            Height = value.Y;
        }
    }

    /// <summary>
    ///     获取或设置纹理左上角横坐标。
    /// </summary>
    public float U { get; set; }

    /// <summary>
    ///     获取或设置纹理左上角纵坐标。
    /// </summary>
    public float V { get; set; }

    /// <summary>
    ///     获取或设置纹理左上角坐标。
    /// </summary>
    public Vector2 TextureCoordinates
    {
        get => new(U, V);
        set
        {
            U = value.X;
            V = value.Y;
        }
    }

    /// <summary>
    ///     获取或设置部件在原生部件列表中的标识。
    /// </summary>
    public uint ID { get; set; }

    /// <summary>
    ///     获取或设置纹理在游戏资源中的路径。
    /// </summary>
    public string TexturePath { get; set; } = string.Empty;

    /// <summary>
    ///     获取或设置加载纹理时是否解析当前界面主题。
    /// </summary>
    public bool ResolveTheme { get; set; } = true;

    /// <summary>
    ///     按界面布局文件中的部件列表 ID 与部件索引创建部件，布局中不存在该部件时返回空值。
    /// </summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="partID">部件在部件列表中的索引。</param>
    /// <param name="id">部件在原生部件列表中的标识，默认与部件索引一致。</param>
    /// <param name="resolveTheme">是否解析当前界面主题。</param>
    public static Part? FromULD
    (
        string uldPath,
        uint   partListID,
        uint   partID,
        uint?  id           = null,
        bool   resolveTheme = true
    )
    {
        if (!ULDPartResolver.TryGetPart(uldPath, partListID, partID, out var partInfo) ||
            partInfo.TexturePath.Length is 0)
            return null;

        return new Part
        {
            ID                 = id ?? partID,
            TexturePath        = partInfo.TexturePath,
            TextureCoordinates = new Vector2(partInfo.U,     partInfo.V),
            Size               = new Vector2(partInfo.Width, partInfo.Height),
            ResolveTheme       = resolveTheme && partInfo.SupportsTheme
        };
    }
}
