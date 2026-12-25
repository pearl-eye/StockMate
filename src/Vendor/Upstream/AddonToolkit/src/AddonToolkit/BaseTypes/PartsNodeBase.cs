using System.Numerics;
using AddonToolkit.Classes;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.BaseTypes;

/// <summary>
///     包含原生部件列表的节点基类，统一支持单纹理便捷操作与多部件管理。
/// </summary>
public abstract unsafe class PartsNodeBase<T>
(
    NodeType nodeType
) : NodeBase<T>(nodeType)
    where T : unmanaged, ICreatable<T>
{
    public PartsList PartsList { get; } = new();

    public ICollection<Part> Parts
    {
        set => PartsList.Add([.. value]);
    }

    public float U
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       part->U :
                       0.0f;
        }
        set
        {
            var part = EnsureCurrentPart();
            if (part is not null)
                part->U = (ushort)value;
        }
    }

    public float V
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       part->V :
                       0.0f;
        }
        set
        {
            var part = EnsureCurrentPart();
            if (part is not null)
                part->V = (ushort)value;
        }
    }

    public Vector2 TextureCoordinates
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       new Vector2(part->U, part->V) :
                       Vector2.Zero;
        }
        set
        {
            var part = EnsureCurrentPart();
            if (part is null)
                return;

            part->U = (ushort)value.X;
            part->V = (ushort)value.Y;
        }
    }

    public float TextureWidth
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       part->Width :
                       0.0f;
        }
        set
        {
            var part = EnsureCurrentPart();
            if (part is not null)
                part->Width = (ushort)value;
        }
    }

    public float TextureHeight
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       part->Height :
                       0.0f;
        }
        set
        {
            var part = EnsureCurrentPart();
            if (part is not null)
                part->Height = (ushort)value;
        }
    }

    public Vector2 TextureSize
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       new Vector2(part->Width, part->Height) :
                       Vector2.Zero;
        }
        set
        {
            var part = EnsureCurrentPart();
            if (part is null)
                return;

            part->Width  = (ushort)value.X;
            part->Height = (ushort)value.Y;
        }
    }

    public virtual string TexturePath
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       part->LoadedPath :
                       string.Empty;
        }
        set => LoadTexture(value);
    }

    public Vector2 ActualTextureSize
    {
        get
        {
            var part = CurrentPart;
            return part is not null ?
                       part->LoadedTextureSize :
                       Vector2.Zero;
        }
    }

    public bool IsTextureReady
    {
        get
        {
            var part = CurrentPart;
            return part is not null &&
                   part->IsTextureReady;
        }
    }

    protected virtual int ActivePartIndex => 0;

    protected AtkUldPart* CurrentPart => PartsList[ActivePartIndex];

    public void LoadTexture
    (
        string path,
        bool   resolveTheme = true
    )
    {
        var part = EnsureCurrentPart();
        if (part is not null)
            part->LoadTexture(path, resolveTheme);
    }

    public void LoadIcon
    (
        uint iconID
    )
    {
        var part = EnsureCurrentPart();
        if (part is not null)
            part->LoadIcon(iconID);
    }

    /// <summary>
    ///     按界面布局文件中的部件列表 ID 与部件索引，将纹理加载到当前部件。
    /// </summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="partID">部件在部件列表中的索引。</param>
    /// <param name="resolveTheme">是否解析当前界面主题。</param>
    /// <returns>成功加载时为 true。</returns>
    public bool TryLoadULDPart
    (
        string uldPath,
        uint   partListID,
        uint   partID,
        bool   resolveTheme = true
    )
    {
        var part = EnsureCurrentPart();
        return part is not null &&
               part->TryLoadFromULD(uldPath, partListID, partID, resolveTheme);
    }

    /// <summary>
    ///     按界面布局文件中的部件列表整体重建当前节点的部件。
    /// </summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="resolveTheme">是否解析当前界面主题。</param>
    /// <returns>成功构建部件列表时为 true。</returns>
    public bool TryLoadULDPartList
    (
        string uldPath,
        uint   partListID,
        bool   resolveTheme = true
    ) =>
        PartsList.TryLoadFromULD(uldPath, partListID, resolveTheme);

    /// <summary>
    ///     按界面布局文件中的单个部件追加部件。
    /// </summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="partID">部件在部件列表中的索引。</param>
    /// <param name="resolveTheme">是否解析当前界面主题。</param>
    /// <returns>追加得到的原生部件指针，布局中不存在该部件时为空值。</returns>
    public AtkUldPart* AddULDPart
    (
        string uldPath,
        uint   partListID,
        uint   partID,
        bool   resolveTheme = true
    ) =>
        PartsList.AddFromULD(uldPath, partListID, partID, resolveTheme);

    public AtkUldPart* AddPart
    (
        Part part
    ) =>
        PartsList.Add(part);

    public void AddPart
    (
        string  path,
        Vector2 position,
        Vector2 size
    ) =>
        PartsList.Add
        (
            new Part
            {
                TexturePath        = path,
                TextureCoordinates = position,
                Size               = size
            }
        );

    public void AddPart
    (
        params Part[] parts
    ) =>
        PartsList.Add(parts);

    protected AtkUldPart* EnsureCurrentPart() =>
        PartsList.GetOrCreate(ActivePartIndex);

    protected abstract void ClearNativePartsList();

    protected override void OnColorThemeChanged()
    {
        base.OnColorThemeChanged();
        PartsList.RefreshColorTheme();
    }

    protected override void Dispose
    (
        bool disposing,
        bool isNativeDestructor
    )
    {
        if (!disposing)
            return;

        PartsList.Dispose();
        ClearNativePartsList();

        base.Dispose(disposing, isNativeDestructor);
    }
}
