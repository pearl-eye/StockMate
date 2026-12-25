using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace AddonToolkit.Classes;

/// <summary>
///     管理原生部件列表，支持多部件存储、纹理加载与资源释放。
/// </summary>
public unsafe class PartsList : IDisposable
{
    /// <summary>
    ///     内部持有的原生部件列表指针。
    /// </summary>
    internal AtkUldPartsList* InternalPartsList;

    private bool isDisposed;
    private uint partCapacity;

    /// <summary>
    ///     构造一个空的部件列表。
    /// </summary>
    public PartsList()
    {
        InternalPartsList = IMemorySpace.GetUISpace()->MallocZeroed<AtkUldPartsList>();

        InternalPartsList->Parts     = null;
        InternalPartsList->PartCount = 0;
        InternalPartsList->Id        = MANAGED_PARTS_LIST_ID;
    }

    /// <summary>
    ///     按索引获取原生部件指针，索引越界时返回空值。
    /// </summary>
    public AtkUldPart* this
    [
        int index
    ]
    {
        get
        {
            if (InternalPartsList is null ||
                index     < 0             ||
                PartCount <= (uint)index)
                return null;

            return &InternalPartsList->Parts[index];
        }
    }

    /// <summary>
    ///     获取当前部件数量。
    /// </summary>
    public uint Count => PartCount;

    private uint PartCount
    {
        get => InternalPartsList->PartCount;
        set => InternalPartsList->PartCount = value;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!isDisposed)
        {
            ClearThemeBindings();

            foreach (var partIndex in Enumerable.Range(0, (int)PartCount))
            {
                ref var part = ref InternalPartsList->Parts[partIndex];

                if (part.UldAsset is not null)
                {
                    part.UldAsset->AtkTexture.ReleaseTexture();
                    part.UldAsset->AtkTexture.KernelTexture = null;
                    part.UldAsset->AtkTexture.TextureType   = 0;
                }

                IMemorySpace.Free(part.UldAsset);
                part.UldAsset = null;
            }

            if (InternalPartsList->Parts is not null)
            {
                IMemorySpace.Free(InternalPartsList->Parts);
                InternalPartsList->Parts = null;
            }

            IMemorySpace.Free(InternalPartsList);
            InternalPartsList = null;
            partCapacity      = 0;
        }

        isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal void RefreshColorTheme()
    {
        if (isDisposed || InternalPartsList == null)
            return;

        for (var i = 0; i < PartCount; i++)
        {
            ref var part       = ref InternalPartsList->Parts[i];
            var     sourcePath = part.ThemeTexturePath;
            if (part.UldAsset == null ||
                sourcePath    == null)
                continue;

            var texture = &part.UldAsset->AtkTexture;
            if (texture->TextureType                     != TextureType.Resource ||
                texture->Resource                        == null                 ||
                texture->Resource->TexFileResourceHandle == null)
                continue;

            var path    = ResolveTexturePath(sourcePath, true);
            var version = texture->Resource->Version;
            var targetPath = version == 1 ?
                                 path :
                                 path.Insert(path.LastIndexOf('.'), "_hr1");
            if (!string.Equals(part.LoadedPath, targetPath, StringComparison.OrdinalIgnoreCase))
                texture->LoadTexture(path, version);
        }
    }

    internal void ClearThemeBindings()
    {
        if (InternalPartsList == null)
            return;

        for (var index = 0; index < PartCount; index++)
            InternalPartsList->Parts[index].ClearThemeBinding();
    }

    /// <summary>
    ///     清空全部部件并释放其纹理资源。
    /// </summary>
    public void Clear()
    {
        if (isDisposed ||
            InternalPartsList == null)
            return;

        ClearThemeBindings();

        for (var index = 0; index < PartCount; index++)
        {
            ref var part = ref InternalPartsList->Parts[index];

            if (part.UldAsset is not null)
            {
                part.UldAsset->AtkTexture.ReleaseTexture();
                part.UldAsset->AtkTexture.KernelTexture = null;
                part.UldAsset->AtkTexture.TextureType   = 0;
            }

            IMemorySpace.Free(part.UldAsset);
            part.UldAsset = null;
        }

        PartCount = 0;
    }

    /// <summary>
    ///     按界面布局文件中的部件列表整体重建部件，部件索引与布局内索引保持一致。
    /// </summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="resolveTheme">是否解析当前界面主题。</param>
    /// <returns>成功构建部件列表时为 true。</returns>
    public bool TryLoadFromULD
    (
        string uldPath,
        uint   partListID,
        bool   resolveTheme = true
    )
    {
        if (isDisposed ||
            InternalPartsList == null)
            return false;

        if (!ULDPartResolver.TryGetPartList(uldPath, partListID, out var parts) ||
            parts.Length is 0)
            return false;

        Clear();
        EnsureCapacity((uint)parts.Length);

        for (var index = 0; index < parts.Length; index++)
        {
            ref var newPart = ref InternalPartsList->Parts[PartCount];

            newPart.UldAsset     = IMemorySpace.GetUISpace()->MallocZeroed<AtkUldAsset>();
            newPart.UldAsset->Id = (uint)index;
            newPart.UldAsset->AtkTexture.Ctor();

            newPart.ApplyULDPart(parts[index], resolveTheme);

            PartCount++;
        }

        return true;
    }

