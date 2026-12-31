using Project.Simulation.Combat;
using Project.View.Player;
using UnityEngine;

namespace Project.View.Combat
{
    /// <summary>
    /// 測試靶的表現層實作
    /// </summary>
    public sealed class DummyLockTarget : MonoBehaviour, ICombatTarget
    {
        [SerializeField] private int entityId = 1001;
        [SerializeField] private float lockPointHeight = 1f;
        [SerializeField] private float bodyRadius = 0.5f;
        [SerializeField] private float bodyHeight = 1.8f;
        [SerializeField] private PlayerViewController playerViewController; // 通過最一開始在場的角色

        [Header("攻擊輸出日誌")]
        [SerializeField] private bool HitLog = false;

        public int EntityId => entityId;
        public bool IsAlive => gameObject.activeInHierarchy;
        public Vector3 LockPointPosition => transform.position + new Vector3(0f, lockPointHeight, 0f);
        public Vector3 GroundPosition => transform.position; 
        public float BodyRadius => bodyRadius;
        public float BodyHeight => bodyHeight;
        public bool IsInvincible => false;

        private void OnEnable()
        {
            if(playerViewController == null)
            {
                playerViewController = FindAnyObjectByType<PlayerViewController>();
            }
            playerViewController?.RegisterLockCandidate(this);  // 將自身目標註冊給小隊管理登記為敵方
        }

        /// <summary>
        /// 註銷敵人清單中的自己
        /// </summary>
        private void OnDisable()
        {
            playerViewController?.UnregisterLockCandidate(this);
        }

        /// <summary>
        /// 驗證Hit
        /// </summary>
        public void ApplyHit(in HitPayload payload)
        {
            if (!HitLog) return;
            
            Debug.Log($"[Dummy:{EntityId}] 命中！AttackId={payload.AttackInstanceId}, DMG={payload.Damage:F1}, Daze={payload.DazeValue:F1}, Heavy={payload.IsHeavyAttack}");
        }
    }
}