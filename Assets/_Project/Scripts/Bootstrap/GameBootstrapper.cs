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

        // 子系統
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

            // 相依
            InitializeCoreSystems();
        }

        private async void Start()
        {
            // BootScene 只做純粹的基建初始化（無攝影機、無 UI），
            // 初始化完畢後自動透過標準清場流程進入 HomeScene（Index 1）。
            await LoadSceneWithCleanupAsync(HomeSceneIndex);
        }

        private void Update()
        {
            // 餵入未經縮放的真實幀間隔時間（Time.unscaledDeltaTime）驅動 60Hz 模擬核心。
            // 後續的「時空斷裂慢動作」與「局部卡肉」均在 Simulation 內部透過多時鐘係數處理，
            // 絕不修改全域 Time.timeScale，避免連帶拖慢 UI 動畫或輸入採樣。
            Simulation?.Step(Time.unscaledDeltaTime);
        }

        private void OnApplicationQuit()
        {
            // 程式結束或 Unity Editor 退出 Play Mode 時的清理動作：
            // 1. 取消所有進行中的非同步載入與背景任務（第 4 週也會於此處關閉原生 TCP Socket 防卡死 Editor）
            _sceneCts?.Cancel();
            _sceneCts?.Dispose();
            _sceneCts = null;

            // [新增] 退出 Play Mode 時清空靜態活躍模擬實例，防止關閉 Domain Reload 時殘留舊引用
            GameSimulation.SetActiveInstance(null);
            
            SceneFlowService.Unregister();

            EventBus.ClearAll();
            ObjectPoolMgr?.ClearAll();
            ObjectPoolMgr.SetActiveInstance(null);
            ResourceMgr.ReleaseSceneAssets();
            FrameRateController.SetActiveInstance(null);
        }

        /// <summary>
        /// 依嚴格相依順序初始化 Phase 0 所有核心常駐系統。
        /// </summary>
        private void InitializeCoreSystems()
        {
            // 允許離開視窗繼續執行
            Application.runInBackground = true;

            // 初始化多幀控制器
            FrameRateCtl = new FrameRateController();
            FrameRateCtl.Initialize();
            FrameRateController.SetActiveInstance(FrameRateCtl);

            // 初始化 Addressables 引用計數資源管理器
            ResourceMgr = new ResourceMgr();

            // 收容跟節點初始化
            var poolRootGo = new GameObject("[ObjectPoolRoot]");
            poolRootGo.transform.SetParent(transform, false);
            
            // 物件池初始化
            ObjectPoolMgr = new ObjectPoolMgr(ResourceMgr, poolRootGo.transform);
            ObjectPoolMgr.SetActiveInstance(ObjectPoolMgr);

            // 初始化 模擬核心
            Simulation = new GameSimulation
            {
                IsPaused = false,
            };

            // [新增] 將建立好的模擬核心註冊到 GameSimulation.Active，供 View 層合法存取
            GameSimulation.SetActiveInstance(Simulation);

            // 建立首個場景的生命週期取消權杖來源
            _sceneCts = new CancellationTokenSource();

            SceneFlowService.Register(LoadSceneWithCleanupAsync);
        }

        /// <summary>
        /// 執行標準「切場四步清場協定」並以非同步方式載入目標場景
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

                // 馬上回收舊的 停止資源加載 並銷毀
                // 並重新發新的
                _sceneCts?.Cancel();
                _sceneCts?.Dispose();
                _sceneCts = new CancellationTokenSource();

                // 清空事件總管 切斷所有即將被銷毀的場景 UI / 角色對靜態事件頻道的委派訂閱
                EventBus.ClearAll();

                // 清空物件池 歸還 Prefab 模板的引用計數
                ObjectPoolMgr.ClearAll();

                // 釋放場景資產與審計殘留引用
                ResourceMgr.ReleaseSceneAssets();

                // 清空上一場景向模擬核心註冊的邏輯子系統
                Simulation.Reset();
                Simulation.IsPaused = true;

                // 異步加載場景 
                // 此階段會銷毀舊場景所有非跨場景物件
                AsyncOperation loadOp = SceneManager.LoadSceneAsync(targetSceneBuildIndex, LoadSceneMode.Single);
                // 載入未完成 把控制權還給主線程 執行完剩下邏輯 下一幀繼續執行
                while(loadOp != null && !loadOp.isDone)
                {
                    onProgress?.Invoke(Mathf.Clamp01(loadOp.progress / 0.9f));
                    await Task.Yield();
                }

                // 異步卸載引擎底層未使用資產
                AsyncOperation unloadOp = Resources.UnloadUnusedAssets();
                // 載入未完成 把控制權還給主線程 執行完剩下邏輯 下一幀繼續執行
                while(unloadOp != null && !unloadOp.isDone)
                {
                    await Task.Yield();
                }

                Simulation.IsPaused = targetSceneBuildIndex != GameWorldSceneIndex;

                onProgress?.Invoke(1f);
            }
            finally
            {
                // 避免遊戲永遠卡死在無法切換場景的狀態
                // 結束切換場景
                _isTransitioning = false;
            }
        }
    }
}