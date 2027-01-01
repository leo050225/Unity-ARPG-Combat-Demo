using System.Collections.Generic;
using Project.Core.Combat;
using Project.Core.Events;
using Project.Simulation.Combat;
using UnityEngine;

namespace Project.Simulation.Player
{
    /// <summary>
    /// 單一渲染幀的輸入資料快照
    /// </summary>
    public struct PlayerInputFrame
    {
        public Vector2 MoveInput;           // WASD 方向鍵數值
        public Vector3 CameraForwardXZ;     // 攝影機往前看的方向
        public Vector3 CameraRightXZ;       // 攝影機往右看的方向
        public bool IsShiftHeld;            // 長按 Shift 閃避後奔跑
        public bool IsDoubleTapRunHeld;     // 雙擊 W 後持續按住的跑步
        public bool DodgePressed;           // 本幀按下 Shift 閃避

        // 戰鬥動作按鍵
        public bool BasicAttackPressed;     // 普攻
        public bool Skill1Pressed;          // 技能1
        public bool SkillP2ressed;          // 技能2
        public bool ExSpecialPressed;       // 特殊技
    }

    /// <summary>
    /// 角色實體位移與姿態執行介面
    /// PlayerViewController 實作
    /// </summary>
    public interface ICharaterMover
    {
        Vector3 Position {get;}                                 // 世界座標
        Quaternion Rotation {get;}                              // 角色面向角度
        bool IsGrounded {get;}                                  // 角色是否著地
        void Move (Vector3 motion);                             // 角色移動
        void SetRotation(Quaternion rotation);                  // 設定角色轉向
        void Teleport(Vector3 position, Quaternion rotation);   // 角色傳送/瞬移
    }
    
    /// <summary>
    /// 單一玩家角色的 60Hz 邏輯大腦
    /// </summary>
    public sealed class PlayerLocomotionSim : ISimulationTickable
    {
        // 基礎移動與物理手感
        private const float WalkSpeed = 4.2f;   // 一般行走與鎖定橫移速度
        private const float RunSpeed = 7.5f;    // 奔跑速度
        private const float DodgeSpeed = 8f;    // 閃避衝刺水平速度
        private const float Gravity = -25f;     // 重力加速度
        private const float TurnSpeedDeg = 720f;// 移動中轉向與鎖定朝敵的角速度

        // 雙段閃避時序
        private const int DodgeDurationTicks = 16;  // 單次閃避位移總長
        private const int DodgeInvincibleTicks = 12;// 閃避前段無敵幀長度
        private const int DodgeCooldownTicks = 48;  // 連閃兩次後的冷卻時間
        private const int DodgeChainWindowTicks = 60; // 1.00s 連閃視窗（超過未連閃則次數歸零）
        private const int MaxConsecutiveDodges = 2; // 進入冷卻前允許連續施放的最大閃避次數

        // 子系統
        private readonly ICharaterMover _mover;             // 表現層身體執行器
        private readonly TargetLockSystem _lockSystem;      // 索敵管理器
        private readonly CharacterActionHFSM _actionHfsm;   // 第三層狀態機 角色動作

        // 可攻擊目標清單
        private IReadOnlyList<ICombatTarget> _combatTargets;

        // 最新渲染幀的操作輸入
        private PlayerInputFrame _latestInput;

        // 高刷螢幕（144Hz / 240Hz）可能出現單幀 0 Tick，對所有邊緣按鍵採 OR 鎖存防止吃鍵
        private bool _pendingDodgeEdge;
        private bool _pendingBasicEdge;
        private bool _pendingSkill1Edge;
        private bool _pendingSkill2Edge;
        private bool _pendingExEdge;

        // 動態物理與閃避執行期狀態
        private float _verticalVelocity;                // 當前垂直速度
        private Vector3 _dodgeDirXZ = Vector3.forward;  // 本次閃避鎖定的水平方向單位向量

