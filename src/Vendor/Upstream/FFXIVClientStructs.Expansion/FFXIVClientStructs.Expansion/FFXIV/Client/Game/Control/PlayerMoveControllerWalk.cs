using System.Numerics;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.MoveControl;
using NativeVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;

[GenerateInterop]
[StructLayout(LayoutKind.Explicit, Size = 320)]
public unsafe partial struct PlayerMoveControllerWalk
{
    [FieldOffset(16)]
    public Vector3 MovementDirection;

    [FieldOffset(32)]
    public PlayerController* Parent;

    [FieldOffset(48)]
    public float MinSpeedFactor;

    [FieldOffset(52)]
    public float MaxSpeedFactor;

    [FieldOffset(56)]
    public float SpeedMultiplier;

    [FieldOffset(60)]
    public bool IsAutoRunForward;

    [FieldOffset(61)]
    public bool IsAutoRunStrafe;

    [FieldOffset(62)]
    public bool IsCameraRelativeMode;

    [FieldOffset(63)]
    public bool IsCameraOrientationActive;

    [FieldOffset(64)]
    public bool IsJumping;

    [FieldOffset(68)]
    public float CurrentSpeed;

    [FieldOffset(80)]
    public nint SpeedSource;

    [FieldOffset(88)]
    public float BaseMovementSpeed;

    [FieldOffset(136)]
    public bool IsMovementInput;

    [FieldOffset(144)]
    public float MovementDirRelToCharacterFacing;

    [FieldOffset(148)]
    public byte IsForced;

    /// <summary>玩家输入对应的世界坐标系移动方向，用于计算旋转移动的目标朝向。</summary>
    [FieldOffset(160)]
    public Vector3 MovementDirectionWorld;

    /// <summary>主动转向输入量，旋转移动时优先于世界坐标系移动方向。</summary>
    [FieldOffset(176)]
    public float RotationDirection;

    [FieldOffset(180)]
    public bool IsBackwardOrStrafe;

    [FieldOffset(184)]
    private void* InternalVtable1;

    [FieldOffset(192)]
    private void* InternalVtable2;

    [FieldOffset(200)]
    public fixed float SentinelFloat[5];

    /// <summary>步行控制器接收的强制移动类型，取自移动参数的类型字段。</summary>
    [FieldOffset(240)]
    public MoveController.ForcedMovementType ForcedMovementType;

    [FieldOffset(260)]
    public byte AutoTurnState;

    [FieldOffset(264)]
    private void* InternalVtable3;

    [FieldOffset(272)]
    public uint MovementState;

    [FieldOffset(276)]
    public float MovementLeft;

    [FieldOffset(280)]
    public float MovementForward;

    [FieldOffset(289)]
    public bool IsTurnLockedInCameraMode;

    [FieldOffset(290)]
    public bool ForceCameraOrientation;

    [FieldOffset(291)]
    public bool IsTurnLocked;

    [FieldOffset(292)]
    public bool IsMovementInputLocked;

    [FieldOffset(298)]
    public bool CameraTiltToggle;

    [MemberFunction("E8 ?? ?? ?? ?? 0F 28 F0 E9 ?? ?? ?? ?? 8B 81")]
    public partial float GetTargetSpeed();

    /// <summary>将强制移动目标、朝向及参数应用到本地玩家的步行控制器。</summary>
    /// <param name="destination">目标世界坐标，传入空指针时使用当前位置。</param>
    /// <param name="heading">目标朝向，单位为弧度。</param>
    /// <param name="parameters">分发时已初始化的强制移动参数。</param>
    [MemberFunction("48 8B C4 53 55 56 57 48 81 EC ?? ?? ?? ?? 4C 89 70")]
    public partial void ApplyForcedMovementTo(NativeVector3* destination, float heading, MoveController.ForcedMovementParams* parameters);

    [MemberFunction("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 75 78")]
    public partial bool IsAbleToSetMisdirectionState();

    [StaticAddress("48 8D 0D ?? ?? ?? ?? 45 0F 28 D4", 3)]
    public static partial PlayerMoveControllerWalk* Instance();
}
