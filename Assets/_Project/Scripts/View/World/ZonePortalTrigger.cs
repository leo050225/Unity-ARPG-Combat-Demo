using System.Collections;
using Project.Core.Events;
using Project.View.Player;
using UnityEngine;

namespace Project.View.World
{
    /// <summary>
    /// GameWorldScene 內 Lobby 與 Battle 雙區傳送門：
    /// 進入 Trigger 後執行黑屏淡入淡出，並呼叫 PlayerViewController.TeleportTo + SetZone。
    /// </summary>
    public class ZonePortalTrigger : MonoBehaviour
    {
        [Header("傳送目標")]
        [SerializeField] private WorldZoneType targetZone = WorldZoneType.Battle;
        [SerializeField] private Transform destinationPoint;

        [Header("黑屏轉場（CanvasGroup）")]
        [SerializeField] private CanvasGroup fadeCanvasGroup;
        [SerializeField] private float fadeDuration = 0.25f; // 黑屏淡入或淡出各自花費的秒數

        // 防重入鎖 防止玩家剛落地又瞬間觸發傳送門
        private static bool _isTeleporting;

        // 是否為目前傳送門持有鎖
        private bool _ownsLock;

        void OnTriggerEnter(Collider other)
        {
            // 若目前正在傳送中，或尚未設定落點
            if(_isTeleporting || destinationPoint == null) return;

            // 零 GC 檢查進入觸發器的物件是否掛有 PlayerViewController（確認是玩家）
            if(other.TryGetComponent(out PlayerViewController player)
                && player.Simulation != null
                && player.Simulation.CurrentPresence == CharacterPresenceState.OnField_Controlled)
            {
                // 啟動傳送流程協程（黑屏淡入 -> 瞬移切區 -> 黑屏淡出）
                StartCoroutine(TeleportRoutine(player));
            }
        }

        private void OnDisable()
        {
            if(_ownsLock)
            {
                _isTeleporting = false;
                _ownsLock = false;
            }
        }

        // 協程方法：依序執行完整的雙區傳送與黑屏轉場流程
        private IEnumerator TeleportRoutine(PlayerViewController player)
        {
            // 1. 上鎖
            _isTeleporting = true;
            _ownsLock = true;

            // 2. 黑屏淡入
            yield return FadeCanvas(0f, 1f);

            // 3. 角色轉移
            PlayerViewController target = player.ActiveUnit;
            target.TeleportTo(destinationPoint.position, destinationPoint.rotation);
            target.SetZone(targetZone);

            // 等待一個渲染幀：確保 LateUpdate 完成 VisualRoot 硬切定位與第三人稱攝影機跟隨對齊後才掀開黑幕
            yield return null;

            // 4. 黑屏淡出
            yield return FadeCanvas(1f, 0f);
            
            // 解鎖
            _isTeleporting = false;
            _ownsLock = false;
        }

        // 協程輔助方法：負責在指定秒數內平滑插值 CanvasGroup 的透明度
        private IEnumerator FadeCanvas(float from, float to)
        {
            if(fadeCanvasGroup == null) yield break;

            float elapsed = 0f;
            while(elapsed < fadeDuration)
            {
                elapsed += Time.unscaledDeltaTime;
                // 依進度比例（鉗制於 0~1）線性插值計算並寫入黑幕透明度
                fadeCanvasGroup.alpha = Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / fadeDuration));
                // 讓出執行權等待下一幀再繼續更新透明度
                yield return null;
            }
            
            // 最後避免誤差
            fadeCanvasGroup.alpha = to;
        }
    }
}