        private int _dodgeRemainingTicks;               // 當前閃避剩餘的位移 Tick 數
        private int _dodgeChargesUsed;                  // 本輪已消耗的連續閃避次數
        private int _dodgeCooldownEndTick = -1;         // 閃避冷卻解除的目標 Tick 編號
        private int _dodgeInvincibleUntilTick = -1;     // 閃避無敵幀截止的目標 Tick 編號
        private int _lastDodgeEndTick = -1; // 上一次閃避結束的邏輯 Tick

        // 對外快取
        public WorldZoneType CurrentZone {get; private set;} = WorldZoneType.Lobby;
        public ActionStateId CurrentState {get; private set;} = ActionStateId.Idle;
        public CharacterActionHFSM ActionHfsm => _actionHfsm;
        public CharacterPresenceState CurrentPresence => _actionHfsm.Presensce;

        public int DodgeSequenceId { get; private set; }

        // 前後 2Tick 位置與旋轉快照
        public Vector3 PrevPosition {get; private set;}
        public Quaternion PrevRotation {get; private set;}
        public Vector3 CurrPosition {get; private set;}
        public Quaternion CurrRotation {get; private set;}

        // 瞬移單幀跳過插值旗標
        public bool SkipInterpolationThisFrame {get; set;}

        // 角色局部空間的 2D 移動向量 給Animator動畫使用的參數
        public Vector2 AnimMoveLocal {get; private set;}

        /// <summary>整合判斷角色在指定 Tick 是否處於無敵狀態</summary>
        public bool IsInvincible(int currentTick) =>
            currentTick < _dodgeInvincibleUntilTick || _actionHfsm.IsInvincible;

        public PlayerLocomotionSim(
            ICharaterMover mover,
            TargetLockSystem lockSystem,
            int characterEntityId = 1
        )
        {
            _mover = mover;
            _lockSystem = lockSystem;
            // 緩衝設定為 0.20秒 寬鬆的連段與取消銜接手感
            _actionHfsm = new CharacterActionHFSM(characterEntityId, 0.2f);

            PrevPosition = CurrPosition = _mover.Position;
            PrevRotation = CurrRotation = _mover.Rotation;
        }

        /// <summary>綁定角色職業配置</summary>
        public void BindLodout(CharacterLoadoutConfig loadout) => _actionHfsm.BindLoadout(loadout);

        /// <summary>更新場上可攻擊目標</summary>
        public void SetCombatTargets(IReadOnlyList<ICombatTarget> targets) => _combatTargets = targets;

        /// <summary>轉發障礙物與地形圖層遮罩給 HFSM</summary>
        public void ConfigureCollisionMasks(LayerMask obstacleMask, LayerMask groundMask) =>
            _actionHfsm.ConfigureCollisionMasks(obstacleMask, groundMask);

        
        /// <summary>
        /// View層 持續更新指令輸入
        /// </summary>
        public void SetInput(in PlayerInputFrame input)
        {
            _latestInput = input;
            if(input.DodgePressed) _pendingDodgeEdge = true;
            if(input.BasicAttackPressed) _pendingBasicEdge = true;
            if(input.Skill1Pressed) _pendingSkill1Edge = true;
            if(input.SkillP2ressed) _pendingSkill2Edge = true;
            if(input.ExSpecialPressed) _pendingExEdge = true;
        }

        /// <summary>
        /// 切換角色所處區域
        /// </summary>
        public void SetZone(WorldZoneType zone)
        {
            if(CurrentZone == zone) return;
            CurrentZone = zone;

            // 在安全區 強制收尾 解除鎖定 中斷招式 清空預輸入 終止閃避
            if(zone == WorldZoneType.Lobby)
            {
                _lockSystem?.ClearLock();
                _actionHfsm.CancelCurrentSkillTo(ActionStateId.Idle);
                _actionHfsm.ClearInputBuffer();
                _dodgeRemainingTicks = 0;
                
            }

            EventBus.Publish(new ZoneChangeEvent(zone));
        }

        /// <summary>
        /// 設定第二層角色在場權狀態
        /// </summary>
        public void SetPresence(CharacterPresenceState state)
        {
            _actionHfsm.SetPresence(state);
        }

