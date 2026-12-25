namespace AddonToolkit.Enums;

/// <summary>
///     附着界面跟随宿主界面尺寸的方式。
/// </summary>
[Flags]
public enum HostSizeSyncMode
{
    /// <summary>
    ///     不跟随宿主尺寸。
    /// </summary>
    None = 0,

    /// <summary>
    ///     宽度与宿主一致。
    /// </summary>
    Width = 1 << 0,

    /// <summary>
    ///     高度与宿主一致。
    /// </summary>
    Height = 1 << 1,

    /// <summary>
    ///     宽度与高度均与宿主一致。
    /// </summary>
    Both = Width | Height
}
