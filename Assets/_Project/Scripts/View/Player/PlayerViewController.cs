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
    /// 橋接 Unity 元件（CharacterController / Animator / InputMgr）與純 C# Simulation 核心。
    /// 同時實作 ICharacterMover 介面供 PlayerLocomotionSim 驅動位移。
    /// </summary>
    [DefaultExecutionOrder(-20)]
    [RequireComponent(typeof(CharacterController))]
    public sealed class PlayerViewController : MonoBehaviour, ICharaterMover
    {
        // Animator參數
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

        private Action<CombatHitConfirmedEvent> _onHitCongiremdHandler;
        private bool _wasInSkill;
        private bool _wasDodging;
        private float _hitstopRemainingSec;

        private Action<SkillStartedEvent> _onSkillStartedHandler;
        private Action<CharacterPresenceChangedEvent> _onPresenceChangedHandler;

        // 僅在無 SquadViewController 的單角回退模式下使用
        private readonly List<ILockableTarget> _standaloneLockCandidates = new List<ILockableTarget>(32);
        private readonly List<ICombatTarget> _standaloneCombatTargets = new List<ICombatTarget>(32);

        public int CharacterEntityId => characterEntityId;
        public Transform VisualRootTransform => visualView != null ? visualView.transform : transform;
        public PlayerLocomotionSim Simulation => _sim;

        public Vector3 Position => transform.position;
        public Quaternion Rotation => transform.rotation;
        public bool IsGrounded => _cc != null && _cc.enabled && _cc.isGrounded;

        private void Awake()
        {
            if(_cc == null) _cc = GetComponent<CharacterController>();
            _onSkillStartedHandler = OnSkillStarted;
            _onPresenceChangedHandler = OnPresenceChanged;
            _onHitCongiremdHandler = OnHitConfirmed;
        }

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

            if(_cc == null) _cc = GetComponent<CharacterController>();
            _sim = new PlayerLocomotionSim(this, _lockSystem, characterEntityId);
            _sim.SetCombatTargets(sharedCombatTargets);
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

            if(_sim != null)
            {
                ApplyPresenceVisual(_sim.CurrentPresence, playVanishVfx: false);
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

        private void Update()
        {
            if(_isManagedBySquad) return;
            if(inputMgr == null || cameraController == null || _sim == null) return;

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

        public void FeedInput(in PlayerInputFrame frameInput)
        {
            _sim?.SetInput(frameInput);
        }

        private void LateUpdate()
        {
            if(GameSimulation.Active == null || _sim == null) return;
            if(_sim.CurrentPresence == CharacterPresenceState.offField) return;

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
                // 本幀已經處理完瞬移開關了，立刻把它重設回 false，免得下一幀也跳過插值
                _sim.SkipInterpolationThisFrame = false;
            }

            // 2. 如果有綁定動畫控制器，就把邏輯算出的動作狀態餵給 Animator
            if(animator != null)
            {
                // 1. 局部卡肉計時（僅壓低自身 Animator.speed，不干擾全域時鐘與攝影機）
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
                bool isDodging = _sim.CurrentState == BasicActionState.Dodge;

                // 2. 更新 2D BlendTree 移動參數
                animator.SetFloat(HashMoveX, _sim.AnimMoveLocal.x, 0.08f, Time.unscaledDeltaTime);
                animator.SetFloat(HashMoveY, _sim.AnimMoveLocal.y, 0.08f, Time.unscaledDeltaTime);
                animator.SetBool(HashIsDodging, isDodging);

                if(isDodging && !_wasDodging)
                {
                    _hitstopRemainingSec = 0f;
                    animator.speed = 1f;
                    if(animator.HasState(0, HashDodge))
                    {
                        animator.CrossFadeInFixedTime(HashDodge, 0.05f, 0, 0f);
                    }
                }
                // 4. 招式自然收招或被移動取消：平滑切回 Locomotion BlendTree
                else if(_wasInSkill && !isInSkill && !isDodging)
                {
                    if(animator.HasState(0, HashLocomotion))
                    {
                        animator.CrossFadeInFixedTime(HashLocomotion, 0.1f, 0);
                    }
                }

                _wasDodging = isInSkill;
                _wasDodging = isDodging;
            }
        }

        // 給外部（例如傳送門）呼叫：通知邏輯大腦玩家換到安全區還是戰鬥區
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
        // 給外部（例如傳送門或瞬移技能）呼叫：把玩家直接傳送到指定位置與朝向（自動防拉影）
        public void TeleportTo(Vector3 pos, Quaternion rot) => _sim.TeleportTo(pos, rot);

        // 給場上的怪物或測試木樁呼叫：出生時把自己加進「可鎖定候選名單」
        public void RegisterLockCandidate(ILockableTarget target)
        {
            if(target == null) return;
            if(_squadOwner != null)
            {
                _squadOwner.RegisterTarget(target);
                return;
            }

            if(!_standaloneLockCandidates.Contains(target)) _standaloneLockCandidates.Add(target);
            if(target is ICombatTarget combat && !_standaloneCombatTargets.Contains(combat))
            {
                _standaloneCombatTargets.Add(combat);
            }
        }

        // 給怪物死亡回物件池或測試木樁消失時呼叫：把自己從候選名單移除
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

        private void OnSkillStarted(SkillStartedEvent evt)
        {
            if(evt.CharacterEntityId != characterEntityId) return;

            // 新招式起手或連段取消時，立即解除前一段殘留卡肉，維持切招爽脆度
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

        private void OnPresenceChanged(CharacterPresenceChangedEvent evt)
        {
            if(evt.CharacterEntityId != characterEntityId) return;

            Debug.Log($"[Presence:{characterEntityId}] {evt.PreviousState} -> {evt.CurrentState}");
            bool leavingFromResidual = evt.PreviousState == CharacterPresenceState.OnField_Residual &&
                                        evt.CurrentState == CharacterPresenceState.offField;
            ApplyPresenceVisual(evt.CurrentState, playVanishVfx: leavingFromResidual);
        }

        private void ApplyPresenceVisual(CharacterPresenceState presence, bool playVanishVfx)
        {
            bool visible = presence != CharacterPresenceState.offField;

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
            if(_cc != null && (_sim == null || _sim.CurrentPresence != CharacterPresenceState.offField))
            {
                _cc.enabled = true;
            }
        }
    }
}