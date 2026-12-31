using UnityEngine;

namespace Project.Core.Events
{
    /// <summary>
    /// 遊戲世界區域類型
    /// </summary>
    public enum WorldZoneType : byte
    {
        Lobby = 0,
        Battle = 1,
    }

    /// <summary>
    /// 玩家切換區域時由 Simulation 廣播
    /// 供 View 層同步響應區域規則變化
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
    /// 供攝影機與 UI 準心同步追蹤目標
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
    /// 玩家基礎動作狀態切換時廣播供表現層
    /// 驅動動畫與音效
    /// </summary>
    public readonly struct PlayerActionStateChangedEvent
    {
        public readonly ActionStateId PreviousState;
        public readonly ActionStateId CurrentState;

        public PlayerActionStateChangedEvent(ActionStateId prev, ActionStateId curr)
        {
            PreviousState = prev;
            CurrentState = curr;
        }
    }
}