using System.Collections.Generic;
using Project.Core.Combat;
using Project.Core.Events;
using Project.Simulation.Combat;
using UnityEngine;


namespace Project.Simulation.Player
{
    /// <summary>
    /// 每幀由 View 層打包餵入 60Hz 模擬核心的 0 GC 輸入包裹
    /// </summary>
    public struct PlayerInputFrame
    {
        public Vector2 MoveInput;           // WASD 方向鍵數值
        public Vector3 CameraForwardXZ;     // 攝影機往前看的方向
        public Vector3 CameraRightXZ;       // 攝影機往右看的方向
        public bool IsShiftHeld;            // 長按 Shift 閃避後奔跑
        public bool IsDoubleTapRunHeld;  // 雙擊 W 後持續按住的跑步
        public bool DodgePressed;           // 本幀按下 Shift 閃避

        // Phase 2 戰鬥按鍵邊緣觸發
        public bool BasicAttackPressed;
        public bool Skill1Pressed;
        public bool SkillP2ressed;
        public bool ExSpecialPressed;
    }

    /// <summary>
    /// 角色色物理位移執行器介面
    /// </summary>
    public interface ICharaterMover
    {
        Vector3 Position {get;} // 世界座標
        Quaternion Rotation {get;} // 角色面向角度
        bool IsGrounded {get;} // 角色是否著地
        void Move (Vector3 motion); // 角色移動
        void SetRotation(Quaternion rotation); // 角色轉動
        void Teleport(Vector3 position, Quaternion rotation); // 角色傳送
    }
    
    /// <summary>
    /// 玩家 3C 移動、中鍵鎖定 2D 橫移與 0ms 雙段閃避模擬核心（60Hz 固定步長）。
    /// </summary>
    public sealed class PlayerLocomotionSim : ISimulationTickable
    {
        // 移動與手感參數 ==
        private const float WalkSpeed = 4.2f;   // 走路速度
        private const float RunSpeed = 7.5f; // 奔跑速度
        private const float DodgeSpeed = 8f; // 閃避速度
        private const float Gravity = -25f;     // 重力加速度
        private const float TurnSpeedDeg = 720f;// 角色轉身速度

        private const int DodgeDurationTicks = 16;
        private const int DodgeInvincibleTicks = 12;
        private const int DodgeCooldownTicks = 48;
        private const int MaxConsecutiveDodges = 2;

        // 子模組
        private readonly ICharaterMover _mover;             // 負責 真去移動角色
        private readonly TargetLockSystem _lockSystem;      // 負責 鎖定敵人
        private readonly CharacterActionHFSM _actionHfsm;

        private IReadOnlyList<ICombatTarget> _combatTargets;

        private PlayerInputFrame _latestInput;

        // 高刷螢幕（144Hz / 240Hz）可能出現單幀 0 Tick，對所有邊緣按鍵採 OR 鎖存防止吃鍵
        private bool _pendingDodgeEdge;
        private bool _pendingBasicEdge;
        private bool _pendingSkill1Edge;
        private bool _pendingSkill2Edge;
        private bool _pendingExEdge;

        
        private float _verticalVelocity;
        private Vector3 _dodgeDirXZ = Vector3.forward;
        private int _dodgeRemainingTicks;
        private int _dodgeChargesUsed;
        private int _dodgeCooldownEndTick = -1;
        private int _dodgeInvincibleUntilTick = -1;

        public WorldZoneType CurrentZone {get; private set;} = WorldZoneType.Lobby;
        public BasicActionState CurrentState {get; private set;} = BasicActionState.Idle;
        public CharacterActionHFSM ActionHfsm => _actionHfsm;
        public CharacterPresenceState CurrentPresence => _actionHfsm.Presensce;

        // 移動用快取
        public Vector3 PrevPosition {get; private set;}
        public Vector3 CurrPosition {get; private set;}
        public Quaternion PrevRotation {get; private set;}
        public Quaternion CurrRotation {get; private set;}
        public bool SkipInterpolationThisFrame {get; set;}
        public Vector2 AnimMoveLocal {get; private set;}

