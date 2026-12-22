using Project.Core.Events;
using Project.Simulation.Player;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 第二層狀態機統籌器：管理雙角色小隊的在場權（OnField_Controlled / OnField_Residual / offField）
    /// 與實戰無縫切人（QuickSwap）。
    /// </summary>
    public sealed class SquadPresenceManager
    {
        private readonly PlayerLocomotionSim[] _members;
        private readonly QuickSwapSolver _swapSolver = new QuickSwapSolver();
        private readonly int _swapCooldownTicks;

        private int _activeIndex;
        private int _nextSwapAllowedTick = -1;

        public int ActiveIndex => _activeIndex;
        public PlayerLocomotionSim ActiveMember => _members[_activeIndex];
        private int MemberCount => _members.Length;

        public SquadPresenceManager(
            PlayerLocomotionSim fistMember,
            PlayerLocomotionSim kickMember,
            float swapCooldownSeconds = 0.45f
        )
        {
            _members = new [] {fistMember, kickMember};
            _swapCooldownTicks = Mathf.Max(1, Mathf.RoundToInt(swapCooldownSeconds * GameSimulation.TickRate));
            _activeIndex = 0;

            // 初始狀態：0 號拳系主控在場，1 號腿系離場待機
            _members[0].SetPresence(CharacterPresenceState.OnField_Controlled);
            _members[1].SetPresence(CharacterPresenceState.offField);
        }

        public void ConfigureCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            _swapSolver.SetCollisionMasks(obstacleMask, groundMask);   
        }

        public void SetSquadZone(WorldZoneType zone)
        {
            for(int i = 0; i<_members.Length; i++)
            {
                _members[i].SetZone(zone);

                if(zone == WorldZoneType.Lobby && i != _activeIndex)
                {
                    _members[i].ForceDismissOffField();
                }
            }
        }

        public bool TryQuickSwap(int currentTick, Vector3 cameraForwardXZ)
        {
            if(currentTick < _nextSwapAllowedTick) return false;

            int nextIndex = (_activeIndex + 1) % _members.Length;
            PlayerLocomotionSim outgoing = _members[_activeIndex];
            PlayerLocomotionSim incoming = _members[nextIndex];
            if(outgoing == null || incoming == null) return false;

            WorldZoneType zone = outgoing.CurrentZone;
            Vector3 anchorPos = outgoing.CurrPosition;
            Quaternion anchorRot = outgoing.CurrRotation;

            Vector3 entryPos;
            Quaternion entryRot = anchorRot;

            if(zone == WorldZoneType.Battle)
            {
                Vector3 facingXZ = anchorRot * Vector3.forward;
                if(facingXZ.sqrMagnitude < 0.001f) facingXZ = cameraForwardXZ;

                entryPos = _swapSolver.SolveSafeEntryPosition(anchorPos, facingXZ);

                outgoing.SetPresence(CharacterPresenceState.OnField_Residual);
            }
            else
            {
                entryPos = anchorPos;
                outgoing.ForceDismissOffField();
            }

            incoming.SetZone(zone);
            incoming.PrepareForSwapIn();
            incoming.SetPresence(CharacterPresenceState.OnField_Controlled);
            incoming.TeleportTo(entryPos, entryRot);

            _activeIndex = nextIndex;
            _nextSwapAllowedTick = currentTick + _swapCooldownTicks;

            EventBus.Publish(new SquadSwappedEvent(
                outgoing.ActionHfsm.CharacterEntityId,
                incoming.ActionHfsm.CharacterEntityId,
                nextIndex,
                entryPos
            ));

            return true;
        }
    }
}