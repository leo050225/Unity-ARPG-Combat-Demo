using Project.Core.Events;
using UnityEngine;

namespace Project.Core.FrameRate
{
    /// <summary>
    /// 支援的目標幀率檔位
    /// 正整數代表鎖定上限，-1 代表不限幀率
    /// </summary>
    public enum FrameRateMode
    {
        Fps30 = 30,
        Fps60 = 60,
        Unlimited = -1,
    }
    
    /// <summary>
    ///【跨層事件】
    /// 當目標幀率檔位或 VSync 開關發生變更時廣播
    /// 不需每幀輪詢就能即時刷新顯示狀態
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
    /// 畫面幀率與垂直同步（VSync）控制器
    /// </summary>
    public sealed class FrameRateController
    {
        // 本機儲存鍵名
        private const string PreKeyMode = "Settings_FrameRateMode";
        private const string PreKeyVSync = "Settings_VSyncEnable";

        // 靜態存取
        public static FrameRateController Active{get; private set;}
        public static void SetActiveInstance(FrameRateController instance) => Active = instance;

        // 當前幀數檔位 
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
            CurrentMode = savedMode switch
            {
                (int)FrameRateMode.Fps30 => FrameRateMode.Fps30,
                (int)FrameRateMode.Unlimited => FrameRateMode.Unlimited,
                _ => FrameRateMode.Fps60
            };

            // 初始化
            // saveToPrefs: false 避免剛開機讀檔又重複寫入磁碟
            if(savedVSync)
            {
                SetVSync(enabled: true, saveToPrefs: false);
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
        }

        /// <summary>
        /// 將目前的幀率檔位與 VSync 開關寫入本機設定並強制落盤
        /// </summary>
        private void SavePreferences()
        {
            PlayerPrefs.SetInt(PreKeyMode, (int)CurrentMode);
            PlayerPrefs.SetInt(PreKeyVSync, IsVSyncEnabled ? 1 : 0);
            PlayerPrefs.Save();
        }
    }
}