        public bool IsInvincible(int currentTick) =>
            currentTick <= _dodgeInvincibleUntilTick || _actionHfsm.IsInvincible;

        public PlayerLocomotionSim(
            ICharaterMover mover,
            TargetLockSystem lockSystem,
            int characterEntityId = 1
        )
        {
            _mover = mover;
            _lockSystem = lockSystem;
            _actionHfsm = new CharacterActionHFSM(characterEntityId, inputBufferSconds: 0.15f);

            PrevPosition = CurrPosition = _mover.Position;
            PrevRotation = CurrRotation = _mover.Rotation;
        }

        public void BindLodout(CharacterLoadoutConfig loadout) => _actionHfsm.BindLoadout(loadout);
        public void SetCombatTargets(IReadOnlyList<ICombatTarget> targets) => _combatTargets = targets;
        public void ConfigureCollisionMasks(LayerMask obstacleMask, LayerMask groundMask) =>
            _actionHfsm.ConfigureCollisionMasks(obstacleMask, groundMask);

        
        public void SetInput(in PlayerInputFrame input)
        {
            _latestInput = input;
            if(input.DodgePressed) _pendingDodgeEdge = true;
            if(input.BasicAttackPressed) _pendingBasicEdge = true;
            if(input.Skill1Pressed) _pendingSkill1Edge = true;
            if(input.SkillP2ressed) _pendingSkill2Edge = true;
            if(input.ExSpecialPressed) _pendingExEdge = true;
        }

        
        public void SetZone(WorldZoneType zone)
        {
            if(CurrentZone == zone) return;
            CurrentZone = zone;

            if(zone == WorldZoneType.Lobby)
            {
                _lockSystem?.ClearLock();
                _actionHfsm.CancelCurrentSkillTo(ActionStateId.Idle);
                _actionHfsm.ClearInputBuffer();
                _dodgeRemainingTicks = 0;
                
            }

            EventBus.Publish(new ZoneChangeEvent(zone));
        }

        public void SetPresence(CharacterPresenceState state)
        {
            _actionHfsm.SetPresence(state);
        }

        public void ForceDismissOffField()
        {
            _actionHfsm.CancelCurrentSkillTo(ActionStateId.Idle);
            _actionHfsm.ClearInputBuffer();
            _dodgeRemainingTicks = 0;
            _actionHfsm.SetPresence(CharacterPresenceState.offField);
        }

        public void PrepareForSwapIn()
        {
            _actionHfsm.CancelCurrentSkillTo(ActionStateId.Idle);
            _actionHfsm.ClearInputBuffer();
            _dodgeRemainingTicks = 0;
            _pendingDodgeEdge = false;  
            _pendingBasicEdge = false;
            _pendingSkill1Edge = false;
            _pendingSkill2Edge = false;
            _pendingExEdge = false;
        }
        
        /// <summary>
        /// 角色傳送
        /// </summary>
        public void TeleportTo(Vector3 position, Quaternion rotation)
        {
            // 傳送瞬移前歸零垂直速度，避免從斜坡或空中進入傳送門時把殘留墜落速度帶到目的地
            _verticalVelocity = 0f;
            _mover.Teleport(position, rotation); // 執行傳送
            PrevPosition = CurrPosition = position;
            PrevRotation = CurrRotation = rotation;
            SkipInterpolationThisFrame = true;   // 切換成傳送狀態
        }        

        /// <summary>
        /// 每幀必須先呼叫
        /// 更新上一幀Position和Rotation
        /// </summary>
        public void CapturePreviousState()
        {
            PrevPosition = CurrPosition;
            PrevRotation = CurrRotation;
        }

