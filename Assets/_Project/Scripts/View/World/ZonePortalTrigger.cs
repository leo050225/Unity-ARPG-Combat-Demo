using Project.Core.Events;
using UnityEngine;

namespace Project.View.World
{
    /// <summary>
    /// GameWorldScene 內 Lobby 與 Battle 雙區傳送門：
    /// 進入 Trigger 後執行黑屏淡入淡出，並呼叫 PlayerViewController.TeleportTo + SetZone。
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class ZonePortalTrigger : MonoBehaviour
    {
        [Header("傳送目標")]
        [SerializeField] private WorldZoneType targetZone = WorldZoneType.Battle;
        [SerializeField] private Transform destinationPoint;

        [SerializeField] private CanvasGroup fadCanvasGroup;
        [SerializeField] private float fadeDuration = 0.25f;
    }
}