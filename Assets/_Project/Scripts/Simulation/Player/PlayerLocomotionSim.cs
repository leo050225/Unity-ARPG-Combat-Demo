using Project.Core.Events;
using Project.Simulation.Combat;
using UnityEngine;


namespace Project.Simulation.Player
{
    /// <summary>
    /// 紀錄每幀玩家操作
    /// </summary>
    public struct PlayerInputFrame
    {
        public Vector2 MoveInput;           // WASD 方向鍵數值
        public Vector3 CameraForwardXZ;     // 攝影機往前看的方向
        public Vector3 CameraRightXZ;       // 攝影機往右看的方向
        public bool IsShiftHeld;            // 長按 Shift 閃避後奔跑
        public bool IsDoubleTapRunHeld;  // 雙擊 W 後持續按住的跑步
        public bool DodgePressed;           // 本幀按下 Shift 閃避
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
        private const float DodgeSpeed = 12.5f; // 閃避速度
        private const float Gravity = -25f;     // 重力加速度
        private const float TurnSpeedDeg = 720f;// 角色轉身速度

        // 雙段閃避規格（秒數驅動，換算為 60Hz Tick）
        private const float DodgeDurationSec = 0.28f;       // 閃避總持續時間
        private const float DodgeInvincibleSec = 0.22f;     // 閃避無敵幀長度 略小於閃避時間露出破綻
        private const float DoubleDodgeCooldownSec = 0.8f;  // 連續閃避 2 次後的強制冷卻時間
        private const float DodgeChainResetSec = 1.0f;      // 閃避後 判斷 第 2 次閃避的時間

        // 預先換算好的 Tick 常數，避免在 60Hz 熱迴圈內重複做浮點乘法
        private readonly int _dodgeDurationTicks;       // 閃避時間的Tick
        private readonly int _dodgeInvincibleTicks;     // 閃避無敵時間的Tick
        private readonly int _doubleDodgeCooldownTicks; // 連續閃避2次強制冷卻的Tick
        private readonly int _dodgeChainResetTicks;     // 判斷第 2 次閃避時間的Tick

        // 子模組
        private readonly ICharaterMover _mover;             // 負責 真去移動角色
        private readonly TargetLockSystem _lockSystem;      // 負責 鎖定敵人
        private readonly PlayerInputBuffer _inputBuffer;    // 負責 預輸入暫存

        // 區域狀態 與 按鍵輸入資料 的暫存
        private WorldZoneType _currentZone = WorldZoneType.Lobby;   // 角色目前所在區域
        private PlayerInputFrame _latestInput;                     // 畫面最新一幀的按鍵輸入資料
        private bool _pendingDodgeEdge;                             // 玩家是否按下閃避
        
        // 角色目前狀態
        private BasicActionState _state = BasicActionState.Idle;    // 角色動作狀態
        private float _verticalVelocity;                            // 角色上下速度
        private Vector3 _dodgeDirection;                            // 閃避方向
        private int _dodgeEndTick;                                  // 閃避狀態有多久時間Tick
        private int _consecutiveDodgeCount;                         // 目前閃避次數
        private int _lastDodgeStartTick = -9999;                    // 上次閃避是第幾個Tick

        // 移動用快取
        public Vector3 PrevPosition {get; private set;}
        public Vector3 CurrPosition {get; private set;}
        public Quaternion PrevRotation {get; private set;}
        public Quaternion CurrRotation {get; private set;}

        // 是否是瞬移移動
        public bool SkipInterpolationThisFrame {get; set;}

        // Animator用參數
        public Vector2 AnimMoveLocal {get; private set;}    // 動畫移動數值
        public BasicActionState CurrentState => _state;     // 當前動作狀態

        // [新增] 對外暴露當前區域，讓 PlayerViewController 進行中鍵鎖定時可傳入真實區域（禁止在 Lobby 鎖定）
        public WorldZoneType CurrentZone => _currentZone;