        /// <summary>
        /// 強制將角色打斷並遣返離場
        /// 切人時 舊角色沒有在出招
        /// </summary>
        public void ForceDismissOffField()
        {
            _actionHfsm.CancelCurrentSkillTo(ActionStateId.Idle);
            _actionHfsm.ClearInputBuffer();
            _dodgeRemainingTicks = 0;
            _actionHfsm.SetPresence(CharacterPresenceState.OffField);
        }

        /// <summary>
        /// 角色即將被切上場前的清場準備
        /// </summary>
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
        /// 邏輯層權威瞬移
        /// </summary>
        public void TeleportTo(Vector3 position, Quaternion rotation)
        {
            // 清除殘留墜落速度
            _verticalVelocity = 0f;
            _mover.Teleport(position, rotation); // 執行傳送
            PrevPosition = CurrPosition = position;
            PrevRotation = CurrRotation = rotation;
            SkipInterpolationThisFrame = true;   // 切換成傳送狀態
        }        

        /// <summary>
        /// ISimulationTickable 階段一
        /// 在推進本 Tick 邏輯前備份上一 Tick 的位置與旋轉，作為插值起點
        /// </summary>
        public void CapturePreviousState()
        {
            PrevPosition = CurrPosition;
            PrevRotation = CurrRotation;
        }

        /// <summary>
        /// ISimulationTickable 階段二
        /// 60Hz 固定步長主調度入口
        /// 依序分流「在場權狀態」與「動作優先級（閃避中 ＞ 動作 HFSM／取消觸發閃避與瞬移 ＞ 基礎 3C 移動）」
        /// </summary>
        public void OnFixedTick(int currentTick, float fixedDeltaTime)
        {   
            // 角色已離場
            if(_actionHfsm.Presensce == CharacterPresenceState.OffField) return;

            // 合軸角色殘留 不使用玩家輸入 使用自動收招函數處理
            if(_actionHfsm.Presensce == CharacterPresenceState.OnField_Residual)
            {
                TickRasidualAction(currentTick, fixedDeltaTime);
                return;
            }

            // 1. 消費高刷鎖存的邊緣按鍵，依優先級寫入 HFSM 的預輸入緩衝並重置鎖存器
            FlushLatchedInputsToBuffer(currentTick);

            // 2. 每 Tick 校驗鎖定合法性
            _lockSystem?.ValidateLock(_mover.Position, CurrentZone);

            // 3. 依當前攝影機水平朝向解算玩家意圖的世界移動方向
            Vector3 moveDirWorld = ComputeWorldMoveDir();
            bool hasMoveInput = moveDirWorld.sqrMagnitude > 0.001f;
            
            // 並評估當下是否允許發動閃避
            bool canDodgeNow = CurrentZone == WorldZoneType.Battle && CanStartDodge(currentTick);

            // 4. 若已處於閃避位移期間，獨佔本 Tick 推進閃避 不可被走路或出招中斷 執行完直接返回
            if(_dodgeRemainingTicks > 0)
            {
                TickDodge(currentTick, fixedDeltaTime, moveDirWorld, hasMoveInput);
                SyncTransformSnapshot();
                return;
            }

            // 5. 推進第三層動作 HFSM （負責起手消費預輸入、招式四階段時間軸、幾何掃描與位移曲線)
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

            // 5A. HFSM 核准閃避
            if(skillResult.TriggeredDodge && canDodgeNow)
            {
                StartDodge(currentTick, moveDirWorld, hasMoveInput);
                TickDodge(currentTick, fixedDeltaTime, moveDirWorld, hasMoveInput);
                SyncTransformSnapshot();
                return;
            }

            // 5B. HFSM 觸發防卡牆安全瞬移
            if(skillResult.TriggerTeleport)
            {
                Quaternion targetRot = skillResult.HasRotationOverride ? skillResult.OverrideRotation : _mover.Rotation;
                TeleportTo(skillResult.TeleportPosition, targetRot);
                AnimMoveLocal = Vector2.zero;
                return;
            }

            // 5C. 角色正處於招式演出中
            if(_actionHfsm.IsInSkillAction)
            {
                if(skillResult.HasRotationOverride)
                {
                    _mover.SetRotation(skillResult.OverrideRotation);
                }

                ApplyGravity(fixedDeltaTime);
                Vector3 motion = skillResult.HorizontalDisplacement + new Vector3(0f, _verticalVelocity * fixedDeltaTime, 0f);
                _mover.Move(motion);

                // 將基礎移動狀態歸回 Idle
                AnimMoveLocal = Vector2.zero;
                SetBasicState(ActionStateId.Idle);
                SyncTransformSnapshot();
                return;
            }

            // 6. 無閃避且無招式佔用 -> 執行常規 3C 待機、走、跑與鎖定 2D 橫移
            TickLocomotion(fixedDeltaTime, moveDirWorld, hasMoveInput);
            SyncTransformSnapshot();
        }

