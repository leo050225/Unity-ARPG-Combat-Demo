using System;
using System.Collections.Generic;
using Project.Core.Combat;
using Project.Core.Events;
using Project.Simulation;
using Project.Simulation.Combat;
using Project.Simulation.Player;
using Project.View.Camera;
using Project.View.Input;
using Project.View.Rendering;
using UnityEngine;
namespace Project.View.Player
{
    /// <summary>
    /// 單一玩家角色在表現層的轉接控制器
    /// </summary>
    [DefaultExecutionOrder(-20)]
    [RequireComponent(typeof(CharacterController))]
    public sealed class PlayerViewController : MonoBehaviour, ICharaterMover
    {
        public static readonly int HashMoveX = Animator.StringToHash("MoveX");
        public static readonly int HashMoveY = Animator.StringToHash("MoveY");
        private static readonly int HashIsDodging = Animator.StringToHash("IsDodging");
        private static readonly int HashLocomotion = Animator.StringToHash("Locomotion");
        private static readonly int HashDodge = Animator.StringToHash("Dodge");

        [Header("展示收尾：局部卡肉與 Log 開關")]
        [Tooltip("錄製 Unity Profiler 0 GC 證據圖時請取消勾選，避免 Debug.Log 字串產生 GC")]
        [SerializeField] private bool enableDebugLogs = false;
        [SerializeField] private float hitstopAnimatorSpeed = 0.05f;

        [Header("角色識別與專屬招式組")]
        [SerializeField] private int characterEntityId = 1;
        [SerializeField] private CharacterLoadoutConfig characterLoadout;
        [SerializeField] private string swapOutVfxKey = "Vfx_HitSpark_Test";

        [Header("元件參考")]
        [SerializeField] private InterpolatedTransformView visualView;
        [SerializeField] private Animator animator;

        [Header("防卡牆/防穿柱物理圖層")]
        [SerializeField] private LayerMask obstacleMask;
        [SerializeField] private LayerMask groundMask;

        [Header("單角獨立測試回退用（由 SquadViewController 接管時免填）")]
        [SerializeField] private WorldZoneType initialZone = WorldZoneType.Lobby;
        [SerializeField] private InputMgr inputMgr;                            
        [SerializeField] private ThirdPersonCameraController cameraController;

        private CharacterController _cc;
        private PlayerLocomotionSim _sim;
        private TargetLockSystem _lockSystem;
        private SquadViewController _squadOwner;
        private bool _isManagedBySquad;

        // 事件快取
        private Action<CombatHitConfirmedEvent> _onHitCongiremdHandler;
        private Action<SkillStartedEvent> _onSkillStartedHandler;
        private Action<CharacterPresenceChangedEvent> _onPresenceChangedHandler;
        
        // 卡肉計時狀態
        private bool _wasInSkill;
        private int _lastDodgeSequenceId;
        private float _hitstopRemainingSec;

        // 單角獨立模式專用的候選目標暫存清單 
        // 小隊 SquadViewController管理
        private readonly List<ILockableTarget> _standaloneLockCandidates = new List<ILockableTarget>(32);
        private readonly List<ICombatTarget> _standaloneCombatTargets = new List<ICombatTarget>(32);

        // 給外部快取
        public int CharacterEntityId => characterEntityId;

        // 暴露插值後的視覺子節點給攝影機追蹤
        public Transform VisualRootTransform => visualView != null ? visualView.transform : transform;
        public PlayerLocomotionSim Simulation => _sim;

        // ICharaterMover介面狀態屬性
        public Vector3 Position => transform.position;
        public Quaternion Rotation => transform.rotation;
        public bool IsGrounded => _cc != null && _cc.enabled && _cc.isGrounded;

        // 給角色轉移用
        public PlayerViewController ActiveUnit => _squadOwner != null ? _squadOwner.ActiveUnit : this;

        /// <summary>
        /// 取得必要碰撞元件，並預先快取所有 EventBus 回呼委派以消除後續訂閱配置
        /// </summary>
        private void Awake()
        {
            if(_cc == null) _cc = GetComponent<CharacterController>();
            _onSkillStartedHandler = OnSkillStarted;
            _onPresenceChangedHandler = OnPresenceChanged;
            _onHitCongiremdHandler = OnHitConfirmed;
        }