        public int InvincibleUntilTick {get; private set;} = -1;    // 無敵到第幾個Tick
        public int NextDodgeAllowedTick {get; private set;}         // 下次允許閃避的Tick
        public bool IsInvincible(int currTick) => currTick <= InvincibleUntilTick; // 是否為無敵狀態

        public PlayerLocomotionSim(ICharaterMover mover, TargetLockSystem lockSystem)
        {
            _mover = mover;
            _lockSystem = lockSystem;
            _inputBuffer = new PlayerInputBuffer(0.15f);

            // 秒數轉Tick
            _dodgeDurationTicks= Mathf.RoundToInt(DodgeDurationSec * GameSimulation.TickRate);
            _dodgeInvincibleTicks = Mathf.RoundToInt(DodgeInvincibleSec * GameSimulation.TickRate);
            _doubleDodgeCooldownTicks = Mathf.RoundToInt(DoubleDodgeCooldownSec * GameSimulation.TickRate);
            _dodgeChainResetTicks = Mathf.RoundToInt(DodgeChainResetSec * GameSimulation.TickRate);

            // 刷新一開始的位置 避免第一幀亂飛
            SyncTransformSnapshot();
        }

        /// <summary>
        /// 每幀呼叫 更新玩家按鍵輸入 並紀錄是否輸入閃避
        /// </summary>
        public void SetInput(in PlayerInputFrame input)
        {
            _latestInput = input; // 更新玩家輸入

            // 是否有觸發閃避 有的話紀錄
            if(input.DodgePressed)
            {
                _pendingDodgeEdge = true;
            }
        }

        /// <summary>
        /// 進入 安全區或戰鬥區的呼叫
        /// </summary>
        public void SetZone(WorldZoneType zone)
        {
            if(_currentZone == zone) return;
            _currentZone = zone;
            
            if(zone == WorldZoneType.Lobby)
            {
                _lockSystem.ClearLock(); // 強制解除鎖定
                _inputBuffer.Clear();    // 清空預輸入

                // 如果用閃避進入安全區 切換成站立
                if(_state == BasicActionState.Dodge)
                {
                    ChangeState(BasicActionState.Idle);
                }
            }

            // 廣播 換區事件
            EventBus.Publish(new ZoneChangeEvent(zone));
        }
        
