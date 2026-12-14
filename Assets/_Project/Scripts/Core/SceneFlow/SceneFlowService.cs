using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Project.Core.SceneFlow
{
    /// <summary>
    /// 供 View 層呼叫切場的靜態服務橋接，避免 Project.View 反向引用 Project.Bootstrap。
    /// </summary>
    public static class SceneFlowService
    {
        private static Func<int, Action<float>, Task> _loadSceneHandler;

        // 註冊切場處理器
        public static void Register(Func<int, Action<float>, Task> handler)  => _loadSceneHandler = handler;
        // 註銷切場處理器
        public static void Unregister() => _loadSceneHandler = null;

        // 對外公開的非同步切場入口（給 View 層如 SceneTransitionController 呼叫）；
        // buildIndex 為目標場景編號，onProgress 預設為 null 代表「不想接進度條時可不傳」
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