        /// <summary>
        /// 小隊模式專屬初始化入口 SquadViewController呼叫
        /// </summary>
        public void InitializeForSquad(
            SquadViewController squadOwner,
            TargetLockSystem shardLockSystem,
            IReadOnlyList<ICombatTarget> sharedCombatTargets,
            LayerMask sharedObstaleMask,
            LayerMask sharedGroundMask
        )
        {
            _squadOwner = squadOwner;
            _isManagedBySquad = true;
            _lockSystem = shardLockSystem;

            // 防禦抓捕
            if(_cc == null) _cc = GetComponent<CharacterController>();

            _sim = new PlayerLocomotionSim(this, _lockSystem, characterEntityId);
            _sim.SetCombatTargets(sharedCombatTargets);
            
            // 如果角色有獨立遮罩 優先使用
            _sim.ConfigureCollisionMasks(
                obstacleMask.value != 0 ? obstacleMask : sharedObstaleMask,
                groundMask.value != 0 ? groundMask : sharedGroundMask
            );
            _sim.BindLodout(characterLoadout);
        }

        private void OnEnable()
        {
            EventBus.Subscribe(_onSkillStartedHandler);
            EventBus.Subscribe(_onPresenceChangedHandler);
            EventBus.Subscribe(_onHitCongiremdHandler);
        }

        private void OnDisable()
        {
            EventBus.Unsubscribe(_onSkillStartedHandler);
            EventBus.Unsubscribe(_onPresenceChangedHandler);
            EventBus.Unsubscribe(_onHitCongiremdHandler);
        }

        private void Start()
        {
            // 若場上沒有 SquadViewController，自動退回單角模式不報錯
            if(!_isManagedBySquad)
            {
                _lockSystem = new TargetLockSystem(18f, 25f, 60f);
                _sim = new PlayerLocomotionSim(this, _lockSystem, characterEntityId);
                _sim.SetCombatTargets(_standaloneCombatTargets);
                _sim.ConfigureCollisionMasks(obstacleMask, groundMask);
                _sim.BindLodout(characterLoadout);
                _sim.SetZone(initialZone);
            }

            if(GameSimulation.Active != null && _sim != null)
            {
                GameSimulation.Active.RegisterTickable(_sim);
                GameSimulation.Active.IsPaused = false;
            }

            // 初始同步顯示狀態
            if(_sim != null)
            {
                ApplyPresenceVisual(_sim.CurrentPresence, false);
            }
        }

        private void OnDestroy()
        {
            if(GameSimulation.Active != null && _sim != null)
            {
                // 把自己從模擬核心移除，避免物件都消失了核心還在呼叫它導致報錯
                GameSimulation.Active.UnregisterTickable(_sim);
            }
        }

        /// <summary>
        /// 單角獨立測試模式專用輸入採樣入口
        /// 多人改用改由 SquadViewController 統一餵給當前主控角色
        /// </summary>
        private void Update()
        {
            if(_isManagedBySquad) return;
            if(inputMgr == null || cameraController == null || _sim == null) return;

            // 中鍵觸發索敵／解除鎖定 同步給攝影機
            if(inputMgr.LockOnPressedThisFrame)
            {
                _lockSystem.ToggleLockOn(
                    transform.position, cameraController.ForwardXZ, _standaloneLockCandidates, _sim.CurrentZone
                );
                cameraController.SetLockTarget(_lockSystem.CurrentTarget);
            }

            // 把這一幀所有的鍵盤滑鼠狀態，打包成一個輕量結構體
            var frameInput = new PlayerInputFrame
            {
                MoveInput = inputMgr.MoveInput,
                CameraForwardXZ = cameraController.ForwardXZ,
                CameraRightXZ = cameraController.RightXZ,
                IsShiftHeld = inputMgr.IsShiftHeld,
                IsDoubleTapRunHeld = inputMgr.IsDoubleTapWprintHeld,
                DodgePressed = inputMgr.DodgePressedThisFrame,
                BasicAttackPressed = inputMgr.BasicAttackPressedThieFrame,
                Skill1Pressed = inputMgr.Skill1PressedThisFrame,
                SkillP2ressed = inputMgr.Skill2PressedThisFrame,
                ExSpecialPressed = inputMgr.ExSpecialPressedThisFrame,
            };
            // 把打包好的按鍵資訊給邏輯大腦
            _sim.SetInput(in frameInput);
        }

