using FFXIVClientStructs.FFXIV.Common.Math;
using NativeMoveController = FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl.MoveController;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.MoveControl;

/// <summary>角色的移动控制器，负责分发和终止强制移动请求。</summary>
[GenerateInterop]
[Inherits<NativeMoveController>]
[StructLayout(LayoutKind.Explicit, Size = 1088)]
public unsafe partial struct MoveController
{
    /// <summary>当前跳跃与下落状态机的执行阶段。</summary>
    [FieldOffset(208)]
    public JumpPhase JumpState;

    /// <summary>将目标位置及朝向分发给本地玩家或其他角色的移动控制器。</summary>
    /// <param name="destination">目标世界坐标，为空时仅处理朝向。</param>
    /// <param name="heading">目标朝向，单位为弧度。</param>
    /// <param name="parameters">强制移动参数，为空时使用客户端默认参数。</param>
    [MemberFunction("48 8B C4 48 89 58 ?? 48 89 70 ?? 4C 89 70 ?? 55 48 8D 68 ?? 48 81 EC ?? ?? ?? ?? 0F 28 05")]
    public partial void ApplyForcedMovementTo(Vector3* destination, float heading, ForcedMovementParams* parameters);

    /// <summary>停止当前强制移动，清除目标位置、目标朝向和移动速度等控制数据。</summary>
    /// <param name="resetLocalControl">是否同时解除本地玩家的强制移动控制模式。</param>
    [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 48 8B B9 ?? ?? ?? ?? 33 ED")]
    public partial void ResetForcedMovement(bool resetLocalControl);

    /// <summary>角色发起强制移动时携带的参数，客户端会将其复制到移动控制器。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    public struct ForcedMovementParams
    {
        /// <summary>本次强制移动的目标速度。负一表示未指定速度。</summary>
        [FieldOffset(8)]
        public float Speed;

        /// <summary>强制转向的角速度参数，方向受限移动时为每秒两倍圆周率弧度。</summary>
        [FieldOffset(16)]
        public float TurnSpeed;

        /// <summary>本次移动请求的类型，决定步行控制器如何处理后续移动。</summary>
        [FieldOffset(48)]
        public ForcedMovementType Type;
    }

    /// <summary>客户端提交给移动控制器的强制移动类型。</summary>
    public enum ForcedMovementType : byte
    {
        /// <summary>默认类型，用于普通强制移动等请求。</summary>
        Default = 0,

        /// <summary>执行表情动作时朝向交互目标的转向请求。</summary>
        EmoteTurn = 6,

        /// <summary>由精神失常、旋转移动及濒死状态持续更新方向的移动。</summary>
        DirectionRestricted = 9,

        /// <summary>角色行为系统根据行为移动数据提交的移动或转向。</summary>
        Behavior = 11
    }

    /// <summary>角色跳跃与下落状态机的执行阶段。</summary>
    public enum JumpPhase
    {
        /// <summary>未处于跳跃或下落过程。</summary>
        None = 0,

        /// <summary>主动起跳前摇阶段，约持续0.066秒后进入上升阶段。</summary>
        Takeoff = 1,

        /// <summary>从边缘失足或陡坡滑落的起势阶段，随即转入下落阶段。</summary>
        FallStart = 2,

        /// <summary>离地后向上攀升的滞空阶段，垂直速度降至零或以下时转入下落阶段。</summary>
        Ascending = 3,

        /// <summary>离地后向下坠落的滞空阶段，触地时转入着陆阶段。</summary>
        Falling = 4,

        /// <summary>落地后的着陆恢复阶段，约持续0.066秒后回到空闲状态。</summary>
        Landing = 5
    }
}