    /// <summary>
    ///     按界面布局文件中的单个部件追加部件。
    /// </summary>
    /// <param name="uldPath">界面布局文件路径。</param>
    /// <param name="partListID">布局文件内声明的部件列表 ID。</param>
    /// <param name="partID">部件在部件列表中的索引。</param>
    /// <param name="resolveTheme">是否解析当前界面主题。</param>
    /// <returns>追加得到的原生部件指针，布局中不存在该部件时为空值。</returns>
    public AtkUldPart* AddFromULD
    (
        string uldPath,
        uint   partListID,
        uint   partID,
        bool   resolveTheme = true
    )
    {
        if (isDisposed ||
            InternalPartsList == null)
            return null;

        if (!ULDPartResolver.TryGetPart(uldPath, partListID, partID, out var partInfo) ||
            partInfo.TexturePath.Length is 0)
            return null;

        EnsureCapacity(PartCount + 1);

        ref var newPart = ref InternalPartsList->Parts[PartCount];

        newPart.UldAsset     = IMemorySpace.GetUISpace()->MallocZeroed<AtkUldAsset>();
        newPart.UldAsset->Id = partID;
        newPart.UldAsset->AtkTexture.Ctor();

        newPart.ApplyULDPart(partInfo, resolveTheme);

        return &InternalPartsList->Parts[PartCount++];
    }

    /// <summary>
    ///     追加多个部件。
    /// </summary>
    /// <param name="items">需要追加的部件。</param>
    public void Add
    (
        params Part[] items
    )
    {
        EnsureCapacity(PartCount + (uint)items.Length);

        foreach (var part in items)
            AddPart(part);
    }

    /// <summary>
    ///     追加单个部件。
    /// </summary>
    /// <param name="item">需要追加的部件。</param>
    /// <returns>追加得到的原生部件指针。</returns>
    public AtkUldPart* Add
    (
        Part item
    )
    {
        EnsureCapacity(PartCount + 1);

        return AddPart(item);
    }

    /// <summary>
    ///     获取指定索引处的原生部件，索引超出当前数量时自动补齐空部件。
    /// </summary>
    /// <param name="index">部件索引。</param>
    public AtkUldPart* GetOrCreate
    (
        int index = 0
    )
    {
        if (InternalPartsList is null ||
            index < 0)
            return null;

        var targetCount = (uint)index + 1;

        if (PartCount < targetCount)
        {
            EnsureCapacity(targetCount);

            while (PartCount < targetCount)
                AddPart(new Part());
        }

        return &InternalPartsList->Parts[index];
    }

    private void EnsureCapacity
    (
        uint capacity
    )
    {
        if (partCapacity >= capacity)
            return;

        var newCapacity = partCapacity switch
        {
            0    => capacity,
            < 4U => 4U,
            _    => partCapacity
        };

        while (newCapacity < capacity)
        {
            if (newCapacity > uint.MaxValue / 2)
            {
                newCapacity = capacity;
                break;
            }

            newCapacity *= 2;
        }

        var newBuffer = IMemorySpace.GetUISpace()->AllocateZeroedArray<AtkUldPart>(newCapacity);

        if (InternalPartsList->Parts is not null)
        {
            IMemorySpace.Copy(InternalPartsList->Parts, newBuffer, PartCount);
            IMemorySpace.Free(InternalPartsList->Parts);
        }

        InternalPartsList->Parts = newBuffer;
        partCapacity             = newCapacity;
    }

    private AtkUldPart* AddPart
    (
        Part item
    )
    {
        ref var newPart = ref InternalPartsList->Parts[PartCount];

        newPart.Width  = (ushort)item.Width;
        newPart.Height = (ushort)item.Height;
        newPart.U      = (ushort)item.U;
        newPart.V      = (ushort)item.V;

        newPart.UldAsset     = IMemorySpace.GetUISpace()->MallocZeroed<AtkUldAsset>();
        newPart.UldAsset->Id = item.ID;
        newPart.UldAsset->AtkTexture.Ctor();
        newPart.LoadTexture(item.TexturePath, item.ResolveTheme);

        return &InternalPartsList->Parts[PartCount++];
    }

    #region 常量

    private const uint MANAGED_PARTS_LIST_ID = uint.MaxValue;

    #endregion
}
