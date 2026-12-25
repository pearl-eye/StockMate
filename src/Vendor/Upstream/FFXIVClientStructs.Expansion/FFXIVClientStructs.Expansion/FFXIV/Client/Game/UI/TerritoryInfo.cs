using FFXIVClientStructs.FFXIV.Client.Graphics.Vfx;
using NativeTerritoryInfo = FFXIVClientStructs.FFXIV.Client.Game.UI.TerritoryInfo;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.UI;

/// <summary>当前区域信息及本地玩家的移动方向光标。</summary>
[GenerateInterop]
[Inherits<NativeTerritoryInfo>]
[StructLayout(LayoutKind.Explicit, Size = 96)]
public unsafe partial struct TerritoryInfo
{
    /// <summary>本地玩家当前显示的方向光标特效，未显示时为空。</summary>
    [FieldOffset(56)]
    public VfxData* DirectionIndicatorVFX;

    /// <summary>精神失常、旋转移动及濒死状态共用的水平移动方向，单位为弧度。</summary>
    [FieldOffset(64)]
    public float RestrictedMovementDirection;

    /// <summary>停止本地玩家的方向光标特效，解除监听并清空特效实例。</summary>
    [MemberFunction
    (
        "40 53 48 83 EC ?? 48 8B D9 48 8B 49 ?? 48 85 C9 74 ?? BA ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 4B ?? 33 D2 E8 ?? ?? ?? ?? 48 C7 43 ?? ?? ?? ?? ?? 48 83 C4 ?? 5B C3 CC CC CC CC CC CC CC CC CC CC CC 48 8B 49"
    )]
    public partial void ClearLocalPlayerAreaVFX();

    /// <summary>本地玩家方向光标对应的特效表行号。</summary>
    public enum DirectionIndicator : uint
    {
        /// <summary>精神失常时在停止移动期间旋转的光标。</summary>
        RotatingCursor = 536,

        /// <summary>旋转移动时随玩家输入有限转向的光标。</summary>
        Spinning = 1307
    }
}