        /// <summary>
        /// 將上一渲染週期鎖存的邊緣按鍵按固定優先級轉入預輸入緩衝，隨後全數清零
        /// 優先級由高到低：閃避 ＞ 特殊技 ＞ 技能 2 ＞ 技能 1 ＞ 普攻
        /// </summary>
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

            // 無論本 Tick 推入哪一項，一律清空所有鎖存旗標，避免舊按鍵殘留到下一個 Tick
            _pendingDodgeEdge = false;
            _pendingBasicEdge = false;
            _pendingExEdge = false;
            _pendingSkill1Edge = false;
            _pendingSkill2Edge = false;
        }

        /// <summary>
        /// 檢查是否能閃避
        /// 如果發現閃避額度沒了 進行重置
        /// </summary>
        private bool CanStartDodge(int currentTick)
        {
            if(currentTick < _dodgeCooldownEndTick) return false;

            if(_dodgeChargesUsed >= MaxConsecutiveDodges)
            {
                _dodgeChargesUsed = 0;
            }
            // 非閃避中且已超過連閃視窗，自動恢復單次閃避次數
            else if(_dodgeRemainingTicks <= 0
                    && _dodgeChargesUsed > 0
                    && currentTick - _lastDodgeEndTick > DodgeChainWindowTicks)
            {
                _dodgeChargesUsed = 0;
            }
            return true;
        }

        /// <summary>
        /// 啟動一次閃避 強行打斷當前招式、鎖定本次衝刺方向並瞬間轉身、賦予無敵幀
        /// 若消耗完第 2 段連閃則掛上冷卻截止點，最後強制廣播 Dodge 狀態事件
        /// </summary>
        private void StartDodge(int currentTick, Vector3 moveDirWorld, bool hasMoveInput)
        {
            DodgeSequenceId++;

            // 中斷任何進行中的招式，讓 HFSM 記錄轉入閃避狀態
            _actionHfsm.CancelCurrentSkillTo(ActionStateId.Dodge);

            // 閃避方向
            _dodgeDirXZ = hasMoveInput ? moveDirWorld : (_mover.Rotation * Vector3.forward);
            _dodgeDirXZ.y = 0f;
            if(_dodgeDirXZ.sqrMagnitude < 0.001f) 
            {
                _dodgeDirXZ = Vector3.forward;
            }
            else
            {
                _dodgeDirXZ.Normalize();
            }
            
            // 起手瞬間直接對齊閃避朝向
            _mover.SetRotation(Quaternion.LookRotation(_dodgeDirXZ, Vector3.up));
            _dodgeRemainingTicks = DodgeDurationTicks;
            _dodgeInvincibleUntilTick = currentTick + DodgeInvincibleTicks;

            // 寫入當前閃避預期結束Tick（防閃避中途被切人／強制中斷時殘留舊時間戳）
            _lastDodgeEndTick = currentTick + DodgeDurationTicks;

            // 累加連閃次數；用完兩段後才開始起算冷卻
            _dodgeChargesUsed++;
            if(_dodgeChargesUsed >= MaxConsecutiveDodges)
            {
                _dodgeCooldownEndTick = currentTick + DodgeDurationTicks + DodgeCooldownTicks;
            }

            // forceBroadcast = true：即使連閃時上一狀態仍是 Dodge，也強制重新廣播給表現層重觸發音效／特效
            SetBasicState(ActionStateId.Dodge, forceBroadcast: true);
        }

