using Project.Core.Events;
using UnityEngine;

namespace Project.Core.FrameRate
{
    public enum FrameRateMode
    {
        Fps30 = 30,
        Fps60 = 60,
        Unlimited = -1,
    }
    
    /// <summary>
    /// 幀率或 VSync 設定變更時廣播的 0 GC 唯讀結構體事件。
    /// 供後續的 F1 效能面板與 ESC 設定選單訂閱，實現資料與 UI 自動同步。
    /// </summary>
    public readonly struct FrameRateChangeEvent
    {
        public readonly FrameRateMode frameRateMode;
        public readonly bool IsVSyncEnabled;

        public FrameRateChangeEvent(FrameRateMode mode, bool isVSync)
        {
            frameRateMode = mode;
            IsVSyncEnabled = isVSync;
        }
    }

    /// <summary>
    /// 負責管理「30 / 60 / 無限制」三檔幀率上限與垂直同步（VSync）的互斥控制，
    /// 並透過 PlayerPrefs 將玩家偏好持久化至本機。
    /// </summary>
    public sealed class FrameRateController
    {
        private const string PreKeyMode = "Settings_FrameRateMode";
        private const string PreKeyVSync = "Settings_VSyncEnable";

        public static FrameRateController Active{get; private set;}
        public static void SetActiveInstance(FrameRateController instance) => Active = instance;

        // 當前幀數
        public FrameRateMode CurrentMode {get; private set;} = FrameRateMode.Unlimited;

        // 是否開啟垂直同步
        public bool IsVSyncEnabled {get; private set;}

        /// <summary>
        /// 啟動呼叫
        /// </summary>
        public void Initialize()
        {
            // 若玩家首次啟動尚未存過設定，預設為 60 FPS 且關閉 VSync
            int savedMode = PlayerPrefs.GetInt(PreKeyMode, (int)FrameRateMode.Fps60);
            bool savedVSync = PlayerPrefs.GetInt(PreKeyVSync, 0) == 1;

            // 防禦性轉換：若外部篡改或存檔異常，一律安全回退至 Fps60
            // CurrentMode = savedMode switch
            // {
            //     (int)FrameRateMode.Fps30 => FrameRateMode.Fps30,
            //     (int)FrameRateMode.Unlimited => FrameRateMode.Unlimited,
            //     _ => FrameRateMode.Fps60
            // };

            // 初始化還原時不需要再寫回磁碟（saveToPrefs: false
            if(savedVSync)
            {
                SetVSync(true, saveToPrefs: false);
            }
            else
            {
                SetFrameRateMode(CurrentMode, saveToPrefs: false);
            }
        }

        /// <summary>
        /// 切換目標幀率檔位（30 / 60 / 無限制）。
        /// 呼叫此方法會自動關閉 VSync，確保目標幀率真正生效
        /// </summary>
        public void SetFrameRateMode(FrameRateMode mode, bool saveToPrefs = true)
        {
            CurrentMode = mode;
            IsVSyncEnabled = false;

            // 關閉垂直同步
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = (int)mode;

            if(saveToPrefs)
            {
                SavePreferences();
            }

            EventBus.Publish(new FrameRateChangeEvent(CurrentMode, IsVSyncEnabled));
        }

        /// <summary>
        /// 開啟或關閉垂直同步（VSync）。
        /// 開啟時畫面幀率將鎖定在顯示器刷新率；關閉時自動恢復到先前選定的 CurrentMode。
        /// </summary>
        public void SetVSync(bool enabled, bool saveToPrefs = true)
        {
            IsVSyncEnabled = enabled;

            if(enabled)
            {
                // 開啟垂直同步
                QualitySettings.vSyncCount = 1;
                // 關閉targetFrameRate干擾
                Application.targetFrameRate = -1;
            }
            else
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = (int)CurrentMode;
            }

            if(saveToPrefs)
            {
                SavePreferences();
            }

            EventBus.Publish(new FrameRateChangeEvent(CurrentMode, IsVSyncEnabled));
            Debug.Log($"[FrameRateController] VSync={(enabled ? "ON" : "OFF")}, Mode={CurrentMode}");
        }

        /// <summary>
        /// 將目前設定寫入本機並立刻刷新磁碟
        /// </summary>
        private void SavePreferences()
        {
            PlayerPrefs.SetInt(PreKeyMode, (int)CurrentMode);
            PlayerPrefs.SetInt(PreKeyVSync, IsVSyncEnabled ? 1 : 0);
            PlayerPrefs.Save();
        }
    }
}