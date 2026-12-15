using System;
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
        // 黑屏淡入或淡出各自花費的秒數
        [SerializeField] private float fadeDuration = 0.25f;

        // 靜態全域防重入鎖：所有傳送門共用，防止玩家剛落地又瞬間觸發另一端傳送門
        private static bool _isTeleporting;
        // 實例旗標：記錄「是不是由目前這顆傳送門」持有 _isTeleporting 鎖
        private bool _ownsLock;

        void OnTriggerEnter(Collider other)
        {
            // 若目前正在傳送中，或尚未設定落點
            if(_isTeleporting || destinationPoint == null) return;

            // 零 GC 檢查進入觸發器的物件是否掛有 PlayerViewController（確認是玩家）
            if(other.TryGetComponent(out PlayerViewController player))
            {
                // 啟動傳送流程協程（黑屏淡入 -> 瞬移切區 -> 黑屏淡出）
                StartCoroutine(TeleportRoutine(player));
            }
        }

        private void OnDisable()
        {
            // 檢查這顆傳送門是否正持有靜態鎖（避免協程中途被強制中斷導致死鎖）
            if(_ownsLock)
            {
                _isTeleporting = false;
                _ownsLock = false;
            }
        }

        // 協程方法：依序執行完整的雙區傳送與黑屏轉場流程
        private IEnumerator TeleportRoutine(PlayerViewController player)
        {
            // 上鎖全域傳送狀態，阻止傳送期間重複觸發
            _isTeleporting = true;
            // 標記目前由本傳送門持有該鎖
            _ownsLock = true;

            // 步驟 1（黑屏淡入）：執行並等待黑幕透明度從 0（全透明）淡入至 1（全黑）
            yield return FadeCanvas(0f, 1f);

            // 步驟 2（瞬移）：呼叫玩家瞬移至落點位置與朝向
            player.TeleportTo(destinationPoint.position, destinationPoint.rotation);
            player.SetZone(targetZone);

            // 暫停協程等待下一個渲染幀，確保 CharacterController 與視覺插值快照已同步至新座標
            yield return null;

            // 步驟 3（黑屏淡出）：執行並等待黑幕透明度從 1（全黑）淡出回 0（全透明）
            yield return FadeCanvas(1f, 0f);
            
            // 傳送流程全部結束，解開全域傳送鎖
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
            // 迴圈結束後強制將透明度精準釘死在目標值，避免浮點誤差殘留
            fadeCanvasGroup.alpha = to;
        }
    }
}