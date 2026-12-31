using System.Collections.Generic;
using Project.Core.Combat;
using Project.Core.Debugging;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 招式位移與空間障礙解算器
    /// </summary>
    public sealed class MotionWarpingSolver
    {
        // 角色碰撞膠囊的幾何尺寸與防貼牆安全餘量
        private readonly float _capsuleRadius;
        private readonly float _capsuleHeight;
        private readonly float _safetyMargin;
        
        // 遮罩
        private LayerMask _obstacleMask;
        private LayerMask _groundMask;

        // 單次招式內的執行期狀態
        private Vector3 _warpDirectionXZ = Vector3.forward; // 本次招式鎖定的水平推進／瞬移單位方向
        private float _plannedTotalDistance;                // 本次招式預計走完的總水平位移距離
        private float _prevCureValue;                       // 上一次採樣到的累計位移曲線 Y 值 用來計算本 Tick 增量
        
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
        
        /// <summary>
        /// 注入遮罩
        /// </summary>
        public void SetCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            if(obstacleMask.value != 0) _obstacleMask = obstacleMask;
            if(groundMask.value != 0) _groundMask = groundMask;
        }

        /// <summary>
        /// 招式起手第 0 Tick 呼叫 決定本次出招的最終朝向與總移動距離
        /// 會優先對齊中鍵鎖定目標 
        /// 其次嘗試近距軟索敵；若啟用 Motion Warping 則依敵我間距動態伸縮總位移
        /// <param name="skill">即將施放的招式配置。</param>
        /// <param name="casterGroundPos">施法者起手瞬間的腳底世界座標。</param>
        /// <param name="desiredForwardXZ">玩家輸入或當前朝向所指定的期望方向。</param>
        /// <param name="lockableTarget">目前的中鍵鎖定目標（未鎖定時為 null）。</param>
        /// <param name="combatTargets">場上所有候選戰鬥目標（未鎖定時供軟索敵掃描）。</param>
        /// <param name="snappedRotation">輸出對齊後的目標旋轉四元數，供移動層在起手瞬間轉身。</param>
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
            // 1. 將期望方向 壓平正規化
            desiredForwardXZ.y = 0f;
            _warpDirectionXZ = desiredForwardXZ.sqrMagnitude > 0.0001f
                ? desiredForwardXZ.normalized
                : Vector3.forward;

            // 2. 記錄位移曲線在 t = 0 時的起始基準值，供第一個 Tick 計算曲線差分增量
            _prevCureValue = skill.displacementCurve != null ? skill.displacementCurve.Evaluate(0f) : 0f;

            // 3. 先寫入招式預設的基礎前進距離作為保底值
            _plannedTotalDistance = skill.baseForwardDistance;

            // 4. 解析本次出招的吸附對象
            ICombatTarget warpTarget = ResolveWarpTarget(skill, casterGroundPos, lockableTarget, combatTargets);

            if(warpTarget != null)
            {
                // 將出招方向強制轉向目標
                Vector3 toTarget = warpTarget.GroundPosition - casterGroundPos;
                toTarget.y = 0;
                float dist = toTarget.magnitude;

                if(dist > 0.001f)
                {
                    _warpDirectionXZ = toTarget / dist;
                }

                // 若該招允許 Motion Warping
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
        /// 每個 60Hz 邏輯 Tick 呼叫：對位移曲線做「相鄰幀差分採樣」，輸出本 Tick 應推進的水平位移向量。
        /// 若為高速突進型招式（ObstacleCheckedDash），會額外執行 CapsuleCast 在撞到牆柱前提前煞車。
        /// </summary>
        public Vector3 EvaluateStep(SkillConfig skill, Vector3 currentGroundPos, float normalizedTime)
        {
            // 瞬移型技能走 SolveSafeTeleport，不走逐幀位移曲線
            if(skill == null || skill.movementType == SkillMovementType.SafeTeleport) return Vector3.zero;
            
            // 採樣當前歸一化進度對應的累計位移比例
            float currCurve = skill.displacementCurve != null
                ? skill.displacementCurve.Evaluate(Mathf.Clamp01(normalizedTime))
                : normalizedTime;

            // 本Tick推進比例 = 本幀曲線值 - 上幀曲線值
            float deltaFraction = currCurve - _prevCureValue;
            _prevCureValue = currCurve;

            // 依正負號決定沿鎖定朝向前衝或反方向後撤
            float stepDistance = deltaFraction * _plannedTotalDistance;
            if(Mathf.Abs(stepDistance) < 0.00001f) return Vector3.zero;

            Vector3 dir = stepDistance >= 0f ? _warpDirectionXZ : -_warpDirectionXZ;
            float absDist = Mathf.Abs(stepDistance);

            /// 高速突進障礙攔截：在真正移動前沿突進方向投射角色膠囊，防高速單步位移直接穿進掩體柱
            if(skill.movementType == SkillMovementType.ObstacleCheckedDash && absDist > 0.001f)
            {
                GetCapsulePoints(currentGroundPos, out Vector3 p1, out Vector3 p2);
                if(Physics.CapsuleCast(
                    p1, p2, _capsuleRadius, dir, out RaycastHit hit, absDist + _safetyMargin,
                    _obstacleMask, QueryTriggerInteraction.Ignore
                ))
                {
                    // 瞬移位置
                    float safeDist = Mathf.Max(0f, hit.distance - _safetyMargin);

                    // 可視化
                    RuntimeDebugDraw.DrawWireSphere(
                        hit.point, _capsuleRadius, new Color(1f, 0.85f, 0.1f, 1f), 0.35f
                    );
                    return dir * safeDist;
                }
            }

            return dir * absDist;
        }

        /// <summary>
        /// 瞬移類招式 防卡牆與貼地演算
        /// </summary>
        public Vector3 SolveSafeTeleport(Vector3 currentGroundPos, float maxDistance)
        {
            Vector3 dir = _warpDirectionXZ;
            float travelDistance = maxDistance;

            // 膠囊圓心
            GetCapsulePoints(currentGroundPos, out Vector3 p1, out Vector3 p2);

            // 可視化
            RuntimeDebugDraw.DrawWireSphere(
                currentGroundPos + Vector3.up * _capsuleRadius, _capsuleRadius, new Color(0.2f, 0.6f, 1f, 0.9f), 0.5f
            );

            // 沿瞬移路徑做膠囊掃描；CapsuleCast 回傳的 distance 即為「膠囊外緣貼牆前可安全移動的中心距離」
            if(Physics.CapsuleCast(
                p1, p2, _capsuleRadius, dir, out RaycastHit obstacleHit, maxDistance,
                _obstacleMask, QueryTriggerInteraction.Ignore
            ))
            {
                travelDistance = Mathf.Max(0f, obstacleHit.distance - _safetyMargin);

                // 首次觸碰障礙物的世界座標畫紅球，驗證為何在此截斷
                RuntimeDebugDraw.DrawWireSphere(
                    obstacleHit.point, _capsuleRadius * 0.8f, new Color(1f, 0.15f, 0.15f, 1f), 0.6f
                );
            }

            // 防穿牆和防卡柱子 水平落點
            Vector3 candidatePos = currentGroundPos + dir * travelDistance;

            // 斜坡與高低差貼地修正
            // 從候選點頭頂偏上位置往下打 5m 射線貼合真實地面 Y 高度（略過 Trigger 碰撞器）
            Vector3 rayOrigin = candidatePos + Vector3.up * 1.5f;
            if(Physics.Raycast(
                rayOrigin, Vector3.down, out RaycastHit groundHit, 5.0f,
                _groundMask, QueryTriggerInteraction.Ignore
            ))
            {
                candidatePos.y = groundHit.point.y;
            }

            // 標示通過全部三步驟檢核後的最終安全站立位置
            RuntimeDebugDraw.DrawLine(
                currentGroundPos + Vector3.up * 0.9f,
                candidatePos + Vector3.up * 0.9f,
                new Color(1f, 0.2f, 0.95f, 1f),
                0.6f
            );

            // 標示通過全部三步驟檢核後的最終安全站立位置
            RuntimeDebugDraw.DrawWireSphere(
                candidatePos + Vector3.up * _capsuleRadius, _capsuleRadius, new Color(0.15f, 1f, 0.25f, 1f), 0.6f
            );

            return candidatePos;
        }

        /// <summary>
        /// 決定本次出招要吸附的目標
        /// </summary>
        private ICombatTarget ResolveWarpTarget(
            SkillConfig skill,
            Vector3 casterGroundPos,
            ILockableTarget lockedTarget,
            IReadOnlyList<ICombatTarget> combatTargets
        )
        {
            // 1. 中鍵鎖定目標 是否是戰鬥目標 是否存活
            if(lockedTarget is ICombatTarget lockCombat && lockCombat.IsAlive)
            {
                Vector3 diff = lockCombat.GroundPosition- casterGroundPos;
                diff.y = 0f;
                // 計算硬鎖定允許轉向的距離上限 更寬鬆的距離即啟動轉向對齊
                float maxEngageDist = Mathf.Max(skill.maxWarpDistance * 1.5f, 6f);
                if(diff.sqrMagnitude <= maxEngageDist * maxEngageDist)
                {
                    return lockCombat;
                }
            }

            // 2. 未開啟吸附或無候選目標直接結束
            if(!skill.useMotionWarping || combatTargets == null || combatTargets.Count == 0)
            {
                return null;
            }

            // 3. 找到可以攻擊的最近目標
            float maxSearchSqr = skill.maxWarpDistance * skill.maxWarpDistance;
            ICombatTarget nerest = null;
            float maxSqr = maxSearchSqr;

            for(int i = 0; i<combatTargets.Count; i++)
            {
                ICombatTarget candidate = combatTargets[i];
                if(candidate == null || !candidate.IsAlive) continue;

                Vector3 diff = candidate.GroundPosition - casterGroundPos;
                diff.y = 0f;
                float sqr = diff.sqrMagnitude;

                if(sqr < maxSqr)
                {
                    maxSqr = sqr;
                    nerest = candidate;
                }
            }
            return nerest;
        }

        /// <summary>
        /// 由角色腳底世界座標推算 Physics.CapsuleCast 所需的底部球心（bottomCenter）與頂部球心（topCenter）。
        /// 底部球心刻意抬高 0.05m 避免掃描起點與微幅不平的地板相交誤判撞牆。
        /// </summary>
        private void GetCapsulePoints(Vector3 groundPos, out Vector3 bottomCenter, out Vector3 topCenter)
        {
            float bottomY = _capsuleRadius + 0.05f;
            float topY = Mathf.Max(bottomY + 0.1f, _capsuleHeight - _capsuleRadius);
            bottomCenter = groundPos + new Vector3(0f, bottomY, 0f);
            topCenter = groundPos + new Vector3(0f, topY, 0f);
        }
    }
}