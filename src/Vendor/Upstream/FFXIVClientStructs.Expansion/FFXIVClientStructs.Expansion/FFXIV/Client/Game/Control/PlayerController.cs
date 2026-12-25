using System.Numerics;
using FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control.MoveControl;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace FFXIVClientStructs.Expansion.FFXIV.Client.Game.Control;

[GenerateInterop]
[StructLayout(LayoutKind.Explicit, Size = 1424)]
public unsafe partial struct PlayerController
{
    [FieldOffset(16)]
    public PlayerMoveControllerWalk MoveControllerWalk;

    [FieldOffset(336)]
    public PlayerMoveControllerFly MoveControllerFly;

    [FieldOffset(512)]
    public MovementModeType MovementMode;

    [FieldOffset(472)]
    public float CachedWalkSpeed;

    [FieldOffset(476)]
    public float CachedRunSpeed;

    [FieldOffset(484)]
    public float WalkSpeedBlendDuration;

    [FieldOffset(488)]
    public float RunSpeedBlendDuration;

    [FieldOffset(492)]
    public int SpeedTransitionState;

    [FieldOffset(500)]
    public int MovementModeFlags;

    /// <summary>当前步行控制器正在执行的强制移动类型，移动结束时清零。</summary>
    [FieldOffset(508)]
    public MoveController.ForcedMovementType ActiveForcedMovementType;

    [FieldOffset(510)]
    public byte IsRunning;

    [FieldOffset(511)]
    public byte IsAutoMove;

    [FieldOffset(514)]
    private byte UnknownMoveFlag514;

    [FieldOffset(536)]
    public float WalkBlendCurrent;

    [FieldOffset(540)]
    public float WalkBlendPrevious;

    [FieldOffset(568)]
    public float RunBlendCurrent;

    [FieldOffset(572)]
    public float RunBlendPrevious;

    [FieldOffset(592)]
    private fixed byte MoveSubController592[116];

    [FieldOffset(708)]
    private byte UnknownFlag708;

    [FieldOffset(709)]
    private byte UnknownFlag709;

    [FieldOffset(710)]
    public byte IsMountedOrCompanion;

    [FieldOffset(720)]
    private fixed byte MoveSubController720A[36];

    [FieldOffset(756)]
    public byte IsLocalPlayerCached;

    [FieldOffset(757)]
    public byte IsRunningServerSide;

    [FieldOffset(758)]
    private fixed byte MoveSubController720B[26];

    [FieldOffset(768)]
    public int MovementPathState;

    [FieldOffset(784)]
    public float MoveDirX;

    [FieldOffset(788)]
    public float MoveDirZ;

    [FieldOffset(792)]
    public float PushInitialSpeed;

    [FieldOffset(796)]
    public float AnimMoveSpeedMul;

    [FieldOffset(800)]
    public float BlendEndY;

    [FieldOffset(804)]
    public float VerticalVelocity;

    [FieldOffset(808)]
    public float BurstDirX;

    [FieldOffset(812)]
    public float BurstDirZ;

    [FieldOffset(816)]
    public float AccumulatedTime;

    [FieldOffset(820)]
    public float BurstRemaining;

    [FieldOffset(824)]
    public float MaxSpeed;

    [FieldOffset(828)]
    public float FrameTimeLimit;

    [FieldOffset(832)]
    public float BlendElapsed;

    [FieldOffset(832)]
    public byte MoveMode;

    [FieldOffset(833)]
    public byte AnimCurveIndex;

    [FieldOffset(837)]
    public byte BlendAngleFlag;

    [FieldOffset(838)]
    public byte BlendPosComplete;

    [FieldOffset(839)]
    public byte BlendImmediateSet;

    [FieldOffset(840)]
    public uint TargetEntityID;

    [FieldOffset(844)]
    public uint TargetEntityIDHigh;

    [FieldOffset(848)]
    public bool MovementInputPending;

    [FieldOffset(849)]
    public bool MovementActive;

    [FieldOffset(853)]
    public bool ControlFlagByte5;

    [FieldOffset(854)]
    public bool ForceMovementReset;

    [FieldOffset(855)]
    public byte MovementHopType;

    [FieldOffset(856)]
    public bool PositionUpdateComplete;

    [FieldOffset(859)]
    public bool PositionUpdateFlag2;

    [FieldOffset(861)]
    public byte TurnSpeedFlags;

    [FieldOffset(864)]
    public float GainStatusSpeedParam;

    [FieldOffset(868)]
    public float PendingMoveSpeed;

    [FieldOffset(872)]
    public ushort GainStatusID;

    [FieldOffset(876)]
    private uint Padding876;

    [FieldOffset(880)]
    public void* MovementPathHandle;

    [FieldOffset(888)]
    private fixed byte UnknownPadding888[8];

    [FieldOffset(896)]
    private fixed byte VerticalSubController[8];

    [FieldOffset(904)]
    public void* StatusStructPtr;

