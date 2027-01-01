using Project.Core.Events;
using Project.Simulation.Player;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 狀態機第二層
    /// 小隊在場權與無縫切人統籌器
    /// </summary>
    public sealed class SquadPresenceManager
    {
        private readonly PlayerLocomotionSim[] _members;                        // 成員列表
        private readonly QuickSwapSolver _swapSolver = new QuickSwapSolver();   // 切人安全入場解算器
        private readonly int _swapCooldownTicks;                                // 切人冷卻

        private int _activeIndex;               // 目前主控索引
        private int _nextSwapAllowedTick = -1;  // 下個允許切人Tick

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
            // Tick數至少1
            _swapCooldownTicks = Mathf.Max(1, Mathf.RoundToInt(swapCooldownSeconds * GameSimulation.TickRate));
            _activeIndex = 0;

            // 初始狀態：0 號拳系主控在場，1 號腿系離場待機
            _members[0].SetPresence(CharacterPresenceState.OnField_Controlled);
            _members[1].SetPresence(CharacterPresenceState.OffField);
        }

        /// <summary>
        /// 將場景配置的障礙物與地面圖層遮罩轉發給內部的 QuickSwapSolver
        /// 供切人入場防卡牆檢核使用
        /// </summary>
        public void ConfigureCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            _swapSolver.SetCollisionMasks(obstacleMask, groundMask);   
        }

        /// <summary>
        /// 同步切換整支小隊的所屬區域
        /// </summary>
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

        /// <summary>
        /// 按下切人鍵 嘗試執行實戰無縫切人
        /// </summary>
        public bool TryQuickSwap(int currentTick, Vector3 cameraForwardXZ)
        {
            // 1. 還在冷卻中 不允許切人
            if(currentTick < _nextSwapAllowedTick) return false;

            // 2. 算出下一個切換的角色槽位
            int nextIndex = (_activeIndex + 1) % _members.Length;
            PlayerLocomotionSim outgoing = _members[_activeIndex];
            PlayerLocomotionSim incoming = _members[nextIndex];
            if(outgoing == null || incoming == null) return false;

            // 3. 使用舊主控當下的區域 位置 朝向
            WorldZoneType zone = outgoing.CurrentZone;
            Vector3 anchorPos = outgoing.CurrPosition;
            Quaternion anchorRot = outgoing.CurrRotation;

            Vector3 entryPos;
            Quaternion entryRot = anchorRot;
            
            // 4. 依據區域分流 處理退場與入場落點
            if(zone == WorldZoneType.Battle)
            {
                Vector3 facingXZ = anchorRot * Vector3.forward;
                if(facingXZ.sqrMagnitude < 0.001f) facingXZ = cameraForwardXZ;

                entryPos = _swapSolver.SolveSafeEntryPosition(anchorPos, facingXZ);

                // 舊角色轉為合軸殘留
                outgoing.SetPresence(CharacterPresenceState.OnField_Residual);
            }
            else
            {
                // 直接原地換角色
                entryPos = anchorPos;
                outgoing.ForceDismissOffField();
            }

            // 5. 新角上場前設定
            incoming.SetZone(zone);
            incoming.PrepareForSwapIn();
            incoming.SetPresence(CharacterPresenceState.OnField_Controlled);
            incoming.TeleportTo(entryPos, entryRot);

            // 6.更新下個主控索引 更新冷卻
            _activeIndex = nextIndex;
            _nextSwapAllowedTick = currentTick + _swapCooldownTicks;

            // 7. 廣播切換角色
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