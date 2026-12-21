using System;
using System.Collections.Generic;
using Project.Core.Debugging;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 單次命中傷害負載（值型別、0 GC）。
    /// </summary>
    public readonly struct HitPayload
    {
        public readonly int AttackInstanceId;
        public readonly int AttackerEntityId;
        public readonly float Damage;
        public readonly float DazeValue;
        public readonly Vector3 KnockbackDirectionXZ;
        public readonly float KnockbackDistance;
        public readonly bool IsHeavyAttack;
        public readonly int HitstopTicks;
        public readonly Vector3 HitPoint;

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
    /// 可受擊的戰鬥目標介面（木樁、近戰怪與 Boss 皆實作此介面）。
    /// </summary>
    public interface ICombatTarget : ILockableTarget
    {
        Vector3 GroundPosition {get;}
        float BodyRadius {get;}
        float BodyHeight {get;}
        bool IsInvincible {get;}
        void ApplyHit(in HitPayload payload);
    }

    /// <summary>
    /// 固定長度 EntityId 去重緩衝器（0 GC，取代 HashSet&lt;int&gt; 避免動態擴容與列舉開銷）。
    /// 搭配遞增的 AttackInstanceId 防止同一招在連續 Active Tick 中重複命中同一敵人。
    /// </summary>
    public sealed class HitDedupBuffer
    {
        private readonly int[] _hitEntityIds;
        private int _count;
        
        public int AttackInstanceId {get; private set;}
        public int Count => _count;

        public HitDedupBuffer(int capacity = 32)
        {
            _hitEntityIds = new int[capacity];
        }
        
        /// <summary>
        /// 開始一記新攻擊（或多段攻擊的新一段）時呼叫，重置去重名單並綁定新實例 ID
        /// </summary>
        public void Reset(int newAttackInstanceId)
        {
            AttackInstanceId = newAttackInstanceId;
            _count = 0;
        }

        public bool Contains(int entityId)
        {
            for(int i = 0; i<_count; i++)
            {
                if(_hitEntityIds[i] == entityId) return true;
            }
            return false;
        }

        public bool TryAdd(int entityId)
        {
            if(Contains(entityId) || _count >= _hitEntityIds.Length) return false;
            
            _hitEntityIds[_count++] = entityId;
            return true;
        }
    }

    /// <summary>
    /// 純數學 0 GC 戰鬥幾何掃描器（取代骨骼 Collider，零物理剛體穿透問題）。
    /// </summary>
    public static class CombatGeometry
    {
        /// <summary>
        /// XZ 水平扇形 + Y 高度柱體掃描（將符合條件且尚未在 dedup 內的目標寫入 outResults，回傳命中數量）。
        /// </summary>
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
            forward.y = 0f;
            float fwdSqr = forward.sqrMagnitude;
            Vector3 fwdXZ = fwdSqr > 0.0001f ? forward / Mathf.Sqrt(fwdSqr) : Vector3.forward;

            if(emitDebugDraw)
            {
                RuntimeDebugDraw.DrawSectorXZ(
                    origin, fwdXZ, radius, halfAngleDeg, height, new Color(1f, 0.35f, 0.1f, 0.9f), debugDuration);
            }

            if(candidates == null || candidates.Count == 0|| outResults == null || outResults.Length == 0)
            {
                return 0;
            }

            float cosHalfAngle = Mathf.Cos(halfAngleDeg * Mathf.Deg2Rad);
            float originBottomY = origin.y;
            float originTopY = origin.y + height;
            int hitCount = 0;

            for(int i = 0; i<candidates.Count; i++)
            {
                if(hitCount >= outResults.Length) break;

                ICombatTarget target = candidates[i];
                if(target == null || !target.IsAlive || target.IsInvincible) continue;
                if(dedup != null && dedup.Contains(target.EntityId)) continue;

                Vector3 tPos = target.GroundPosition;

                if(tPos.y > originTopY || tPos.y + target.BodyHeight < originBottomY) continue;

                float dx = tPos.x - origin.x;
                float dz = tPos.z - origin.z;
                float sqrDist = dx * dx + dz * dz;
                float effectiveRadius = radius + target.BodyRadius;
                if(sqrDist > effectiveRadius * effectiveRadius) continue;

                float bodyRadiusSqr = target.BodyRadius * target.BodyRadius;
                if(sqrDist > bodyRadiusSqr && halfAngleDeg < 179.9f)
                {
                    float invDist = 1f / Mathf.Sqrt(sqrDist);
                    float dot = (dx * fwdXZ.x + dz * fwdXZ.z) * invDist;
                    if(dot < cosHalfAngle) continue;
                }

                dedup?.TryAdd(target.EntityId);
                outResults[hitCount++] = target;
            }

            return hitCount;
        }
        
        /// <summary>
        /// XZ 水平圓形 + Y 高度圓柱掃描（用於震地、旋風連環踢等 360° AoE）。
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
            if(emitDebugDraw)
            {
                RuntimeDebugDraw.DrawCylinderXZ(
                    center, radius, height, new Color(0.2f, 0.85f, 1f, 0.9f), debugDuration);
            }

            if(candidates == null || candidates.Count == 0 || outResults == null || outResults.Length == 0)
            {
                return 0;
            }

            float bottomY = center.y;
            float topY = center.y + height;
            int hitCount = 0;

            for(int i = 0; i<candidates.Count; i++)
            {
                if(hitCount >= outResults.Length) break;

                ICombatTarget target = candidates[i];
                if(target == null || !target.IsAlive || target.IsInvincible) continue;
                if(dedup != null && dedup.Contains(target.EntityId)) continue;

                Vector3 tPos = target.GroundPosition;

                if(tPos.y > topY || tPos.y + target.BodyHeight < bottomY) continue;

                float dx = tPos.x - center.x;
                float dz = tPos.z - center.z;
                float effectiveRadius = radius + target. BodyRadius;
                if(dx * dx + dz * dz > effectiveRadius * effectiveRadius) continue;

                dedup?.TryAdd(target.EntityId);
                outResults[hitCount++] = target;
            }
            
            return hitCount;
        }
    }
}