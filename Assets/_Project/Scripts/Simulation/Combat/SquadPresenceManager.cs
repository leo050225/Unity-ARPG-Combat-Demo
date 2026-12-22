using System.Threading;
using Project.Simulation.Player;
using Unity.AI.Navigation.LowLevel;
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
        }
    }
}