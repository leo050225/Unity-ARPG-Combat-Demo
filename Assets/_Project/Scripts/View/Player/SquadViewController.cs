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
    [DefaultExecutionOrder(-25)]
    public sealed class SquadViewController : MonoBehaviour
    {
        [Header("雙角色單位（0: 近戰武者拳系 ／ 1: 腿技戰士踢擊）")]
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

        private PlayerViewController[] _units;
        private TargetLockSystem _sharedLockSystem;
        private SquadPresenceManager _squadMgr;
        private Action<SquadSwappedEvent> _onSquadSwappedHandler;

        private readonly List<ILockableTarget> _lockCandidates = new List<ILockableTarget>(32);
        private readonly List<ICombatTarget> _combatTargets = new List<ICombatTarget>(32);

        public PlayerViewController ActievUnit => _units[_squadMgr.ActiveIndex];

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

            _squadMgr = new SquadPresenceManager(
                fistUnit.Simulation, kickUnit.Simulation, swapCooldownSeconds
            );
            _squadMgr.ConfigureCollisionMasks(obstacleMask, groundMask);

            _onSquadSwappedHandler = OnSquadSwapped;
        }

        private void OnEnable()
        {
            EventBus.Subscribe(_onSquadSwappedHandler);
        }

        private void Start()
        {
            if(_squadMgr == null) return;

            _squadMgr.SetSquadZone(initiaZone);

            cameraController?.SetFollowTarget(ActievUnit.VisualRootTransform, smoothTransition: false);
        }

        private void OnDisable()
        {
            EventBus.Unsubscribe(_onSquadSwappedHandler);
        }

        private void Update()
        {
            if(_squadMgr == null || inputMgr == null || cameraController == null) return;

            if(inputMgr.SwitchClassPressedThisFrame && GameSimulation.Active != null)
            {
                _squadMgr.TryQuickSwap(GameSimulation.Active.CurrentTick, cameraController.ForwardXZ);
            }

            PlayerViewController active = ActievUnit;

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

        public void SetSquadZone(WorldZoneType zone)
        {
            _squadMgr?.SetSquadZone(zone);
        }

        public void RegisterTarget(ILockableTarget target)
        {
            if(target == null) return;
            if(!_lockCandidates.Contains(target)) _lockCandidates.Add(target);
            if(target is ICombatTarget combat && !_combatTargets.Contains(combat))
            {
                _combatTargets.Add(combat);
            }
        }

        public void UnregisterTarget(ILockableTarget target)
        {
            if(target == null) return;
            _lockCandidates.Remove(target);
            if(target is ICombatTarget combat) _combatTargets.Remove(combat);
        }

        private void OnSquadSwapped(SquadSwappedEvent evt)
        {
            PlayerViewController incoming = _units[evt.IncomingSlotIndex];
            cameraController?.SetFollowTarget(incoming.VisualRootTransform, smoothTransition: true);
            Debug.Log($"[QuickSwap] 無縫切人完成！Outgoing={evt.OutgoingEntityId} -> Incoming={evt.IncomingEntityId} (Slot {evt.IncomingSlotIndex})");
        }
    }
}