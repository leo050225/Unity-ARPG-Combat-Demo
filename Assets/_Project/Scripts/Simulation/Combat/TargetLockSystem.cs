using System.Collections.Generic;
using Project.Core.Events;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 可被鎖定的戰鬥目標介面
    /// </summary>
    public interface ILockableTarget
    {
        int EntityId {get;}             // 目標唯一實體識別碼
        bool IsAlive {get;}             // 目標目前是否仍存活且可被鎖定
        Vector3 LockPointPosition {get;}// 鎖定基準點世界座標
    }
    
    /// <summary>
    /// 純 C# 0 GC 目標鎖定與距離維持系統
    /// 距離平方篩選 -> 相機前向扇區過濾 -> 根據最近的絕對距離優先排序 
    /// </summary>
    public sealed class TargetLockSystem
    {
        private readonly float _searchRadiusSqr;    // 索敵距離平方
        private readonly float _maxLockDistanceSqr; // 維持鎖定的最遠距離平方
        private readonly float _minDotThreshold;    // 快取扇區半角的餘弦值 cos(θ)

        public ILockableTarget CurrentTarget {get; private set;}
        public bool HasTarget => CurrentTarget != null && CurrentTarget.IsAlive;

        /// <summary>
        /// 初始化索敵用數據
        /// </summary>
        public TargetLockSystem(float searchRadius = 18f, float maxLockDistance = 25f, float halfConeAngleDeg = 60f)
        {
            _searchRadiusSqr = searchRadius * searchRadius;
            _maxLockDistanceSqr = maxLockDistance * maxLockDistance;
            _minDotThreshold = Mathf.Cos(halfConeAngleDeg * Mathf.Deg2Rad);
        }

        /// <summary>
        /// 切換鎖定狀態（玩家按下滑鼠中鍵時由 View 層觸發）
        /// 若處於安全區或目前已有鎖定目標，則直接解除鎖定；否則執行單趟 0 GC 索敵並鎖定視野內最近敵人
        /// </summary>
        public void ToggleLockOn(
            Vector3 playerPos,
            Vector3 cameraForwardXZ,
            IReadOnlyList<ILockableTarget> candidates,
            WorldZoneType currentZone
        )
        {
            // 在安全區 或 已鎖定目標
            if(currentZone == WorldZoneType.Lobby || HasTarget)
            {
                ClearLock();
                return;    
            }

            // 場上沒有可以鎖定的目標
            if(candidates == null || candidates.Count == 0) return;

            // 1. 攝影機前方方向投影水平XZ 再正規化
            cameraForwardXZ.y = 0f;

            cameraForwardXZ = cameraForwardXZ.sqrMagnitude >= 0.0001f ? cameraForwardXZ.normalized :  Vector3.forward;

            // 2. 單趟線性掃描所有候選目標
            ILockableTarget bestTarget = null;
            float bestSqrDist = float.MaxValue;
            // 使用for避免迭代器裝箱
            for(int i = 0; i<candidates.Count; i++)
            {
                ILockableTarget candidate = candidates[i];

                if(candidate == null || !candidate.IsAlive) continue;

                // 計算水平面距離
                Vector3 toTarget = candidate.LockPointPosition - playerPos;
                toTarget.y = 0;
                float sqrDist = toTarget.sqrMagnitude;

                // 剔除超出索敵半徑
                if(sqrDist > _searchRadiusSqr || sqrDist < 0.0001f) continue;

                // 前向視野扇區
                float invDist = 1f / Mathf.Sqrt(sqrDist);
                float dot = (toTarget.x * cameraForwardXZ.x + toTarget.z * cameraForwardXZ.z) * invDist;
                // 不在扇形內
                if(dot < _minDotThreshold) continue;

                // 比較距離 記錄目前距離最近的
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
        /// 鎖定合法性週期檢核
        /// 當玩家進入安全區、目標死亡、或雙方水平距離拉開超過指定距離時，自動解除鎖定
        /// </summary>
        public void ValidateLock(Vector3 playerPos, WorldZoneType currentZone)
        {
            if(CurrentTarget == null) return;
            
            // 在安全區 或 目標死亡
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

        /// <summary>
        /// 強制清空當前鎖定目標
        /// </summary>
        public void ClearLock()
        {
            if(CurrentTarget == null) return;

            CurrentTarget = null;

            EventBus.Publish(new LockOnTargetChangedEvent(0, Vector3.zero));
        }
    }
}