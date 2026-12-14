using System.Collections.Generic;
using Project.Core.Events;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 可被鎖定的戰鬥目標輕量介面（後續怪物與 Boss 皆實作此介面）
    /// </summary>
    public interface ILockableTarget
    {
        int EntityId {get;}
        bool IsAlive {get;}
        Vector3 LockPointPosition {get;}
    }
    
    /// <summary>
    /// 0 GC 索敵與中鍵鎖定管理器。
    /// 演算法：距離平方篩選 -> 相機前向 XZ 點積扇區過濾 -> sqrMagnitude 最近優先排序 
    /// </summary>
    public sealed class TargetLockSystem
    {
        // 快取距離平方值
        private readonly float _searchRadiusSqr;
        private readonly float _maxLockDistanceSqr;
        // 快取扇區半角的餘弦值 cos(θ)
        private readonly float _minDotThreshold;

        public ILockableTarget CurrentTarget {get; private set;}
        public bool HasTarget => CurrentTarget != null && CurrentTarget.IsAlive;

        /// <param name="searchRadius">主動索敵半徑（預設 18m）。</param>
        /// <param name="maxLockDistance">維持鎖定最大距離，超過自動解鎖（計畫書規格 25m）。</param>
        /// <param name="halfConeAngleDeg">相機前向扇區半角（預設 60 度）。</param>
        public TargetLockSystem(float searchRadius = 18f, float maxLockDistande = 25f, float halfConeAngleDeg = 60f)
        {
            _searchRadiusSqr = searchRadius * searchRadius;
            _maxLockDistanceSqr = maxLockDistande * maxLockDistande;
            _minDotThreshold = Mathf.Cos(halfConeAngleDeg * Mathf.Deg2Rad);
        }

        /// <summary>
        /// 切換鎖定狀態（玩家按下滑鼠中鍵時呼叫）。
        /// 全程採用索引 for 迴圈單趟掃描，不配置任何暫存 List、不產生裝箱或 LINQ 垃圾（0 GC）。
        /// </summary>
        /// <param name="playerPos">玩家當前邏輯世界座標。</param>
        /// <param name="cameraForwardXZ">攝影機當前朝向（內部會再次歸零 Y 軸並正規化防禦）。</param>
        /// <param name="candidates">場上所有候選可鎖定目標清單（以唯讀介面傳入，避免外部結構被意外修改）。</param>
        /// <param name="currentZone">玩家當前所處區域（Lobby 安全區禁止鎖定）。</param>
        public void ToggleLockOn(
            Vector3 playerPos,
            Vector3 cameraForwardXZ,
            IReadOnlyList<ILockableTarget> candidates,
            WorldZoneType currentZone
        )
        {
            // 安全區嚴禁鎖定 || 若目前已有鎖定目標，再按一次中鍵即解鎖
            if(currentZone == WorldZoneType.Lobby || HasTarget)
            {
                ClearLock();
                return;    
            }

            // 場上無候選目標時直接結束
            if(candidates == null || candidates.Count == 0) return;

            // 將相機前向投影至 XZ 水平面並正規化
            // 避免玩家俯視或仰視鏡頭時，因 Y 分量過大導致水平點積縮水而鎖不到眼前的敵人
            cameraForwardXZ.y = 0f;
            if(cameraForwardXZ.sqrMagnitude < 0.0001f)
            {
                // 極端防禦：若相機幾乎垂直朝上或朝下導致水平分量趨近 0，退回世界前方防除以零
                cameraForwardXZ = Vector3.forward;
            }
            else
            {
                cameraForwardXZ.Normalize();
            }

            // 單趟掃描追蹤最佳候選者
            ILockableTarget bestTarget = null;
            float bestSqrDist = float.MaxValue;

            for(int i = 0; i<candidates.Count; i++)
            {
                ILockableTarget candidate = candidates[i];

                if(candidate == null || !candidate.IsAlive) continue;

                // 計算玩家指向目標的水平位移向量
                Vector3 toTarget = candidate.LockPointPosition - playerPos;
                toTarget.y = 0;
                float sqrDist = toTarget.sqrMagnitude;

                // 剔除超出索敵半徑
                if(sqrDist > _searchRadiusSqr || sqrDist < 0.0001f) continue;

                // 計算是否在玩家前方扇形內
                float invDist = 1f / math.sqrt(sqrDist);
                float dot = (toTarget.x * cameraForwardXZ.x + toTarget.z * cameraForwardXZ.z) * invDist;
                if(dot < _minDotThreshold) continue;

                // 比較距離 紀錄目前距離最近的
                if(sqrDist < bestSqrDist)
                {
                    bestSqrDist = sqrDist;
                    bestTarget = candidate;
                }
            }

            // 若成功找到合法目標，更新狀態並透過 0 GC EventBus 通知攝影機與 UI 準星
            if(bestTarget != null)
            {
                CurrentTarget = bestTarget;
                EventBus.Publish(new LockOnTargetChangedEvent(bestTarget.EntityId, bestTarget.LockPointPosition));
            }
        }

        /// <summary>
        /// 由 PlayerLocomotionSim 在每個 60Hz 邏輯 Tick 開頭呼叫，驗證當前鎖定是否依然合法。
        /// 當玩家進入安全區、目標死亡、或雙方水平距離拉開超過 25m 時，自動解除鎖定。
        /// </summary>
        public void ValidateLock(Vector3 playerPos, WorldZoneType currentZone)
        {
            if(CurrentTarget == null) return;
            

            if(currentZone == WorldZoneType.Lobby || !CurrentTarget.IsAlive)
            {
                ClearLock();
                return;
            }

            Vector3 diff = CurrentTarget.LockPointPosition - playerPos;
            diff.y = 0;
            if(diff.sqrMagnitude > _maxLockDistanceSqr)
            {
                ClearLock();
            }
        }

        public void ClearLock()
        {
            if(CurrentTarget == null) return;

            CurrentTarget = null;
            EventBus.Publish(new LockOnTargetChangedEvent(0, Vector3.zero));
        }
    }
}