        /// <summary>
        /// 推進單步閃避位移與重力；最後一個 Tick 結束時依按鍵狀態無縫銜接疾跑、行走或待機
        /// </summary>
        private void TickDodge(int currentTick, float dt, Vector3 moveDirWorld, bool hasMoveInput)
        {
            ApplyGravity(dt);
            Vector3 motion = _dodgeDirXZ * (DodgeSpeed * dt) + new Vector3(0f, _verticalVelocity * dt, 0f);
            _mover.Move(motion);
            // 閃避期間維持前衝動畫參數，方便收尾接續疾跑時平滑過渡
            AnimMoveLocal = new Vector2(0f, 2f);

            _dodgeRemainingTicks--;
            if(_dodgeRemainingTicks <= 0)
            {
                // 寫入實際結束 Tick，作為連閃視窗的起算點
                _lastDodgeEndTick = currentTick;

                // 如果按住Shift 或持續奔跑
                if(hasMoveInput && _latestInput.IsShiftHeld)
                {
                    SetBasicState(ActionStateId.Run);
                }
                else
                {
                    SetBasicState(hasMoveInput ? ActionStateId.Walk : ActionStateId.Idle);
                }
            }
        }

        /// <summary>
        /// 執行基礎 3C 移動邏輯：涵蓋待機面敵、自由移動／疾跑轉向，以及鎖定狀態下的 2D 橫移解算
        /// </summary>
        private void TickLocomotion(float dt, Vector3 moveDirWorld, bool hasMvoeInput)
        {   
            // 無方向輸入 只使用重力
            if(!hasMvoeInput)
            {
                ApplyGravity(dt);
                _mover.Move(new Vector3(0f, _verticalVelocity * dt, 0f));

                if(_lockSystem != null && _lockSystem.HasTarget)
                {
                    FaceTowardsTarget(_lockSystem.CurrentTarget.LockPointPosition, dt);
                }

                AnimMoveLocal = Vector2.zero;
                SetBasicState(ActionStateId.Idle);
                return;
            }

            // 是否觸發跑步
            bool isRunning = _latestInput.IsShiftHeld || _latestInput.IsDoubleTapRunHeld;
            float speed = isRunning ? RunSpeed : WalkSpeed;

            // 鎖定時 且無奔跑改成橫移
            bool isLockedStrafe = !isRunning && _lockSystem != null && _lockSystem.HasTarget;
            if(isLockedStrafe)
            {
                FaceTowardsTarget(_lockSystem.CurrentTarget.LockPointPosition, dt);

                // 角色當前方向的反轉 * 移動方向 
                // 變成角色本地能用在Animator的方向
                Vector3 localDir = Quaternion.Inverse(_mover.Rotation) * moveDirWorld;
                AnimMoveLocal = new Vector2(localDir.x, localDir.z);
            }
            else
            {
                // 使用角色身體的轉向
                Quaternion targetRot = Quaternion.LookRotation(moveDirWorld, Vector3.up);

                // 啟動的第一個 Tick 直接瞬間對齊目標朝向消除起步遲滯感
                if(CurrentState == ActionStateId.Idle)
                {
                    _mover.SetRotation(targetRot);
                }
                // 已經在走／跑中換向時則以 RotateTowards 平滑轉身，兼顧俐落手感與自然過渡
                else
                {
                    _mover.SetRotation(Quaternion.RotateTowards(_mover.Rotation, targetRot, TurnSpeedDeg * dt));
                }

                AnimMoveLocal = new Vector2(0f, isRunning ? 2f : 1f);
            }

            ApplyGravity(dt);
            Vector3 motion = moveDirWorld * (speed * dt) + new Vector3(0f, _verticalVelocity * dt, 0f);
            _mover.Move(motion);

            SetBasicState(isRunning ? ActionStateId.Run : ActionStateId.Walk);
        }

