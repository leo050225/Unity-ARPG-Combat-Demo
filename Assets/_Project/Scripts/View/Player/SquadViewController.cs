using System;
using System.Collections.Generic;
using Project.Core.Events;
using Project.Simulation;
using Project.Simulation.Combat;
using Project.Simulation.Player;
using Project.View.Camera;
using Project.View.Input;
using UnityEngine;

namespace Project.View.Player
{
    /// <summary>
    /// 小隊在表現層的總調度控制器
    /// </summary>
    [DefaultExecutionOrder(-25)]
    public sealed class SquadViewController : MonoBehaviour
    {
        [SerializeField] private bool enableDebugLogs = false;

        [Header("雙角色單位 0: 近戰武者拳系 / 1: 腿技戰士踢擊")]
        [SerializeField] private PlayerViewController fistUnit;
        [SerializeField] private PlayerViewController kickUnit;

        [Header("共用輸入與第三人稱攝影機")]
        [SerializeField] private InputMgr inputMgr;
        [SerializeField] private ThirdPersonCameraController cameraController;

        [Header("共用碰撞層與初始區域")]
        [SerializeField] private LayerMask obstacleMask;
        [SerializeField] private LayerMask groundMask;
        [SerializeField] private WorldZoneType initiaZone = WorldZoneType.Lobby;
        [SerializeField] private float swapCooldownSeconds = 0.45f;

        // 小隊核心實例快取
        private PlayerViewController[] _units;                      // 以槽位索引對照的表現層角色陣列
        private TargetLockSystem _sharedLockSystem;                 // 鎖敵
        private SquadPresenceManager _squadMgr;                     // 第二層在場權與切人純邏輯管理器
        private Action<SquadSwappedEvent> _onSquadSwappedHandler;   // 預快取事件
        
        // 敵人清單
        private readonly List<ILockableTarget> _lockCandidates = new List<ILockableTarget>(32);
        private readonly List<ICombatTarget> _combatTargets = new List<ICombatTarget>(32);

        // 場上主控角色單位
        public PlayerViewController ActiveUnit => _squadMgr != null && _units != null 
                        ? _units[_squadMgr.ActiveIndex]
                        : null;

        // 目前存活中的鎖定目標
        public ILockableTarget CurrentLockTarget => _sharedLockSystem != null && _sharedLockSystem.HasTarget
                                                    ? _sharedLockSystem.CurrentTarget
                                                    : null;

        /// <summary>
        /// 小隊裝配流程 建立共用鎖敵系統
        /// </summary>
        private void Awake()
        {
            if(fistUnit == null || kickUnit == null)
            {
                Debug.LogError("[SquadViewController] 請在 Inspector 拖入 fistUnit 與 kickUnit！");
                return;
            }

            _units = new[] {fistUnit, kickUnit};
            _sharedLockSystem = new TargetLockSystem(18f, 25f, 60f);

            fistUnit.InitializeForSquad(this, _sharedLockSystem, _combatTargets, obstacleMask, groundMask);
            kickUnit.InitializeForSquad(this, _sharedLockSystem, _combatTargets, obstacleMask, groundMask);

            // 建立第二層在場權總管
            _squadMgr = new SquadPresenceManager(
                fistUnit.Simulation, kickUnit.Simulation, swapCooldownSeconds
            );
            _squadMgr.ConfigureCollisionMasks(obstacleMask, groundMask);

            _onSquadSwappedHandler = OnSquadSwapped;
        }

        // 訂閱
        private void OnEnable()
        {
            EventBus.Subscribe(_onSquadSwappedHandler);
        }

        private void Start()
        {
            if(_squadMgr == null) return;

            _squadMgr.SetSquadZone(initiaZone);

            cameraController?.SetFollowTarget(ActiveUnit.VisualRootTransform, false);
        }

        // 解除訂閱
        private void OnDisable()
        {
            EventBus.Unsubscribe(_onSquadSwappedHandler);
        }

        /// <summary>
        /// 每渲染幀統一收斂輸入並分派至當前主控角色：
        /// 1. 優先檢核切人按鍵，若當幀成功切人，下方的鎖敵與輸入會直接路由到新上場的角色。
        /// 2. 處理中鍵鎖敵並同步更新攝影機凝視目標。
        /// 3. 將所有操作打包為純值型別 PlayerInputFrame，僅餵給當前唯一主控單位。
        /// </summary>
        private void Update()
        {
            if(_squadMgr == null || inputMgr == null || cameraController == null) return;

            // 1. 先處理無縫切人
            if(inputMgr.SwitchClassPressedThisFrame && GameSimulation.Active != null)
            {
                _squadMgr.TryQuickSwap(GameSimulation.Active.CurrentTick, cameraController.ForwardXZ);
            }
            
            // 取得最新位置
            PlayerViewController active = ActiveUnit;

            // 2. 鎖敵/解除鎖敵
            if(inputMgr.LockOnPressedThisFrame)
            {
                _sharedLockSystem.ToggleLockOn(
                    active.Position,
                    cameraController.ForwardXZ,
                    _lockCandidates,
                    active.Simulation.CurrentZone
                );

                cameraController.SetLockTarget(_sharedLockSystem.CurrentTarget);
            }

            // 3. 組裝當前幀輸入快照 傳入主控邏輯大腦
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
                ExSpecialPressed = inputMgr.ExSpecialPressedThisFrame
            };
            active.FeedInput(in frameInput);
        }

        /// <summary>
        /// 同步切換全隊所屬區域
        /// PlayerViewController.SetZone 轉發
        /// </summary>
        public void SetSquadZone(WorldZoneType zone)
        {
            _squadMgr?.SetSquadZone(zone);
        }

        /// <summary>
        /// 登記場上敵人或木樁至全隊共享的索敵清單
        /// </summary>
        public void RegisterTarget(ILockableTarget target)
        {
            if(target == null) return;
            if(!_lockCandidates.Contains(target)) _lockCandidates.Add(target);
            if(target is ICombatTarget combat && !_combatTargets.Contains(combat))
            {
                _combatTargets.Add(combat);
            }
        }

        /// <summary>
        /// 註銷陣亡或回池的場上目標
        /// </summary>
        /// <param name="target"></param>
        public void UnregisterTarget(ILockableTarget target)
        {
            if(target == null) return;
            _lockCandidates.Remove(target);
            if(target is ICombatTarget combat) _combatTargets.Remove(combat);
        }

        /// <summary>
        /// 切人完成事件回呼
        /// </summary>
        private void OnSquadSwapped(SquadSwappedEvent evt)
        {
            PlayerViewController incoming = _units[evt.IncomingSlotIndex];
            cameraController?.SetFollowTarget(incoming.VisualRootTransform, smoothTransition: true);
            if(enableDebugLogs)
            {
                Debug.Log($"[QuickSwap] 無縫切人完成！Outgoing={evt.OutgoingEntityId} -> Incoming={evt.IncomingEntityId} (Slot {evt.IncomingSlotIndex})");
            }
        }
    }
}