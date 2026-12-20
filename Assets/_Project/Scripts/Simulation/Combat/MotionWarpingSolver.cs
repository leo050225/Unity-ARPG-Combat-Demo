using System;
using System.Collections.Generic;
using Codice.CM.Common;
using Project.Core.Combat;
using Project.Core.Debugging;
using Unity.Mathematics;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 純 C# 0 GC 戰鬥位移與障礙檢核解算器：
    /// 1. Motion Warping：起手優先鎖定目標（未鎖定則自動軟索敵最近目標），動態縮放位移倍率並畫出 F2 吸附線。
    /// 2. AnimationCurve 採樣：每 60Hz Tick 取曲線增量，取代 Root Motion 確保所有動作 Bake Into Pose 不飄移。
    /// 3. 三步驟防卡牆瞬移：CapsuleCast -> 安全退讓 -> 向下 Raycast 貼地（兼繪 F2 檢測球）。
    /// 4. 防穿柱高速突進：供腿技戰士 EX 隕落飛踢逐 Tick 檢核障礙物，絕不穿模卡柱。
    /// </summary>
    public sealed class MotionWarpingSolver
    {
        private readonly float _capsuleRadius;
        private readonly float _capsuleHeight;
        private readonly float _safetyMargin;

        private LayerMask _obstacleMask;
        private LayerMask _groundMask;

        private Vector3 _warpDirectionXZ = Vector3.forward;
        private float _plannedTotalDistance;
        private float _prevCureValue;
        
        public MotionWarpingSolver(
            float capsuleRadius = 0.4f,
            float capsuleHeight = 1.8f,
            float safetyMargin = 0.15f
        )
        {
            _capsuleRadius = capsuleRadius;
            _capsuleHeight = capsuleHeight;
            _safetyMargin = safetyMargin;

            _obstacleMask = LayerMask.GetMask("Obstacle");
            _groundMask = LayerMask.GetMask("Ground");
        }

        public void SetCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            if(obstacleMask.value != 0) _obstacleMask = obstacleMask;
            if(groundMask.value != 0) _groundMask = groundMask;
        }

        /// <summary>
        /// 招式起手時計算本次攻擊朝向與動態吸附總距離，並推送 F2 吸附目標線。
        /// </summary>
        public void BeginSkill(
            SkillConfig skill,
            Vector3 casterGroundPos,
            Vector3 desiredForwardXZ,
            ILockableTarget lockableTarget,
            IReadOnlyList<ICombatTarget> combatTargets,
            out Quaternion snappedRotation
        )
        {
            desiredForwardXZ.y = 0f;
            _warpDirectionXZ = desiredForwardXZ.sqrMagnitude > 0.0001f
                ? desiredForwardXZ.normalized
                : Vector3.forward;

            _prevCureValue = skill.displacementCurve != null ? skill.displacementCurve.Evaluate(0f) : 0f;

            ICombatTarget warpTarget = ResolveWarpTarget(skill, casterGroundPos, lockableTarget, combatTargets);

            if(warpTarget != null)
            {
                Vector3 toTarget = warpTarget.GroundPosition - casterGroundPos;
                toTarget.y = 0;
                float dist = toTarget.magnitude;

                if(dist > 0.001f)
                {
                    _warpDirectionXZ = toTarget / dist;
                }

                if(skill.useMotionWarping)
                {
                    // 扣掉目標與自身半徑＋安全停駐距離，既不打空也不穿進敵人身體
                    float effectiveStop = skill.stopDistanceFromTarget + warpTarget.BodyRadius;
                    float desiredTravel = dist - effectiveStop;
                    _plannedTotalDistance = Mathf.Clamp(desiredTravel, 0f, skill.maxWarpDistance);

                    RuntimeDebugDraw.DrawLine(
                        casterGroundPos + Vector3.up * 1.0f,
                        warpTarget.LockPointPosition,
                        new Color(0.1f, 1f, 0.55f, 1f),
                        0.45f
                    );
                }
            }

            snappedRotation = Quaternion.LookRotation(_warpDirectionXZ, Vector3.up);
        }

        /// <summary>
        /// 每 60Hz Tick 依 AnimationCurve 推進招式水平位移（EX 飛踢自動啟用 CapsuleCast 防穿柱）。
        /// </summary>
        public Vector3 EvaluateStep(SkillConfig skill, Vector3 currentGroundPos, float normalizedTime)
        {
            if(skill == null || skill.movementType == SkillMovementType.SafeTeleport) return Vector3.zero;

            float currCurve = skill.displacementCurve != null
                ? skill.displacementCurve.Evaluate(Mathf.Clamp01(normalizedTime))
                : normalizedTime;

            float deltaFraction = currCurve - _prevCureValue;
            _prevCureValue = currCurve;

            float stepDistance = deltaFraction * _plannedTotalDistance;
            if(Mathf.Abs(stepDistance) < 0.00001f) return Vector3.zero;

            Vector3 dir = stepDistance >= 0f ? _warpDirectionXZ : -_warpDirectionXZ;
            float absDist = Mathf.Abs(stepDistance);

            // EX 隕落飛踢等高速突進：起跳位移前先執行 CapsuleCast 防穿柱
            if(skill.movementType == SkillMovementType.ObstacleCheckedDash && absDist > 0.001f)
            {
                GetCapsulePoints(currentGroundPos, out Vector3 p1, out Vector3 p2);
                if(Physics.CapsuleCast(
                    p1, p2, _capsuleRadius, dir, out RaycastHit hit, absDist + _safetyMargin,
                    _obstacleMask, QueryTriggerInteraction.Ignore
                ))
                {
                    float safeDist = Mathf.Max(0f, hit.distance - _safetyMargin);
                    RuntimeDebugDraw.DrawWireSphere(
                        hit.point, _capsuleRadius, new Color(1f, 0.85f, 0.1f, 1f), 0.35f
                    );
                    return dir * safeDist;
                }
            }

            return dir * absDist;
        }

        /// <summary>
        /// 近戰武者（拳系）三步驟防卡牆瞬移演算法：
        /// Step 1：CapsuleCast 沿瞬移方向偵測 Obstacle 牆體／掩體柱
        /// Step 2：若碰撞則沿反方向安全退讓（capsuleRadius + safetyMargin）
        /// Step 3：於候選落點上方執行向下 Raycast 對齊 Ground 地面高度
        /// </summary>
        public Vector3 SolveSafeTeleport(Vector3 currentGroundPos, float maxDistance)
        {
            Vector3 dir = _warpDirectionXZ;
            float travelDistance = maxDistance;

            GetCapsulePoints(currentGroundPos, out Vector3 p1, out Vector3 p2);

            RuntimeDebugDraw.DrawWireSphere(
                currentGroundPos + Vector3.up * _capsuleRadius, _capsuleRadius, new Color(0.2f, 0.6f, 1f, 0.9f), 0.5f
            );

            if(Physics.CapsuleCast(
                p1, p2, _capsuleRadius, dir, out RaycastHit obstacleHit, maxDistance,
                _obstacleMask, QueryTriggerInteraction.Ignore
            ))
            {
                travelDistance = Mathf.Max(0f, obstacleHit.distance - _safetyMargin);

                RuntimeDebugDraw.DrawWireSphere(
                    obstacleHit.point, _capsuleRadius * 0.8f, new Color(1f, 0.15f, 0.15f, 1f), 0.6f
                );
            }

            Vector3 candidatePos = currentGroundPos + dir * travelDistance;

            Vector3 rayOrigin = candidatePos + Vector3.up * 1.5f;
            if(Physics.Raycast(
                rayOrigin, Vector3.down, out RaycastHit groundHit, 5.0f,
                _groundMask, QueryTriggerInteraction.Ignore
            ))
            {
                candidatePos.y = groundHit.point.y;
            }

            RuntimeDebugDraw.DrawLine(
                currentGroundPos + Vector3.up * 0.9f,
                candidatePos + Vector3.up * 0.9f,
                new Color(1f, 0.2f, 0.95f, 1f),
                0.6f
            );

            RuntimeDebugDraw.DrawWireSphere(
                candidatePos + Vector3.up * _capsuleRadius, _capsuleRadius, new Color(0.15f, 1f, 0.25f, 1f), 0.6f
            );

            return candidatePos;
        }

        private ICombatTarget ResolveWarpTarget(
            SkillConfig skill,
            Vector3 casterGroundPos,
            ILockableTarget lockedTarget,
            IReadOnlyList<ICombatTarget> combatTargets
        )
        {
            if(lockedTarget is ICombatTarget lockCombat && lockCombat.IsAlive)
            {
                Vector3 diff = lockCombat.GroundPosition- casterGroundPos;
                diff.y = 0f;
                float maxEngageDist = Mathf.Max(skill.maxWarpDistance * 1.5f, 6f);
                if(diff.sqrMagnitude <= maxEngageDist * maxEngageDist)
                {
                    return lockCombat;
                }
            }

            if(!skill.useMotionWarping || combatTargets == null || combatTargets.Count == 0)
            {
                return null;
            }

            float maxSearchSqr = skill.maxWarpDistance * skill.maxWarpDistance;
            ICombatTarget nerest = null;
            float bestSqr = maxSearchSqr;

            for(int i = 0; i<combatTargets.Count; i++)
            {
                ICombatTarget candidate = combatTargets[i];
                if(candidate == null || !candidate.IsAlive) continue;

                Vector3 diff = candidate.GroundPosition - casterGroundPos;
                diff.y = 0f;
                float sqr = diff.sqrMagnitude;
                if(sqr < bestSqr)
                {
                    bestSqr = sqr;
                    nerest = candidate;
                }
            }

            return nerest;
        }

        private void GetCapsulePoints(Vector3 groundPos, out Vector3 bottomCenter, out Vector3 topCenter)
        {
            float bottomY = _capsuleRadius + 0.05f;
            float topY = Mathf.Max(bottomY + 0.1f, _capsuleHeight - _capsuleRadius);
            bottomCenter = groundPos + new Vector3(0f, bottomY, 0f);
            topCenter = groundPos = new Vector3(0f, topY, 0f);
        }
    }
}