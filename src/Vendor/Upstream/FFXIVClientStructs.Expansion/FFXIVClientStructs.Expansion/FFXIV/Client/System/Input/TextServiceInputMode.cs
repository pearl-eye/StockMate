namespace FFXIVClientStructs.Expansion.FFXIV.Client.System.Input;

/// <summary>
///     游戏输入服务使用的输入模式。名称描述日语输入法的典型表现，其他语言由系统输入法解释转换标志。
/// </summary>
public enum TextServiceInputMode : uint
{
    /// <summary>直接输入，关闭 Windows 输入法。</summary>
    Direct = 0,

    /// <summary>本地语言输入，日语通常为全角平假名。</summary>
    Native = 1,

    /// <summary>全角片假名，设置本地语言、片假名和全角转换标志。</summary>
    FullWidthKatakana = 2,

    /// <summary>全角字母数字，设置全角转换标志。</summary>
    FullWidthAlphanumeric = 3,

    /// <summary>半角片假名，设置本地语言和片假名转换标志。</summary>
    HalfWidthKatakana = 4,

    /// <summary>半角字母数字，清除低四位转换标志后重新检测实际模式。</summary>
    HalfWidthAlphanumeric = 5
}