        /// <summary>
        /// 2D 鍵盤／搖桿輸入投影到攝影機的 XZ 水平基底向量，輸出正規化的世界移動方向
        /// </summary>
        private Vector3 ComputeWorldMoveDir()
        {
            // 玩家輸入
            Vector2 input = _latestInput.MoveInput;
            if(input.sqrMagnitude < 0.001f) return Vector3.zero;

            // input.y(W/S) input.x(A/D)
            Vector3 dir = _latestInput.CameraForwardXZ * input.y + _latestInput.CameraRightXZ * input.x;
            dir.y = 0f;
            float mag = dir.magnitude;
            // 正規化後返回
            return mag > 0.001f ? dir / mag : Vector3.zero;
        }

        /// <summary>
        /// 在水平 XZ 平面上以固定角速度平滑旋轉角色面向指定世界座標
        /// </summary>
        private void FaceTowardsTarget(Vector3 targetPos, float dt)
        {
            Vector3 toTarget = targetPos - _mover.Position;
            toTarget.y = 0f;
            if(toTarget.sqrMagnitude < 0.0001f) return;

            Quaternion lookRot = Quaternion.LookRotation(toTarget.normalized, Vector3.up);
            _mover.SetRotation(Quaternion.RotateTowards(_mover.Rotation, lookRot, TurnSpeedDeg * dt));
        }

        /// <summary>
        /// 更新垂直速度
        /// 落地時維持 -2f 的微幅貼地下壓力
        /// 離地時則以常數重力加速度向下積分
        /// </summary>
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

        /// <summary>
        /// 在本 Tick 所有位移與旋轉都執行完畢後，採樣身體最新狀態寫入 Curr 快照供高刷插值使用
        /// </summary>
        private void SyncTransformSnapshot()
        {
            CurrPosition = _mover.Position;
            CurrRotation = _mover.Rotation;
        }

        /// <summary>
        /// 更新基礎動作狀態並去重廣播
        /// </summary>
        private void SetBasicState(ActionStateId next, bool forceBroadcast = false)
        {
            if(!forceBroadcast && CurrentState == next) return;
            ActionStateId prev = CurrentState;
            CurrentState = next;
            EventBus.Publish(new PlayerActionStateChangedEvent(prev, next));
        }

        /// <summary>
        /// 合軸殘留狀態的自動更新
        /// 角色已交出玩家控制權與鏡頭 此處以「無移動、不可閃避」的受限輸入持續推進當前招式時間軸
        /// 執行剩餘的位移曲線、瞬移與命中判定，直到招式自然結束後由 HFSM 自行切換為離場
        /// </summary>
        public void TickRasidualAction(int currentTick, float fixedDeltaTime)
        {
            // 按下 F2 時於殘留角色身周繪製紫色半透明圓柱，便於直觀驗證合軸殘留狀態與退場時機
            Project.Core.Debugging.RuntimeDebugDraw.DrawCylinderXZ(
                _mover.Position, 0.55f, 1.85f, new Color(0.75f, 0.25f, 1f, 0.9f), fixedDeltaTime * 1.5f
            );

            // 獲取角色當下正前方朝向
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
            
            // 殘留招式是瞬移類 同樣走防拉影瞬移通道
            if(skillResult.TriggerTeleport)
            {
                Quaternion targetRot = skillResult.HasRotationOverride ? skillResult.OverrideRotation : _mover.Rotation;
                TeleportTo(skillResult.TeleportPosition, targetRot);
                return;
            }

            // 套用招式殘餘的朝向修正、曲線位移與重力
            if(skillResult.HasRotationOverride)
            {
                _mover.SetRotation(skillResult.OverrideRotation);
            }

            // 更新角色的垂直速度
            ApplyGravity(fixedDeltaTime);
            // 最終位移向量
            Vector3 motion = skillResult.HorizontalDisplacement + new Vector3(0f, _verticalVelocity * fixedDeltaTime, 0f);
            _mover.Move(motion);

            AnimMoveLocal = Vector2.zero;
            SyncTransformSnapshot();
        }
    }
}