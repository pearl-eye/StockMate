using NativeStatusManager = FFXIVClientStructs.FFXIV.Client.Game.StatusManager;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game;

/// <summary>
///     提供状态管理器中按效果参数汇总的扩展接口。
/// </summary>
[GenerateInterop]
[Inherits<NativeStatusManager>]
[StructLayout(LayoutKind.Explicit, Size = 992)]
public unsafe partial struct StatusManager
{
    /// <summary>
    ///     遍历当前有效状态并汇总指定效果参数类型的参数值，非部队特效优先于部队特效且不叠加。
    /// </summary>
    /// <param name="paramEffect">Status 表中的 ParamEffect 编号。</param>
    /// <returns>生效的参数汇总值；若无匹配状态则返回零。</returns>
    [MemberFunction("40 55 56 57 48 83 EC ?? 33 FF")]
    public partial int CalculateEffectParamSum(int paramEffect);

    /// <summary>精神失常分支调用方向受限移动许可检查后的返回地址。</summary>
    [StaticAddress("BA ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? 0F B6 D8 E8 ?? ?? ?? ?? 84 C0 74", [])]
    public static partial byte* RotatingCursorCheckReturnAddress();

    /// <summary>旋转移动分支调用方向受限移动许可检查后的返回地址。</summary>
    [StaticAddress("84 C0 0F 84 ?? ?? ?? ?? BA ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 0F 84", [])]
    public static partial byte* SpinningCheckReturnAddress();

    /// <summary>濒死分支调用方向受限移动许可检查后的返回地址。</summary>
    [StaticAddress("BA ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? 0F B6 D8 E8 ?? ?? ?? ?? 84 C0 0F 84", [])]
    public static partial byte* FixedHeadingCheckReturnAddress();

    /// <summary>参与客户端方向受限移动判定的状态编号。</summary>
    public enum RestrictedMovementStatus : ushort
    {
        /// <summary>停止移动时光标旋转的精神失常。</summary>
        Misdirection = 1422,

        /// <summary>只能沿获得状态时的朝向移动的濒死状态。</summary>
        AtDeathsDoor = 2738,

        /// <summary>必须持续前进且转向速度受限的旋转移动。</summary>
        Spinning = 2973,

        /// <summary>与精神失常共用旋转光标的状态3694。</summary>
        Misdirection3694 = 3694,

        /// <summary>与旋转移动共用持续前进逻辑的状态3702。</summary>
        Spinning3702 = 3702,

        /// <summary>与精神失常共用旋转光标的状态3909。</summary>
        Misdirection3909 = 3909
    }
}
