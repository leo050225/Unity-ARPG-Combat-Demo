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

        [Header("初始區域")]
        [SerializeField] private WorldZoneType initialZone = WorldZoneType.Lobby;

        [Header("元件參考")]
        [SerializeField] private InterpolatedTransformView visualView;          
        [SerializeField] private Animator animator;
        [SerializeField] private InputMgr inputMgr;                            
        [SerializeField] private ThirdPersonCameraController cameraController;

        [Header("雙職招式配置（Tab 鍵於開發期切換測試拳／腿）")]
        [SerializeField] private CharacterLoadoutConfig fistLoadout;
        [SerializeField] private CharacterLoadoutConfig kickLoadout;

        [Header("防卡牆/防穿柱物理圖層")]
        [SerializeField] private LayerMask obstacleMask;
        [SerializeField] private LayerMask groundMask;

        private CharacterController _cc;
        private PlayerLocomotionSim _sim;
        private TargetLockSystem _lockSystem;
        private bool _usingKickLoadout;
        private Action<SkillStartedEvent> _onSkillStartedHandler;

        // 場上 能被鎖定單位 清單
        private readonly List<ILockableTarget> _lockCandidates = new List<ILockableTarget>();
        private readonly List<ICombatTarget> _combatTargets = new List<ICombatTarget>();

        public Vector3 Position => transform.position;
        public Quaternion Rotation => transform.rotation;
        public bool IsGrounded => _cc.isGrounded;

        private void Awake()
        {
            if(_cc == null) _cc = GetComponent<CharacterController>();
            _lockSystem = new TargetLockSystem(searchRadius: 18f, maxLockDistande: 25, halfConeAngleDeg: 60f);
            _sim = new PlayerLocomotionSim(this, _lockSystem);
            _sim.SetCombatTargets(_combatTargets);
            _sim.ConfigureCollisionMasks(obstacleMask, groundMask);

            _onSkillStartedHandler = OnSkillStarted;

            ApplyActiveLoadout();
        }

        private void OnEnable()
        {
            EventBus.Subscribe(_onSkillStartedHandler);
        }

        private void Start()
        {
            _sim.SetZone(initialZone);

            // 檢查全域的 60Hz 模擬核心是不是已經啟動好了
            if(GameSimulation.Active != null)
            {
                // 把玩家大腦登記進去，讓模擬核心每秒固定叫它算 60 次邏輯
                GameSimulation.Active.RegisterTickable(_sim);
                // 解除暫停狀態，正式開始跑 60Hz 模擬
                GameSimulation.Active.IsPaused = false;
            }
            else
            {
                Debug.LogError("[PlayerViewController] 找不到 GameSimulation.Active！請確認是從 BootScene 啟動遊戲。");
            }
        }

        private void OnDisable()
        {
            EventBus.Unsubscribe(_onSkillStartedHandler);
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
            if(inputMgr == null || cameraController == null) return;

            // Day 11–12 雙職測試熱鍵（Tab）：即時切換近戰武者（拳系）與腿技戰士（踢擊）
            if(inputMgr.SwitchClassPressedThisFrame)
            {
                _usingKickLoadout = !_usingKickLoadout;
                ApplyActiveLoadout();
            }

            // 如果這一幀玩家剛按下滑鼠中鍵
            if(inputMgr.LockOnPressedThisFrame)
            {
                // 叫索敵系統執行「鎖定或解鎖」：傳入玩家位置、鏡頭水平前方向、場上敵人清單、以及目前所在區域
                _lockSystem.ToggleLockOn(
                    transform.position,
                    cameraController.ForwardXZ,
                    _lockCandidates,
                    _sim.CurrentZone
                );

                // 把鎖定結果同步告訴攝影機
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

        private void LateUpdate()
        {
            if(GameSimulation.Active == null) return;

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
                animator.SetFloat(HashMoveX, _sim.AnimMoveLocal.x, 0.08f, Time.unscaledDeltaTime);
                animator.SetFloat(HashMoveY, _sim.AnimMoveLocal.y, 0.08f, Time.unscaledDeltaTime);
                animator.SetBool(HashIsDodging, _sim.CurrentState == BasicActionState.Dodge);
            }
        }

        // 給外部（例如傳送門）呼叫：通知邏輯大腦玩家換到安全區還是戰鬥區
        public void SetZone(WorldZoneType zone) => _sim.SetZone(zone);
        // 給外部（例如傳送門或瞬移技能）呼叫：把玩家直接傳送到指定位置與朝向（自動防拉影）
        public void TeleportTo(Vector3 pos, Quaternion rot) => _sim.TeleportTo(pos, rot);

        // 給場上的怪物或測試木樁呼叫：出生時把自己加進「可鎖定候選名單」
        public void RegisterLockCandidate(ILockableTarget target)
        {
            if(target == null) return;
            if(!_lockCandidates.Contains(target)) _lockCandidates.Add(target);
            if(target is ICombatTarget combatTarget && !_combatTargets.Contains(combatTarget))
            {
                _combatTargets.Add(combatTarget);
            }
        }

        // 給怪物死亡回物件池或測試木樁消失時呼叫：把自己從候選名單移除
        public void UnregisterLockCandidate(ILockableTarget target)
        {
            if(target == null) return;
            _lockCandidates.Remove(target);
            if(target is ICombatTarget combatTarget)
            {
                _combatTargets.Remove(combatTarget);
            }
        }

        private void ApplyActiveLoadout()
        {
            CharacterLoadoutConfig active = _usingKickLoadout ? kickLoadout : fistLoadout;
            if(active == null) active = fistLoadout != null ? fistLoadout : kickLoadout;

            _sim.BindLodout(active);
            if(active != null)
            {
                Debug.Log($"[Combat] 已切換招式組：{active.displayName} ({active.classType})");
            }
        }

        private void OnSkillStarted(SkillStartedEvent evt)
        {
            if(evt.CharacterEntityId != _sim.ActionHfsm.CharacterEntityId) return;

            Debug.Log($"[Skill] 出招：{evt.SkillId} | Action={evt.ActionState} | Heavy={evt.IsHeavyAttack}");

            if(animator != null && evt.AnimatorStateHash != 0 && animator.HasState(0, evt.AnimatorStateHash))
            {
                animator.CrossFadeInFixedTime(evt.AnimatorStateHash, 0.06f, 0, 0f);
            }
        }

        // === 以下是實作 ICharacterMover 介面，讓純 C# 邏輯大腦能安全操控 Unity 物理身體 ===

        // 讓邏輯大腦叫身體往前移動一段距離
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
            // Unity 的坑：直接改 transform.position 前必須先關掉 CharacterController，不然它會把角色拉回原地
            _cc.enabled = false;
            transform.SetPositionAndRotation(position, rotation);
            _cc.enabled = true;
        }
    }
}