using System.Collections.Generic;
using Project.Core.Debugging;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    ///單次攻擊命中的唯讀傷害與回饋資料封包
    /// 由 CharacterActionHFSM 在確認幾何掃描命中後封裝
    /// </summary>
    public readonly struct HitPayload
    {
        public readonly int AttackInstanceId;           // 攻擊實例 編號
        public readonly int AttackerEntityId;           // 攻擊者編號
        public readonly float Damage;                   // 結算後最終傷害
        public readonly float DazeValue;                // 消韌值
        public readonly Vector3 KnockbackDirectionXZ;   // 正規化後 擊退方向
        public readonly float KnockbackDistance;        // 擊退距離
        public readonly bool IsHeavyAttack;             // 是否為重擊
        public readonly int HitstopTicks;               // 命中卡頓 Tick 數
        public readonly Vector3 HitPoint;               // 受擊落點的世界座標

        public HitPayload(
            int attackInstanceId,
            int attackerEntityId,
            float damge,
            float dazeValue,
            Vector3 knockbackDirectionXZ,
            float knockbackDistance,
            bool isHeavyAttack,
            int hitstopTicks,
            Vector3 hitPoint
        )
        {
            AttackInstanceId = attackInstanceId;
            AttackerEntityId = attackerEntityId;
            Damage = damge;
            DazeValue = dazeValue;
            KnockbackDirectionXZ = knockbackDirectionXZ;
            KnockbackDistance = knockbackDistance;
            IsHeavyAttack = isHeavyAttack;
            HitstopTicks = hitstopTicks;
            HitPoint = hitPoint;
        }
    }
    
    /// <summary>
    /// 可受擊戰鬥實體的純邏輯介面
    /// </summary>
    public interface ICombatTarget : ILockableTarget
    {
        Vector3 GroundPosition {get;}           // 目標腳底中心 世界座標
        float BodyRadius {get;}                 // 目標受擊半徑
        float BodyHeight {get;}                 // 目標受擊垂直高度
        bool IsInvincible {get;}                // 是否無敵
        void ApplyHit(in HitPayload payload);   // 結算最終傷害與擊退
    }

    /// <summary>
    /// 固定長度 EntityId 去重緩衝器（0 GC，取代 HashSet&lt;int&gt; 避免動態擴容與列舉開銷）
    /// 搭配遞增的 AttackInstanceId 防止同一招在連續 Active Tick 中重複命中同一敵人
    /// </summary>
    public sealed class HitDedupBuffer
    {
        private readonly int[] _hitEntityIds;   // 存儲本輪椅命終目標
        private int _count;                     // 紀錄中 有效數量
        
        public int AttackInstanceId {get; private set;} // 攻擊實例流水號
        public int Count => _count;

        public HitDedupBuffer(int capacity = 32)
        {
            _hitEntityIds = new int[capacity];
        }
        
        /// <summary>
        /// 開始 新攻擊 或 多段攻擊到達重製週期 時呼叫 重置去重名單並綁定新實例 ID
        /// </summary>
        public void Reset(int newAttackInstanceId)
        {
            AttackInstanceId = newAttackInstanceId;
            _count = 0;
        }

        /// <summary>
        /// 檢查指定目標是否已被命中過
        /// </summary>
        public bool Contains(int entityId)
        {
            for(int i = 0; i<_count; i++)
            {
                if(_hitEntityIds[i] == entityId) return true;
            }
            return false;
        }

        /// <summary>
        /// 將新的命中目標存儲
        /// </summary>
        public bool TryAdd(int entityId)
        {
            if(Contains(entityId) || _count >= _hitEntityIds.Length) return false;
            
            _hitEntityIds[_count++] = entityId;
            return true;
        }
    }

    /// <summary>
    /// 數學近戰幾何判定工具庫
    /// </summary>
    public static class CombatGeometry
    {
        /// <summary>
        /// 3D扇形柱體掃描
        /// 狀態與去重 → Y 軸區間重疊 → 水平距離平方 → 貼身寬容與點積夾角
        /// </summary>
        /// /// <param name="origin">扇形圓心底面世界座標（已套用 SkillConfig.hitForwardOffset）。</param>
        /// <param name="forward">攻擊朝向向量（內部會自動壓平至 XZ 平面並安全正規化）。</param>
        /// <param name="radius">攻擊扇形半徑（判定時會自動加上目標自身的 BodyRadius）。</param>
        /// <param name="halfAngleDeg">扇形半張角（度數，總張角為兩倍；>= 179.9° 時自動跳過角度檢核）。</param>
        /// <param name="height">扇形柱體由 origin.y 向上延伸的垂直高度。</param>
        /// <param name="candidates">場上所有候選受擊目標清單。</param>
        /// <param name="dedup">本招使用的命中去重緩衝器（可為 null 表示不去重）。</param>
        /// <param name="outResults">呼叫端預分配的輸出緩衝陣列，用來承接本 Tick 新命中的目標。</param>
        /// <param name="emitDebugDraw">是否在本次呼叫向 RuntimeDebugDraw 推送一次橘紅色扇形線框（供 F2 實機除錯）。</param>
        /// <param name="debugDuration">除錯線框的顯示存活秒數。</param>
        /// <returns>本輪實際新命中並寫入 outResults 的目標數量。</returns>
        public static int OverLapSectorXZ(
            Vector3 origin,
            Vector3 forward,
            float radius,
            float halfAngleDeg,
            float height,
            IReadOnlyList<ICombatTarget> candidates,
            HitDedupBuffer dedup,
            ICombatTarget[] outResults,
            bool emitDebugDraw = false,
            float debugDuration = 0.15f
        )
        {
            // 先將攻擊方向壓平 並 正規化
            forward.y = 0f;
            float fwdSqr = forward.sqrMagnitude;
            Vector3 fwdXZ = fwdSqr > 0.0001f ? forward / Mathf.Sqrt(fwdSqr) : Vector3.forward;

            // 繪製幾何判定框
            if(emitDebugDraw)
            {
                RuntimeDebugDraw.DrawSectorXZ(
                    origin, fwdXZ, radius, halfAngleDeg, height, new Color(1f, 0.35f, 0.1f, 0.9f), debugDuration);
            }

            // 無目標 陣列無空間
            if(candidates == null || candidates.Count == 0|| outResults == null || outResults.Length == 0)
            {
                return 0;
            }
            
            // 預計算
            // 點積
            float cosHalfAngle = Mathf.Cos(halfAngleDeg * Mathf.Deg2Rad);
            // Y軸上下界
            float originBottomY = origin.y;
            float originTopY = origin.y + height;

            int hitCount = 0;

            for(int i = 0; i<candidates.Count; i++)
            {
                // 輸出緩衝溢出
                if(hitCount >= outResults.Length) break;

                // 1. 無效資料 死亡狀態 無敵狀態 已被命中過
                ICombatTarget target = candidates[i];
                if(target == null || !target.IsAlive || target.IsInvincible) continue;
                if(dedup != null && dedup.Contains(target.EntityId)) continue;

                Vector3 tPos = target.GroundPosition;

                // 2. 目標底部過高 或 目標頂部過低
                if(tPos.y > originTopY || tPos.y + target.BodyHeight < originBottomY) continue;

                // 3. 距離過遠
                float dx = tPos.x - origin.x;
                float dz = tPos.z - origin.z;
                float sqrDist = dx * dx + dz * dz;
                float effectiveRadius = radius + target.BodyRadius;
                if(sqrDist > effectiveRadius * effectiveRadius) continue;

                // 4. 扇形檢測
                float bodyRadiusSqr = target.BodyRadius * target.BodyRadius;
                if(sqrDist > bodyRadiusSqr && halfAngleDeg < 179.9f)
                {
                    float invDist = 1f / Mathf.Sqrt(sqrDist);
                    // 攻擊方向和角色朝向目標的點積
                    float dot = (dx * fwdXZ.x + dz * fwdXZ.z) * invDist;
                    if(dot < cosHalfAngle) continue;
                }

                // 通過檢核
                // 防多段攻擊 每Tick扣血
                dedup?.TryAdd(target.EntityId);
                // 加入復用陣列
                outResults[hitCount++] = target;
            }

            return hitCount;
        }
        
        /// <summary>
        /// 3D圓柱體掃描
        /// </summary>
        public static int OverlapCylinderXZ(
            Vector3 center,
            float radius,
            float height,
            IReadOnlyList<ICombatTarget> candidates,
            HitDedupBuffer dedup,
            ICombatTarget[] outResults,
            bool emitDebugDraw = false,
            float debugDuration = 0.15f
        )
        {
            // 繪製幾何判定框
            if(emitDebugDraw)
            {
                RuntimeDebugDraw.DrawCylinderXZ(
                    center, radius, height, new Color(0.2f, 0.85f, 1f, 0.9f), debugDuration);
            }
            
            // 無目標 陣列無空間
            if(candidates == null || candidates.Count == 0 || outResults == null || outResults.Length == 0)
            {
                return 0;
            }

            // 預計算
            float bottomY = center.y;
            float topY = center.y + height;
            int hitCount = 0;

            for(int i = 0; i<candidates.Count; i++)
            {
                // 輸出緩衝溢出
                if(hitCount >= outResults.Length) break;
                
                ICombatTarget target = candidates[i];

                // 1. 無效資料 死亡狀態 無敵狀態 已被命中過
                if(target == null || !target.IsAlive || target.IsInvincible) continue;
                if(dedup != null && dedup.Contains(target.EntityId)) continue;

                Vector3 tPos = target.GroundPosition;

                // 2. 目標底部過高 或 目標頂部過低
                if(tPos.y > topY || tPos.y + target.BodyHeight < bottomY) continue;

                // 3. 距離過遠
                float dx = tPos.x - center.x;
                float dz = tPos.z - center.z;
                float effectiveRadius = radius + target. BodyRadius;
                if(dx * dx + dz * dz > effectiveRadius * effectiveRadius) continue;

                // 通過檢測
                dedup?.TryAdd(target.EntityId);
                outResults[hitCount++] = target;
            }
            
            return hitCount;
        }
    }
}