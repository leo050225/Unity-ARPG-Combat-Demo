using Project.Simulation.Combat;
using Project.View.Player;
using UnityEditor.Experimental.GraphView;
using UnityEngine;

namespace Project.View.Combat
{
    public sealed class DummyLockTarget : MonoBehaviour, ICombatTarget
    {
        [SerializeField] private int entityId = 1001;
        [SerializeField] private float lockPointHeight = 1.2f;
        [SerializeField] private float bodyRadius = 0.5f;
        [SerializeField] private float bodyHeight = 1.8f;
        [SerializeField] private PlayerViewController playerViewController;

        public int EntityId => entityId != 0 ? entityId : 0;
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
            playerViewController?.RegisterLockCandidate(this);
        }

        private void OnDisable()
        {
            playerViewController?.UnregisterLockCandidate(this);
        }

        public void ApplyHit(in HitPayload payload)
        {
            Debug.Log($"[Dummy:{EntityId}] 命中！AttackId={payload.AttackInstanceId}, DMG={payload.Damage:F1}, Daze={payload.DazeValue:F1}, Heavy={payload.IsHeavyAttack}");
        }
    }
}