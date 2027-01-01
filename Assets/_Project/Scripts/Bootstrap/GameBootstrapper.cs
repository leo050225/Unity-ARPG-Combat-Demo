using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Core.Events;
using Project.Core.FrameRate;
using Project.Core.Pool;
using Project.Core.Resources;
using Project.Core.SceneFlow;
using Project.Simulation;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Project.Bootstrap
{
    /// <summary>
    /// 專案唯一啟動與模組組裝入口
    /// </summary>
    [DefaultExecutionOrder(-10)]
    public class GameBootstrapper : MonoBehaviour
    {
        // 場景編號
        public const int HomeSceneIndex = 1;
        public const int GameWorldSceneIndex = 2;

        public static GameBootstrapper Instance {get; private set;}

        // 常駐子系統
        public FrameRateController FrameRateCtl {get; private set;}
        public IResourceMgr ResourceMgr {get; private set;}
        public ObjectPoolMgr ObjectPoolMgr {get; private set;}
        public GameSimulation Simulation {get; private set;}

        // 加載主控
        private CancellationTokenSource _sceneCts;

        // 加載傳呼機
        public CancellationToken CurrentSceneToken => _sceneCts?.Token ?? CancellationToken.None;

        // 切場重入鎖：防止玩家連點按鈕或雙重觸發傳送門導致同時跑兩次切場流程
        private bool _isTransitioning;

        private void Awake()
        {
            if(Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;

            DontDestroyOnLoad(this);

            // 依嚴格相依順序裝配常駐基礎系統
            InitializeCoreSystems();
        }

        /// <summary>
        /// BootScene 專職基建初始化（無攝影機、無 UI）
        /// 就緒後立即透過標準清場換場流程進入 HomeScene
        /// </summary>
        private async void Start()
        {
            await LoadSceneWithCleanupAsync(HomeSceneIndex);
        }

        /// <summary>
        /// 將時間傳入 固定步長模擬引擎
        /// </summary>
        private void Update()
        {
            Simulation?.Step(Time.unscaledDeltaTime);
        }

        /// <summary>
        /// 依嚴格相依順序初始化 Phase 0 所有核心常駐系統。
        /// </summary>
        private void InitializeCoreSystems()
        {
            // 允許離開視窗繼續執行
            Application.runInBackground = true;

            // 1. 初始化多幀率上限與 VSync 控制器並註冊靜態入口
            FrameRateCtl = new FrameRateController();
            FrameRateCtl.Initialize();
            FrameRateController.SetActiveInstance(FrameRateCtl);

            // 2. 初始化 Addressables 引用計數資源管理器
            ResourceMgr = new ResourceMgr();

            // 3. 建立物件池回收根節點並掛在本常駐物件底下
            var poolRootGo = new GameObject("[ObjectPoolRoot]");
            poolRootGo.transform.SetParent(transform, false);
            
            // 4. 以建構子依賴注入方式建立物件池
            ObjectPoolMgr = new ObjectPoolMgr(ResourceMgr, poolRootGo.transform);
            ObjectPoolMgr.SetActiveInstance(ObjectPoolMgr);

            // 5. 初始化 模擬核心
            Simulation = new GameSimulation
            {
                IsPaused = false,
            };
            GameSimulation.SetActiveInstance(Simulation);

            // 6. 建立初始場景的生命週期取消權杖來源
            _sceneCts = new CancellationTokenSource();

            // 7. 依賴反轉關鍵：將換場方法註冊進 Core 層的 SceneFlowService
            SceneFlowService.Register(LoadSceneWithCleanupAsync);
        }

        /// <summary>
        /// 執行標準「切場四步清場協定」並以非同步方式載入目標場景
        /// 暫停模擬與取消舊非同步任務 → 清空 EventBus → 清空物件池 → 釋放 Addressables 場景資產 →
        /// 重置 Simulation → 非同步載入新場景 → 卸載殘餘未用資產 → 依目標場景決定是否恢復模擬推進。
        /// </summary>
        public async Task LoadSceneWithCleanupAsync(int targetSceneBuildIndex, Action<float> onProgress = null)
        {   
            // 是否已經開始切換
            if(_isTransitioning) return;
            // 開始切場景
            _isTransitioning = true;

            try
            {
                // 前置 暫停邏輯模擬
                Simulation.IsPaused = true;

                // 取消舊場景所有非同步載入（如特效預熱），並換發新場景權杖
                _sceneCts?.Cancel();
                _sceneCts?.Dispose();
                _sceneCts = new CancellationTokenSource();

                // 1. 清空全域 EventBus，徹底切斷即將銷毀的舊場景 UI／角色委派訂閱
                EventBus.ClearAll();

                // 2. 清空物件池內所有實例，將對應 Prefab 模板的引用計數正確歸還給 ResourceMgr
                ObjectPoolMgr.ClearAll();

                // 3. 釋放場景級 Addressables 資產並執行殘留引用計數審計
                ResourceMgr.ReleaseSceneAssets();

                // 4. 重置 模擬核心
                Simulation.Reset();
                Simulation.IsPaused = true;

                // 異步加載新場景 
                AsyncOperation loadOp = SceneManager.LoadSceneAsync(targetSceneBuildIndex, LoadSceneMode.Single);
                while(loadOp != null && !loadOp.isDone)
                {
                    onProgress?.Invoke(Mathf.Clamp01(loadOp.progress / 0.9f));
                    await Task.Yield();// 丟給下一幀
                }

                // 回收舊場景殘留的底層原生資產
                AsyncOperation unloadOp = Resources.UnloadUnusedAssets();
                while(unloadOp != null && !unloadOp.isDone)
                {
                    await Task.Yield();
                }

                if(this == null) return;
                Simulation.IsPaused = targetSceneBuildIndex != GameWorldSceneIndex;

                onProgress?.Invoke(1f);
            }
            finally
            {
                _isTransitioning = false;
            }
        }

        /// <summary>
        /// 程式關閉或 Unity Editor 結束 Play Mode 時的統一退場清理
        /// </summary>
         private void OnApplicationQuit()
        {
            // 1. 中止所有進行中的非同步載入與背景任務並釋放 CancellationTokenSource
            _sceneCts?.Cancel();
            _sceneCts?.Dispose();
            _sceneCts = null;

            // 2. 清空各模組靜態服務定位點與切場委派
            GameSimulation.SetActiveInstance(null);
            Instance = null;
            SceneFlowService.Unregister();
            
            // 3. 依序清除事件訂閱、物件池實例、Addressables 場景句柄與幀率控制器參考
            EventBus.ClearAll();
            ObjectPoolMgr?.ClearAll();
            ObjectPoolMgr.SetActiveInstance(null);
            ResourceMgr?.ReleaseSceneAssets();
            FrameRateController.SetActiveInstance(null);
        }
    }
}