        /// <summary>
        /// 小隊模式外部輸入注入入口
        /// </summary>
        public void FeedInput(in PlayerInputFrame frameInput)
        {
            _sim?.SetInput(frameInput);
        }

        /// <summary>
        /// 同步視覺結果
        /// </summary>
        private void LateUpdate()
        {
            if(GameSimulation.Active == null || _sim == null) return;
            if(_sim.CurrentPresence == CharacterPresenceState.OffField) return;

            if(visualView != null)
            {
                // 1. 取得目前畫面介於「上一次邏輯」與「最新邏輯」之間的補幀進度（0.0 ~ 1.0）
                float alpha = GameSimulation.Active.InterpolationAlpha;
                // 叫子物件的視覺模型套用平滑插值，解決 144Hz / 240Hz 螢幕畫面微抖動的問題
                visualView.ApplyInterpolation(
                    _sim.PrevPosition,
                    _sim.CurrPosition,
                    _sim.PrevRotation,
                    _sim.CurrRotation,
                    alpha,
                    _sim.SkipInterpolationThisFrame
                );
                // 消費單幀瞬移旗標後立即歸零 確保下一幀恢復正常平滑插值
                _sim.SkipInterpolationThisFrame = false;
            }

            // 2. 如果有綁定動畫控制器，就把邏輯算出的動作狀態餵給 Animator
            if(animator != null)
            {
                // 局部卡肉計時 僅降低動畫速度
                if(_hitstopRemainingSec > 0f)
                {
                    _hitstopRemainingSec -= Time.unscaledDeltaTime;
                    animator.speed = _hitstopRemainingSec > 0f ? hitstopAnimatorSpeed : 1f;
                }
                else if(animator.speed != 1f)
                {
                    animator.speed = 1f;
                }

                bool isInSkill = _sim.ActionHfsm.CurrentSkill != null;
                bool isDodging = _sim.CurrentState == ActionStateId.Dodge;
                bool dodgeJustStarted = isDodging && _sim.DodgeSequenceId != _lastDodgeSequenceId;

                animator.SetFloat(HashMoveX, _sim.AnimMoveLocal.x, 0.08f, Time.unscaledDeltaTime);
                animator.SetFloat(HashMoveY, _sim.AnimMoveLocal.y, 0.08f, Time.unscaledDeltaTime);
                animator.SetBool(HashIsDodging, isDodging);

                

                // 閃避起手上升沿 即解除殘留卡肉並強制從第 0 秒切入閃避動畫
                if(dodgeJustStarted)
                {
                    _lastDodgeSequenceId = _sim.DodgeSequenceId;
                    _hitstopRemainingSec = 0f;
                    animator.speed = 1f;
                    if(animator.HasState(0, HashDodge))
                    {
                        animator.CrossFadeInFixedTime(HashDodge, 0.05f, 0, 0f);
                    }
                }
                // 招式自然收招或被移動取消 平滑切回 Locomotion BlendTree
                else if(_wasInSkill && !isInSkill && !isDodging)
                {
                    if(animator.HasState(0, HashLocomotion))
                    {
                        animator.CrossFadeInFixedTime(HashLocomotion, 0.1f, 0);
                    }
                }

                // 保存本幀狀態供下一幀做邊緣比對
                _wasInSkill = isInSkill;
            }
        }

        /// <summary>
        /// 區域切換轉發入口
        /// </summary>
        public void SetZone(WorldZoneType zone)
        {
            if(_squadOwner != null)
            {
                _squadOwner.SetSquadZone(zone);
            }
            else
            {
                _sim?.SetZone(zone);
            }
        }
        
        /// <summary>
        /// 外部用 轉移方法
        /// </summary>
        /// <param name="pos"></param>
        /// <param name="rot"></param>
        public void TeleportTo(Vector3 pos, Quaternion rot) => _sim.TeleportTo(pos, rot);

        /// <summary>
        /// 登記場上可鎖定目標 受擊目標
        /// </summary>
        public void RegisterLockCandidate(ILockableTarget target)
        {
            if(target == null) return;
            if(_squadOwner != null)
            {
                _squadOwner.RegisterTarget(target);
                return;
            }

            // 如果沒有小隊管理器
            if(!_standaloneLockCandidates.Contains(target)) _standaloneLockCandidates.Add(target);
            if(target is ICombatTarget combat && !_standaloneCombatTargets.Contains(combat))
            {
                _standaloneCombatTargets.Add(combat);
            }
        }

