using UnityEngine;

namespace Project.Core.Events
{
    /// <summary>
    /// 遊戲世界區域類型
    /// 用於區域規則
    /// </summary>
    public enum WorldZoneType : byte
    {
        Lobby = 0,
        Battle = 1,
    }

    /// <summary>
    /// 基礎動作狀態
    /// </summary>
    public enum BasicActionState : byte
    {
        Idle = 0,
        Walk = 1,
        Run = 2,
        Dodge = 3,
    }

    /// <summary>
    /// 玩家切換安全區/戰鬥區時 廣播
    /// </summary>
    public readonly struct ZoneChangeEvent
    {
        public readonly WorldZoneType NewZone;

        public ZoneChangeEvent(WorldZoneType newZone)
        {
            NewZone = newZone;
        }
    }

    /// <summary>
    /// 中鍵鎖定目標變更時 廣播(TargetId == 0 代表解除鎖定)
    /// </summary>
    public readonly struct LockOnTargetChangedEvent
    {
        public readonly int TargetId;
        public readonly Vector3 TargetPos;

        public LockOnTargetChangedEvent(int targetId, Vector3 targetPos)
        {
            TargetId = targetId;
            TargetPos = targetPos;
        }
    }

    /// <summary>
    /// 玩家基礎動作狀態切換時廣播，供表現層驅動動畫與音效
    /// </summary>
    public readonly struct PlayerActionStateChangedEvent
    {
        public readonly BasicActionState PreviousState;
        public readonly BasicActionState CurrentState;

        public PlayerActionStateChangedEvent(BasicActionState prev, BasicActionState curr)
        {
            PreviousState = prev;
            CurrentState = curr;
        }
    }
}