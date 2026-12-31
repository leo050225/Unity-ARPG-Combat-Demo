using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Project.Core.SceneFlow
{
    /// <summary>
    /// 跨層場景切換靜態橋接服務
    /// 供 View 層呼叫切場的靜態服務橋接，避免 Project.View 反向引用 Project.Bootstrap。
    /// </summary>
    public static class SceneFlowService
    {
        // 實際負責執行非同步切場的委派回調
        // - 參數 1 (int)           ：目標場景的 Build Settings 索引（例如 1 = HomeScene, 2 = GameWorldScene）
        // - 參數 2 (Action<float>) ：選填的載入進度回報回調（傳入 0.0f ~ 1.0f 給 Loading 進度條 UI）
        // - 回傳值 (Task)          ：供呼叫端以 async / await 等待切場與清場流程完成
        private static Func<int, Action<float>, Task> _loadSceneHandler;

        // 註冊切場處理器
        public static void Register(Func<int, Action<float>, Task> handler)  => _loadSceneHandler = handler;
        
        // 註銷切場處理器
        public static void Unregister() => _loadSceneHandler = null;

        // 【對外唯一切場入口】請求非同步切換至指定場景
        public static Task LoadSceneAsync(int buildIndex, Action<float> onProgress = null)
        {
            if(_loadSceneHandler == null)
            {
                Debug.LogError("[SceneFlowService] 尚未註冊切場處理器，請確認是從 BootScene 啟動遊戲！");
                return Task.CompletedTask;
            }

            return _loadSceneHandler.Invoke(buildIndex, onProgress);
        }
    }
}