        /// <summary>
        /// 核心
        /// 計算移動
        /// </summary>
        public void OnFixedTick(int currentTick, float fixedDeltaTime)
        {
            if(_actionHfsm.Presensce == CharacterPresenceState.offField) return;

            if(_actionHfsm.Presensce == CharacterPresenceState.OnField_Residual)
            {
                TickRasidualAction(currentTick, fixedDeltaTime);
                return;
            }

            // 1. 將高刷鎖存的邊緣按鍵按優先級寫入 150ms 緩衝（先清鎖存旗標）
            FlushLatchedInputsToBuffer(currentTick);

            // 2. 校驗中鍵鎖定合法性（25m 自動解鎖／進 Lobby 解鎖）
            _lockSystem?.ValidateLock(_mover.Position, CurrentZone);

            // 3. 計算相機相對世界移動方向
            Vector3 moveDirWorld = ComputeWorldMoveDir();
            bool hasMoveInput = moveDirWorld.sqrMagnitude > 0.001f;
            bool canDodgeNow = CurrentZone == WorldZoneType.Battle && CanStartDodge(currentTick);

            // 4. 正在閃避中：跑完雙段閃避位移
            if(_dodgeRemainingTicks > 0)
            {
                TickDodge(currentTick, fixedDeltaTime, moveDirWorld, hasMoveInput);
                SyncTransformSnapshot();
                return;
            }

            // 5. 推進第三層戰鬥 HFSM（處理起手、招式時間軸、Motion Warping、瞬移與取消）
            Vector3 desiredSkillForward = hasMoveInput ? moveDirWorld : (_mover.Rotation * Vector3.forward);
            SkillTickResult skillResult = _actionHfsm.Tick(
                currentTick,
                CurrentZone,
                hasMoveInput,
                canDodgeNow,
                _mover.Position,
                desiredSkillForward,
                _lockSystem?.CurrentTarget,
                _combatTargets
            );

            // 5a. 透過預輸入或取消觸發 0ms 瞬發閃避
            if(skillResult.TriggeredDodge && canDodgeNow)
            {
                StartDodge(currentTick, moveDirWorld, hasMoveInput);
                TickDodge(currentTick, fixedDeltaTime, moveDirWorld, hasMoveInput);
                SyncTransformSnapshot();
                return;
            }

            // 5b. 拳系三步驟防卡牆瞬移（強制標記 SkipInterpolation 防拉影）
            if(skillResult.TriggerTeleport)
            {
                Quaternion targetRot = skillResult.HasRotationOverride ? skillResult.OverrideRotation : _mover.Rotation;
                TeleportTo(skillResult.TeleportPosition, targetRot);
                AnimMoveLocal = Vector2.zero;
                return;
            }

            // 5c. 招式播映中：套用曲線位移／朝向對齊與重力，鎖定一般走路
            if(_actionHfsm.IsInSkillAction)
            {
                if(skillResult.HasRotationOverride)
                {
                    _mover.SetRotation(skillResult.OverrideRotation);
                }

                ApplyGravity(fixedDeltaTime);
                Vector3 motion = skillResult.HorizontalDisplacement + new Vector3(0f, _verticalVelocity * fixedDeltaTime, 0f);
                _mover.Move(motion);

                AnimMoveLocal = Vector2.zero;
                SetBasicState(BasicActionState.Idle);
                SyncTransformSnapshot();
                return;
            }

            // 6. 一般 3C 移動／疾跑／鎖定 2D 橫移（Phase 1 完整手感）
            TickLocomotion(fixedDeltaTime, moveDirWorld, hasMoveInput);
            SyncTransformSnapshot();
        }

