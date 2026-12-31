using Project.Core.Debugging;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 實戰無縫切人 安全入場落點解算器
    /// </summary>
    public sealed class QuickSwapSolver
    {
        // 膠囊尺寸
        private readonly float _capsuleRadius;
        private readonly float _capsuleHeight;

        // 入場位置偏移量
        private readonly float _backOffset;
        private readonly float _sideOffset;

        // 遇到牆體/掩體 安全距離
        private readonly float _safetyMargin;

        private LayerMask _obstacleMask;
        private LayerMask _groundMask;

        public QuickSwapSolver(
            float capsuleRadius = 0.4f,
            float capsuleHeight = 1.8f,
            float backOffset = 1.4f,
            float sideOffset = 1.1f,
            float safetyMargin = 0.15f

        )
        {
            _capsuleRadius = capsuleRadius;
            _capsuleHeight = capsuleHeight;
            _backOffset = backOffset;
            _sideOffset = sideOffset;
            _safetyMargin = safetyMargin;

            _obstacleMask = LayerMask.GetMask("Obstacle");
            _groundMask = LayerMask.GetMask("Ground");
        }

        /// <summary>
        /// 設定遮罩
        /// </summary>
        public void SetCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            if(obstacleMask.value != 0) _obstacleMask = obstacleMask;
            if(groundMask.value != 0) _groundMask = groundMask;
        }

        /// <summary>
        /// 依據舊主控角色的腳底錨點與面向，計算新角色的防卡牆、防重疊且貼地的安全登場世界座標
        /// </summary>
        public Vector3 SolveSafeEntryPosition(Vector3 anchorPos, Vector3 forwardXZ)
        {
            forwardXZ.y = 0f;
            Vector3 fwd = forwardXZ.sqrMagnitude > 0.0001f ? forwardXZ.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd);

            // 兩個候選位置
            Vector3 primaryOffser = (-fwd * _backOffset) + (right * _sideOffset);
            Vector3 secondaryOffser = (-fwd * _backOffset) - (right * _sideOffset);

            Vector3 chosePos;
            if(TryProbeOffset(anchorPos, primaryOffser, out Vector3 primarySafe, out bool primaryBlocked))
            {
                chosePos = primarySafe;
            }
            else if(TryProbeOffset(anchorPos, secondaryOffser, out Vector3 secondarySafe, out _))
            {
                chosePos = secondarySafe;
            }
            else
            {
                // 兩個被選地點都有障礙物
                // 選擇退的較遠的 以免穿模
                float primarySqr = (primarySafe - anchorPos).sqrMagnitude;
                float secondarySqr = (secondarySafe - anchorPos).sqrMagnitude;
                chosePos = primarySqr >= secondarySqr ? primarySafe : secondarySafe;
            }

            // 向下貼齊 防範斜波
            Vector3 rayOrigin = chosePos + Vector3.up * 1.5f;
            if(Physics.Raycast(
                rayOrigin, Vector3.down, out RaycastHit groundHit, 5.0f,
                _groundMask, QueryTriggerInteraction.Ignore
            ))
            {
                chosePos.y = groundHit.point.y;
            }

            // 可視化
            RuntimeDebugDraw.DrawLine(
                anchorPos + Vector3.up * 0.9f,
                chosePos + Vector3.up * 0.9f,
                new Color(0.1f, 0.95f, 1f, 1f),
                0.7f
            );

            RuntimeDebugDraw.DrawWireSphere(
                chosePos + Vector3.up * _capsuleRadius,
                _capsuleRadius,
                primaryBlocked ? new Color(1f, 0.85f, 0.1f, 1f) : new Color(0.15f, 1f, 0.35f, 1f),
                0.7f
            );

            return chosePos;
        }

        /// <summary>
        /// 從舊角位置沿指定水平偏移向量投射角色等寬膠囊（CapsuleCast），檢核路徑是否會撞上障礙物。
        /// </summary>
        private bool TryProbeOffset(
            Vector3 origin,
            Vector3 offsetXZ,
            out Vector3 safePos,
            out bool wasBlocked
        )
        {
            float dist = offsetXZ.magnitude;
            // 偏移太短
            if(dist < 0.001f)
            {
                safePos = origin;
                wasBlocked = false;
                return true;
            }

            // 膠囊探測
            Vector3 dir = offsetXZ / dist;
            float bottomY = _capsuleRadius + 0.05f;
            float topY = Mathf.Max(bottomY + 0.1f, _capsuleHeight - _capsuleRadius);
            Vector3 p1 = origin + new Vector3(0f, bottomY, 0f);
            Vector3 p2 = origin + new Vector3(0, topY, 0);

            if(Physics.CapsuleCast(
                p1, p2, _capsuleRadius, dir, out RaycastHit hit , dist,
                _obstacleMask, QueryTriggerInteraction.Ignore
            ))
            {
                // 撞到
                wasBlocked = true;
                float safeDist = Mathf.Max(0f, hit.distance - _safetyMargin);
                safePos = origin + dir * safeDist;

                // 可視化
                RuntimeDebugDraw.DrawWireSphere(
                    hit.point, _capsuleRadius * 0.65f, new Color(1f, 0.2f, 0.2f, 1f), 0.7f
                );

                return false;
            }

            // 沒有撞到東西
            wasBlocked = false;
            safePos = origin + offsetXZ;
            return true;
        }
    }
}