        /// <summary>
        /// 角色傳送
        /// </summary>
        public void TeleportTo(Vector3 position, Quaternion rotation)
        {
            // [新增] 傳送瞬移前歸零垂直速度，避免從斜坡或空中進入傳送門時把殘留墜落速度帶到目的地
            _verticalVelocity = 0f;
            _mover.Teleport(position, rotation); // 執行傳送
            SyncTransformSnapshot();             // 更新新的位置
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
        public void OnFixedTick(int currentTick, float dt)
        {
            // 1. 確認當前鎖定狀態是否合法
            _lockSystem.ValidateLock(_mover.Position, _currentZone);

            // 2. 檢查當前幀是否有閃避
            if(_pendingDodgeEdge)
            {
                _pendingDodgeEdge = false;
                // 戰鬥區才使閃避生效
                if(_currentZone == WorldZoneType.Battle)
                {
                    // 寫入預輸入
                    _inputBuffer.Push(BufferedActionType.Dodge, currentTick);
                }
            }

            // 3. 依攝影機朝向 計算WASD的移動方向 W只會往攝影機前方移動 D向攝影機右邊移動
            Vector3 moveDir = (_latestInput.CameraForwardXZ * _latestInput.MoveInput.y)
                            + (_latestInput.CameraRightXZ * _latestInput.MoveInput.x);
            bool hasMoveInput = moveDir.sqrMagnitude > 0.01f;
            if(hasMoveInput)
            {
                // 長度變為 1
                moveDir.Normalize(); // 斜著按 W+D 時才不會跑得比直走快
            }

            // [修改] 重排原 Step 4 與 Step 5 的閃避到期／連閃判斷順序：
            // 先檢查當前閃避是否於本 Tick 到期；若玩家已預輸入第 2 閃則直接無縫銜接，
            // 徹底解決原版「到期當幀多衝 1 Tick 位移」與「兩段連閃間閃回 Idle/Walk 1 幀」的手感問題
            bool dodgeJustEnded = _state == BasicActionState.Dodge && currentTick >= _dodgeEndTick;

            bool canStartDodge = (_state != BasicActionState.Dodge || dodgeJustEnded)
                              && _currentZone == WorldZoneType.Battle
                              && currentTick >= NextDodgeAllowedTick;

            // 4. 動作優先級判定——閃避 判斷是否觸發閃避
            if (canStartDodge && _inputBuffer.TryConsume(BufferedActionType.Dodge, currentTick))
            {
                StartDodge(currentTick, hasMoveInput ? moveDir : _mover.Rotation * Vector3.forward);
                dodgeJustEnded = false;
            }
            else if (dodgeJustEnded)
            {
                if (hasMoveInput && (_latestInput.IsShiftHeld || _latestInput.IsDoubleTapRunHeld))
                {
                    ChangeState(BasicActionState.Run);
                }
                else
                {
                    ChangeState(hasMoveInput ? BasicActionState.Walk : BasicActionState.Idle);
                }
            }
            // 5. 計算這一步 水平移速
            Vector3 horizontalVelocity = Vector3.zero;

            // 是否正在閃避
            if(_state == BasicActionState.Dodge)
            {
                // 向閃避方向高速位移
                horizontalVelocity = _dodgeDirection * DodgeSpeed;
                // 角色身體轉向閃避方向
                _mover.SetRotation(Quaternion.LookRotation(_dodgeDirection, Vector3.up));
                // 給動畫向前數值
                AnimMoveLocal = new Vector2(0f, 1f);
            }
            // 如果沒在閃避
            else
            {
                // 非閃避狀態：執行一般待機、自由移動、疾跑或鎖定 2D 橫移
                UpdateLocomotion(hasMoveInput, moveDir, dt, out horizontalVelocity);
            }

            // 6. 計算重力
            // 踩在地上 給予一個向下力 讓腳貼緊地板
            if(_mover.IsGrounded && _verticalVelocity < 0f)
            {
                _verticalVelocity = -2f;
            }
            // 在空中 給予重力加速度
            else
            {
                _verticalVelocity += Gravity * dt;
            }

            // 把水平力 和 重力上下速度 合併
            Vector3 motion = (horizontalVelocity + Vector3.up * _verticalVelocity) * dt;
            
            // 用物理元件更新角色移動
            _mover.Move(motion);

            // 7. 更新Position和Rotation
            CurrPosition = _mover.Position;
            CurrRotation = _mover.Rotation;
        }

        /// <summary>
        /// 開始閃避
        /// </summary>
        private void StartDodge(int currentTick, Vector3 direction)
        {
            // 清除上下高度
            direction.y = 0f; 

            // 方向否有效 和 方向正規化
            _dodgeDirection = direction.sqrMagnitude > 0.001f ? direction.normalized : Vector3.forward;

            // 如果閃避距離上次超過 1 秒 清空閃避次數
            if(currentTick - _lastDodgeStartTick > _dodgeChainResetTicks)
            {
                _consecutiveDodgeCount = 0;
            }

            _consecutiveDodgeCount++;

            _lastDodgeStartTick = currentTick;                          // 閃避開始時間
            _dodgeEndTick = currentTick + _dodgeDurationTicks;          // 閃避結束時間
            InvincibleUntilTick = currentTick + _dodgeInvincibleTicks;  // 無敵結束時間

            // 第二次閃避
            if(_consecutiveDodgeCount >= 2)
            {
                // 更新下一次允許閃避時間 和 清空閃避次數
                NextDodgeAllowedTick = _dodgeEndTick + _doubleDodgeCooldownTicks;
                _consecutiveDodgeCount = 0;
            }
            //  第一次閃避 等待第一次閃避時間結束就能閃避第二下
            else
            {
                NextDodgeAllowedTick = _dodgeEndTick;
            }

            // 即使由第 1 閃無縫銜接第 2 閃也顯式廣播一次事件，讓表現層能重播閃避音效與動畫
            BasicActionState prev = _state;
            _state = BasicActionState.Dodge;
            EventBus.Publish(new PlayerActionStateChangedEvent(prev, BasicActionState.Dodge));
        }

        /// <summary>
        /// 處理非閃避狀態下的角色動作
        /// </summary>
        private void UpdateLocomotion(bool hasMoveInput, Vector3 moveDir, float dt, out Vector3 velocity)
        {
            // 沒有輸入 更新成站立
            if(!hasMoveInput)
            {
                velocity = Vector3.zero;
                AnimMoveLocal = Vector2.zero;

                // 如果有鎖定敵人 身體會慢慢轉向敵人
                if(_lockSystem.HasTarget)
                {
                    FaceTargetSmooth(_lockSystem.CurrentTarget.LockPointPosition, dt);
                }

                ChangeState(BasicActionState.Idle);
                return;
            }

            // 判斷是否為奔跑狀態
            bool isRunning = _latestInput.IsShiftHeld || _latestInput.IsDoubleTapRunHeld;
            float speed = isRunning ? RunSpeed : WalkSpeed;
            velocity = moveDir * speed; // 計算水平移速

            // 是否從靜止起步
            bool startingFromIdle = _state == BasicActionState.Idle;

            if(_lockSystem.HasTarget && !isRunning)
            {
                FaceTargetSmooth(_lockSystem.CurrentTarget.LockPointPosition, dt);

                // 世界座標方向 轉成相對 角色本身的朝向方向(為了動畫撥放)
                Vector3 localDir = Quaternion.Inverse(_mover.Rotation) * moveDir;
                AnimMoveLocal = new Vector2(localDir.x, localDir.y);
                ChangeState(BasicActionState.Walk);
            }
            else
            {
                // 算出面向移動的方向
                Quaternion targetRot = Quaternion.LookRotation(moveDir, Vector3.up);
                
                // 如果從靜止開始 直接轉過去
                if(startingFromIdle)
                {
                    _mover.SetRotation(targetRot);
                }
                // 如果正在移動 使用固定速度轉過去
                else
                {
                    _mover.SetRotation(Quaternion.RotateTowards(_mover.Rotation, targetRot, TurnSpeedDeg * dt));
                }
                
                // 更新動畫
                AnimMoveLocal = new Vector2(0f, isRunning ? 2f : 1f);
                ChangeState(isRunning ? BasicActionState.Run : BasicActionState.Walk);
            }
        }

        /// <summary>
        /// 角色平滑轉向指定座標
        /// </summary>
        private void FaceTargetSmooth(Vector3 targetPos, float dt)
        {
            Vector3 toTarget = targetPos - _mover.Position;
            toTarget.y = 0f;
            if(toTarget.sqrMagnitude < 0.001f) return;

            Quaternion targetRot = Quaternion.LookRotation(toTarget.normalized, Vector3.up); // 正對敵人的角度
            _mover.SetRotation(Quaternion.RotateTowards(_mover.Rotation, targetRot, TurnSpeedDeg * dt));// TurnSpeedDeg * dt 轉向速度
        }

        /// <summary>
        /// 切換動作狀態
        /// </summary>
        /// <param name="next"></param>
        private void ChangeState(BasicActionState next)
        {
            if(_state == next) return;

            BasicActionState prev = _state;
            _state = next;

            // 廣播 角色動作切換
            EventBus.Publish(new PlayerActionStateChangedEvent(prev, next));
        }

        /// <summary>
        /// 更新Position和Rotation
        /// </summary>
        private void SyncTransformSnapshot()
        {
            PrevPosition = CurrPosition = _mover.Position;
            PrevRotation = CurrRotation = _mover.Rotation;
        }
    }
}