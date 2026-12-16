using Project.Simulation.Combat;
using Project.View.Player;
using UnityEngine;

namespace Project.View.Combat
{
    public sealed class DummyLockTarget : MonoBehaviour, ILockableTarget
    {
        [Header("實體編號（不可為0，0代表解除鎖定）")]
        [SerializeField] private int entityId = 1001;

        [Header("胸口鎖定掛點")] 
        [SerializeField] private Transform lockPoint;

        [Header("未指定啟動自動搜尋場上PlayerViewController")]
        [SerializeField] private PlayerViewController playerViewController;

        public int EntityId => entityId != 0 ? entityId : 9999;
        public bool IsAlive => gameObject.activeInHierarchy;

        public Vector3 LockPointPosition => lockPoint != null ? lockPoint.position : transform.position + Vector3.up * 1.3f;

        private void OnEnable()
        {
            if (playerViewController == null)
            {
                playerViewController = FindFirstObjectByType<PlayerViewController>();
            }

            playerViewController?.RegisterLockCandidate(this);
        }

        private void OnDisable()
        {
            playerViewController?.UnregisterLockCandidate(this);
        }
    }
}