        private void FlushLatchedInputsToBuffer(int currentTick)
        {
            if(_pendingDodgeEdge)
            {
                _actionHfsm.PushInput(BufferedActionType.Dodge, currentTick, CurrentZone);
            }
            else if(_pendingExEdge)
            {
                _actionHfsm.PushInput(BufferedActionType.ExSpecial, currentTick, CurrentZone);
            }
            else if(_pendingSkill2Edge)
            {
                _actionHfsm.PushInput(BufferedActionType.Skill2, currentTick, CurrentZone);
            }
            else if(_pendingSkill1Edge)
            {
                _actionHfsm.PushInput(BufferedActionType.SpeciaSkill, currentTick, CurrentZone);
            }
            else if(_pendingBasicEdge)
            {
                _actionHfsm.PushInput(BufferedActionType.BasicAttack, currentTick, CurrentZone);
            }

            _pendingDodgeEdge = false;
            _pendingBasicEdge = false;
            _pendingExEdge = false;
            _pendingSkill1Edge = false;
            _pendingSkill2Edge = false;
        }

        private bool CanStartDodge(int currentTick)
        {
            if(currentTick < _dodgeCooldownEndTick) return false;
            if(_dodgeChargesUsed >= MaxConsecutiveDodges)
            {
                _dodgeChargesUsed = 0;
            }
            return true;
        }

        private void StartDodge(int currentTick, Vector3 moveDirWorld, bool hasMoveInput)
        {
            _actionHfsm.CancelCurrentSkillTo(ActionStateId.Dodge);

            _dodgeDirXZ = hasMoveInput ? moveDirWorld : (_mover.Rotation * Vector3.forward);
            _dodgeDirXZ.y = 0f;
            if(_dodgeDirXZ.sqrMagnitude < 0.001f) _dodgeDirXZ = Vector3.forward;
            _dodgeDirXZ.Normalize();

            _mover.SetRotation(Quaternion.LookRotation(_dodgeDirXZ, Vector3.up));
            _dodgeRemainingTicks = DodgeDurationTicks;
            _dodgeInvincibleUntilTick = currentTick + DodgeInvincibleTicks;

            _dodgeChargesUsed++;
            if(_dodgeChargesUsed >= MaxConsecutiveDodges)
            {
                _dodgeCooldownEndTick = currentTick + DodgeDurationTicks + DodgeCooldownTicks;
            }

            SetBasicState(BasicActionState.Dodge, forceBroadcast: true);
        }

        private void TickDodge(int currentTick, float dt, Vector3 moveDirWorld, bool hasMoveInput)
        {
            ApplyGravity(dt);
            Vector3 motion = _dodgeDirXZ * (DodgeSpeed * dt) + new Vector3(0f, _verticalVelocity * dt, 0f);
            _mover.Move(motion);
            AnimMoveLocal = new Vector2(0f, 2f);

            _dodgeRemainingTicks--;
            if(_dodgeRemainingTicks <= 0)
            {
                if(hasMoveInput && _latestInput.IsShiftHeld)
                {
                    SetBasicState(BasicActionState.Run);
                }
                else
                {
                    SetBasicState(hasMoveInput ? BasicActionState.Walk : BasicActionState.Idle);
                }
            }
        }

        private void TickLocomotion(float dt, Vector3 moveDirWorld, bool hasMvoeInput)
        {
            if(!hasMvoeInput)
            {
                ApplyGravity(dt);
                _mover.Move(new Vector3(0f, _verticalVelocity * dt, 0f));

                if(_lockSystem != null && _lockSystem.HasTarget)
                {
                    FaceTowardsTarget(_lockSystem.CurrentTarget.LockPointPosition, dt);
                }

                AnimMoveLocal = Vector2.zero;
                SetBasicState(BasicActionState.Idle);
                return;
            }

            bool isRunning = _latestInput.IsShiftHeld || _latestInput.IsDoubleTapRunHeld;
            float speed = isRunning ? RunSpeed : WalkSpeed;

            bool isLockedStrafe = !isRunning && _lockSystem != null && _lockSystem.HasTarget;
            if(isLockedStrafe)
            {
                FaceTowardsTarget(_lockSystem.CurrentTarget.LockPointPosition, dt);
                Vector3 localDir = Quaternion.Inverse(_mover.Rotation) * moveDirWorld;
                AnimMoveLocal = new Vector2(localDir.x, localDir.z);
            }
            else
            {
                Quaternion targetRot = Quaternion.LookRotation(moveDirWorld, Vector3.up);

                if(CurrentState == BasicActionState.Idle)
                {
                    _mover.SetRotation(targetRot);
                }
                else
                {
                    _mover.SetRotation(Quaternion.RotateTowards(_mover.Rotation, targetRot, TurnSpeedDeg * dt));
                }

                AnimMoveLocal = new Vector2(0f, isRunning ? 2f : 1f);
            }

            ApplyGravity(dt);
            Vector3 motion = moveDirWorld * (speed * dt) + new Vector3(0f, _verticalVelocity * dt, 0f);
            _mover.Move(motion);

            SetBasicState(isRunning ? BasicActionState.Run : BasicActionState.Walk);
        }