    [FieldOffset(912)]
    private fixed byte ActionMoveSubController[8];

    [FieldOffset(920)]
    public void* ActionTypePtr;

    [FieldOffset(936)]
    public long TargetPositionX;

    [FieldOffset(944)]
    public long TargetPositionY;

    [FieldOffset(952)]
    public int TargetPositionZ;

    [FieldOffset(956)]
    public byte HasTargetFlag;

    [FieldOffset(960)]
    public fixed byte TargetExtraData[32];

    [FieldOffset(992)]
    public GameObject* ControlledChara;

    [FieldOffset(1004)]
    public uint ActionExtraParam;

    [FieldOffset(1008)]
    public byte ActionState;

    [FieldOffset(1009)]
    public byte CallbackIndex;

    [FieldOffset(1020)]
    public float DesiredSpeed;

    [FieldOffset(1024)]
    public float CurrentAbsoluteSpeed;

    [FieldOffset(1028)]
    public int MountTransitionState;

    [FieldOffset(1032)]
    public float CommandTimer;

    [FieldOffset(1036)]
    public int GroundClampCooldown;

    [FieldOffset(1040)]
    public byte SubMoveState;

    [FieldOffset(1041)]
    public ushort PositionSyncFlag;

    [FieldOffset(1072)]
    public GameObjectId FollowTargetIDStart;

    [FieldOffset(1080)]
    public byte BehaviorFlags;

    [FieldOffset(1081)]
    public byte SkipPhysicsFlags;

    [FieldOffset(1084)]
    public float CountdownTimer;

    [FieldOffset(1088)]
    public Vector3 SavedGroundPosition;

    [FieldOffset(1104)]
    public FollowRequest FollowRequestData;

    [FieldOffset(1120)]
    private void* FollowBehaviorVtable0;

    [FieldOffset(1128)]
    public byte SavedWalkingState;

    [FieldOffset(1129)]
    public ushort FollowMovementActive;

    [FieldOffset(1136)]
    private void* FollowBehaviorVtable1;

    [FieldOffset(1152)]
    public Vector3 FollowDestination;

    [FieldOffset(1168)]
    public Vector3 FollowLastKnownPosition;

    [FieldOffset(1200)]
    public GameObjectId FollowPrimaryTargetID;

    [FieldOffset(1208)]
    public GameObjectId FollowCurrentTargetID;

    [FieldOffset(1216)]
    public uint FollowWaypointIndex;

    [FieldOffset(1220)]
    public ushort FollowDistanceThreshold;

    [FieldOffset(1221)]
    public bool IsFollowBusy;

    [FieldOffset(1232)]
    private void* FollowBehaviorVtable2;

    [FieldOffset(1240)]
    public GameObjectId FollowSecondaryTargetID;

    [FieldOffset(1248)]
    private void* FollowBehaviorVtable3;

    [FieldOffset(1256)]
    public byte FollowStuckFlag;

    [FieldOffset(1264)]
    private fixed long AreaVfxRingBuffer[6];

    [FieldOffset(1312)]
    public long PathRequestHandle0;

    [FieldOffset(1320)]
    public long PathRequestHandle1;

    [FieldOffset(1328)]
    public uint ClientPathLayoutInstanceID;

    [FieldOffset(1332)]
    private uint Padding1332;

    [FieldOffset(1336)]
    public long MovementPathInstanceHandle;

    [FieldOffset(1344)]
    public long PathRequestHandle4;

    [FieldOffset(1352)]
    public long PathRequestHandle5;

    [FieldOffset(1360)]
    public long PathRequestHandle6;

    [FieldOffset(1368)]
    public long PathRequestHandle7;

    [FieldOffset(1376)]
    public long TimedMoveDispatchHandle;

    [FieldOffset(1392)]
    public long LastCollisionCheckTimestamp;

    [FieldOffset(1400)]
    public float CollisionPathGateFlag;

    [FieldOffset(1400)]
    public float FollowAreaVfxTimer;

    [FieldOffset(1404)]
    public uint FollowPermissionFlag;

    [FieldOffset(1408)]
    public uint ControlStateBitmask;

    public byte MoveState
    {
        get => (byte)(ControlStateBitmask >> 8);
        set => ControlStateBitmask = (ControlStateBitmask & 0xFFFF00FF) | ((uint)value << 8);
    }

    [FieldOffset(1413)]
    public byte ControlMode;

    [FieldOffset(1414)]
    private byte Field7636;

    [FieldOffset(1415)]
    public byte IsWalking;

    [FieldOffset(1416)]
    private fixed byte Field7638[8];

    [StaticAddress("48 8D 0D ?? ?? ?? ?? 0F B6 9A", 3)]
    public static partial PlayerController* Instance();

    /// <summary>尝试在当前区域起飞进入飞行状态。</summary>
    /// <returns>起飞请求成功触发时返回真，否则返回假。</returns>
    [MemberFunction("48 83 EC ?? E8 ?? ?? ?? ?? 85 C0 74 ?? 32 C0")]
    public static partial bool TryStartFlight();

