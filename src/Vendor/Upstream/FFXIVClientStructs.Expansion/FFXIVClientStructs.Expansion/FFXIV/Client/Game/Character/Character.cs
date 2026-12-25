using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.MoveControl;
using FFXIVClientStructs.FFXIV.Common.Math;
using NativeCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Character;

[GenerateInterop]
[Inherits<NativeCharacter>]
[StructLayout(LayoutKind.Explicit, Size = 9072)]
public unsafe partial struct Character
{
    /// <summary>
    ///     向指定世界坐标发起强制移动，并将移动目标通知事件系统。
    /// </summary>
    /// <param name="destX">目标世界坐标的横轴分量。</param>
    /// <param name="destY">目标世界坐标的高度。</param>
    /// <param name="destZ">目标世界坐标的纵轴分量。</param>
    /// <param name="heading">目标朝向，单位为弧度。</param>
    /// <param name="parameters">强制移动参数，允许为空。</param>
    [MemberFunction("40 53 48 83 EC ?? 0F 57 C0 F3 0F 11 4C 24")]
    public partial void ForceMovementTo(float destX, float destY, float destZ, float heading, MoveController.ForcedMovementParams* parameters);

    /// <summary>
    ///     以坐标指针发起强制移动，用于表情动作转向和角色行为移动等流程。
    /// </summary>
    /// <param name="destination">目标世界坐标，事件系统会读取其三个分量。</param>
    /// <param name="heading">目标朝向，单位为弧度。</param>
    /// <param name="parameters">强制移动参数，允许为空。</param>
    [MemberFunction("48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 48 8B FA 0F 29 74 24")]
    public partial void ForceMovementToPosition(Vector3* destination, float heading, MoveController.ForcedMovementParams* parameters);

    /// <summary>
    ///     设置逻辑缩放，同步模型、碰撞半径及骨架定义的高度和特效倍率。
    /// </summary>
    /// <param name="scale">游戏对象的逻辑缩放。</param>
    [MemberFunction("48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 48 8B F9 E8 ?? ?? ?? ?? 48 8D 8F")]
    public partial void SetScale(float scale);
}