        private Vector3 ComputeWorldMoveDir()
        {
            Vector2 input = _latestInput.MoveInput;
            if(input.sqrMagnitude < 0.001f) return Vector2.zero;

            Vector3 dir = _latestInput.CameraForwardXZ * input.y + _latestInput.CameraRightXZ * input.x;
            dir.y = 0f;
            float mag = dir.magnitude;
            return mag > 0.001f ? dir / mag : Vector3.zero;
        }

        private void FaceTowardsTarget(Vector3 targetPos, float dt)
        {
            Vector3 toTarget = targetPos - _mover.Position;
            toTarget.y = 0f;
            if(toTarget.sqrMagnitude < 0.0001f) return;

            Quaternion lookRot = Quaternion.LookRotation(toTarget.normalized, Vector3.up);
            _mover.SetRotation(Quaternion.RotateTowards(_mover.Rotation, lookRot, TurnSpeedDeg * dt));
        }

        private void ApplyGravity(float dt)
        {
            if(_mover.IsGrounded && _verticalVelocity < 0f)
            {
                _verticalVelocity = -2f;
            }
            else
            {
                _verticalVelocity += Gravity * dt;
            }
        }

        private void SyncTransformSnapshot()
        {
            CurrPosition = _mover.Position;
            CurrRotation = _mover.Rotation;
        }

        private void SetBasicState(BasicActionState next, bool forceBroadcast = false)
        {
            if(!forceBroadcast && CurrentState == next) return;
            BasicActionState prev = CurrentState;
            CurrentState = next;
            EventBus.Publish(new PlayerActionStateChangedEvent(prev, next));
        }

        public void TickRasidualAction(int currentTick, float fixedDeltaTime)
        {
            Project.Core.Debugging.RuntimeDebugDraw.DrawCylinderXZ(
                _mover.Position, 0.55f, 1.85f, new Color(0.75f, 0.25f, 1f, 0.9f), fixedDeltaTime * 1.5f
            );

            Vector3 residualForward = _mover.Rotation * Vector3.forward;
            SkillTickResult skillResult = _actionHfsm.Tick(
                currentTick,
                CurrentZone,
                hasMoveInput: false,
                canDodgeNow : false,
                _mover.Position,
                residualForward,
                _lockSystem?.CurrentTarget,
                _combatTargets
            );
            
            if(skillResult.TriggerTeleport)
            {
                Quaternion targetRot = skillResult.HasRotationOverride ? skillResult.OverrideRotation : _mover.Rotation;
                TeleportTo(skillResult.TeleportPosition, targetRot);
                return;
            }

            if(skillResult.HasRotationOverride)
            {
                _mover.SetRotation(skillResult.OverrideRotation);
            }

            ApplyGravity(fixedDeltaTime);
            Vector3 motion = skillResult.HorizontalDisplacement + new Vector3(0f, _verticalVelocity * fixedDeltaTime, 0f);
            _mover.Move(motion);

            AnimMoveLocal = Vector2.zero;
            SyncTransformSnapshot();
        }
    }
}