    /// <summary>尝试从水面潜入水中进入潜水状态。</summary>
    /// <returns>下潜请求成功触发时返回真，否则返回假。</returns>
    [MemberFunction("48 89 5C 24 ?? 57 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 8B 1D ?? ?? ?? ?? 48 8D 54 24")]
    public partial bool TryStartDive();

    /// <summary>尝试从水下上浮至水面。</summary>
    /// <returns>上浮请求成功触发时返回真，否则返回假。</returns>
    [MemberFunction("48 89 5C 24 ?? 48 89 7C 24 ?? 4C 89 74 24 ?? 55 48 8D AC 24")]
    public partial bool TrySurface();

    /// <summary>取消当前进行中的自动控制移动状态。</summary>
    [MemberFunction("48 89 5C 24 ?? 57 48 83 EC ?? 48 8B D9 BF ?? ?? ?? ?? 0F B6 89")]
    public partial void CancelAutoControl();

    /// <summary>检查本地玩家控制器当前是否允许玩家自由移动。</summary>
    /// <returns>当前允许玩家移动时返回真，否则返回假。</returns>
    [MemberFunction
    (
        "48 83 EC ?? 83 B9 ?? ?? ?? ?? ?? 76 ?? 32 C0 48 83 C4 ?? C3 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 74 ?? F6 05 ?? ?? ?? ?? ?? 48 89 5C 24 ?? 74 ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 74 ?? B0 ?? EB ?? 32 C0 F6 D8 48 8D 0D ?? ?? ?? ?? 1B DB 45 33 C9 83 E3 ?? 44 8B C3 41 8D 51 ?? E8 ?? ?? ?? ?? 84 C0 74 ?? 45 33 C9 48 8D 0D ?? ?? ?? ?? 44 8B C3 41 8D 51 ?? E8 ?? ?? ?? ?? 84 C0 74 ?? 48 8B 5C 24 ?? B0 ?? 48 83 C4 ?? C3 48 8B 5C 24 ?? 32 C0 48 83 C4 ?? C3 CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC E9 ?? ?? ?? ?? CC CC CC CC CC CC CC CC CC CC CC 48 83 EC"
    )]
    public partial bool CanPlayerMove();

    /// <summary>检查指定的移动输入，方向受限状态同时检查水平移动和飞行操作。</summary>
    /// <param name="inputMask">需要检测的输入类别。</param>
    /// <returns>当前允许响应输入且检测到任一指定操作时返回真。</returns>
    [MemberFunction
    (
        "48 89 5C 24 ?? 57 48 83 EC ?? 48 8B D9 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 75 ?? 40 F6 C7 ?? 74 ?? 48 8B 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B C8 E8 ?? ?? ?? ?? 84 C0 75 ?? 83 3D ?? ?? ?? ?? ?? 74 ?? 40 F6 C7 ?? 74 ?? 80 BB ?? ?? ?? ?? ?? 74 ?? 48 8D 8B ?? ?? ?? ?? E8 ?? ?? ?? ?? 84 C0 74 ?? B0 ?? 48 8B 5C 24 ?? 48 83 C4 ?? 5F C3 48 8B 5C 24 ?? 32 C0 48 83 C4 ?? 5F C3 CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC CC F3 0F 10 89"
    )]
    public partial bool HasMovementInput(MovementInputMask inputMask);

    /// <summary>移动控制器检查输入时使用的类别掩码。</summary>
    [Flags]
    public enum MovementInputMask : byte
    {
        /// <summary>方向键、摇杆或同时按下鼠标左右键产生的移动输入。</summary>
        Directional = 1,

        /// <summary>飞行时的升降等操作。</summary>
        Flight = 2,

        /// <summary>方向受限状态所检查的全部移动操作。</summary>
        All = Directional | Flight
    }

    [MemberFunction("48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC ?? 48 8B D9 48 8B FA 0F B6 89")]
    private partial void InterruptFollowNative
    (
        FollowRequest* request
    );

    [MemberFunction("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 56 41 57 48 83 EC ?? 44 0F B6 7A 08")]
    private partial void StartFollowNative
    (
        FollowRequest* request
    );

    public void InterruptFollow()
    {
        fixed (FollowRequest* request = &FollowRequestData)
            InterruptFollowNative(request);
    }

    public void StartFollow()
    {
        fixed (FollowRequest* request = &FollowRequestData)
            StartFollowNative(request);
    }

    public void DisableTurnSpeedLimit() =>
        TurnSpeedFlags &= 0xF7;

    public enum MovementModeType
    {
        Ground  = 0,
        Fly     = 2,
        Dive    = 3,
        Special = 5
    }

    public enum ActionStateType
    {
        Idle          = 0,
        Casting       = 3,
        HotBarSwitch7 = 7,
        HotBarSwitch8 = 8,
        HotBarSwitch9 = 9
    }
}