        /// <summary>
        /// 註銷已死亡或回池的目標
        /// </summary>
        public void UnregisterLockCandidate(ILockableTarget target)
        {
            if(target == null) return;
            if(_squadOwner != null)
            {
                _squadOwner.UnregisterTarget(target);
                return;
            }

            _standaloneLockCandidates.Remove(target);
            if(target is ICombatTarget combat) _standaloneCombatTargets.Remove(combat);
        }

        /// <summary>
        /// 招式起手事件回呼 以預計算好的 AnimatorStateHash 直接 CrossFade 觸發對應動作
        /// 切招當下立即清空殘留卡肉並復原播放速度，避免連段派生時手感發黏
        /// </summary>
        private void OnSkillStarted(SkillStartedEvent evt)
        {
            if(evt.CharacterEntityId != characterEntityId) return;

            // 解除之前留下的卡肉感
            _hitstopRemainingSec = 0f;
            if(animator != null) animator.speed = 1f;

            if(enableDebugLogs)
            {
                Debug.Log($"[Skill] 出招：{evt.SkillId} | Action={evt.ActionState} | Heavy={evt.IsHeavyAttack}");
            }

            if(animator != null && evt.AnimatorStateHash != 0 && animator.HasState(0, evt.AnimatorStateHash))
            {
                animator.CrossFadeInFixedTime(evt.AnimatorStateHash, 0.06f, 0, 0f);
            }
        }

        /// <summary>
        /// 第二層在場權切換事件回呼
        /// 同步模型顯隱與碰撞器開關，並僅在「合軸殘留收招退場」時播放消散特效。
        /// </summary>
        private void OnPresenceChanged(CharacterPresenceChangedEvent evt)
        {
            if(evt.CharacterEntityId != characterEntityId) return;

            if(enableDebugLogs)
            {
                Debug.Log($"[Presence:{characterEntityId}] {evt.PreviousState} -> {evt.CurrentState}");
            }

            bool leavingFromResidual = evt.PreviousState == CharacterPresenceState.OnField_Residual &&
                                        evt.CurrentState == CharacterPresenceState.OffField;
            ApplyPresenceVisual(evt.CurrentState, playVanishVfx: leavingFromResidual);
        }

        /// <summary>
        /// 模型與碰撞開關
        /// 負責把角色切換成「在場顯示」或「離場隱藏」，並在退場時通知特效池播放消散特效
        /// </summary>
        private void ApplyPresenceVisual(CharacterPresenceState presence, bool playVanishVfx)
        {
            bool visible = presence != CharacterPresenceState.OffField;

            if(playVanishVfx && !string.IsNullOrEmpty(swapOutVfxKey))
            {
                EventBus.Publish(new PlayVfxEvent(
                    swapOutVfxKey, transform.position + Vector3.up * 1.0f, transform.rotation, 0.35f
                ));
            }

            if(visualView != null && visualView.gameObject.activeSelf != visible)
            {
                visualView.gameObject.SetActive(visible);
            }

            if(_cc != null)
            {
                _cc.enabled = visible;
            }
        }
        
        private void OnHitConfirmed(CombatHitConfirmedEvent evt)
        {
            // 僅對本次出招命中敵人的攻擊者套用局部卡肉（不動全域 Time.timeScale）
            if(evt.AttackerEntityId != characterEntityId || evt.HitstopTicks <= 0) return;

            float duration = evt.HitstopTicks * GameSimulation.FixedDeltaTime;

            if(duration > _hitstopRemainingSec)
            {
                _hitstopRemainingSec = duration;
            }
        }
        
        // === ICharaterMover 實作 ===
        public void Move(Vector3 motion)
        {
            if(_cc != null && _cc.enabled)
            {
                _cc.Move(motion);
            }
        }

        // 讓邏輯大腦直接設定角色的身體朝向
        public void SetRotation(Quaternion rot) => transform.rotation = rot;

        // 讓邏輯大腦執行「瞬移」（跨過牆壁直接換座標）
        public void Teleport(Vector3 position, Quaternion rotation)
        {
            if(_cc != null) _cc.enabled = false;
            transform.SetPositionAndRotation(position, rotation);
            if(visualView != null) visualView.transform.SetPositionAndRotation(position, rotation);
            if(_cc != null && (_sim == null || _sim.CurrentPresence != CharacterPresenceState.OffField))
            {
                _cc.enabled = true;
            }
        }
    }
}