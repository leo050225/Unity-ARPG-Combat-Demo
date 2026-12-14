using System.Collections.Generic;

namespace Project.Simulation
{
    /// <summary>
    /// 邏輯層固定步長更新介面
    /// </summary>
    public interface ISimulationTickable
    {
        /// <summary>
        /// 【階段 1：快照舊狀態】在每個邏輯 Tick 開始推進前呼叫。
        /// 用於保存上一個 Tick 的座標與旋轉，供表現層在高刷新率（如 144Hz）下搭配 InterpolationAlpha 做平滑插值。
        /// </summary>
        void CapturePreviousState();

        /// <summary>
        /// 【階段 2：固定步長推演】執行一次嚴格等長（1/60 秒）的邏輯更新。
        /// 無論畫面是 30 FPS 還是 144 FPS，在正常遊玩下現實世界每 1 秒都會精準呼叫此方法 60 次。
        /// </summary>
        void OnFixedTick(int currentTick, float fixedDeltaTime);
    }

    /// <summary>
    /// 純 C# 60Hz 本地權威動作戰鬥模擬核心
    /// </summary>
    public sealed class GameSimulation
    {
        // 邏輯頻率Hz
        public const int TickRate = 60;

        // 單次邏輯運算時常 1s / Hz
        public const float FixedDeltaTime = 1f / TickRate; 

        // 單次渲染幀的運算上限
        // 限制「單一次 Step()（即單張畫面）」最多只能連續補跑 4 次邏輯運算，防止卡頓時單幀運算量無限膨脹
        public const int MaxTickPerFrame = 4;

        // 單次渲染幀的時間上限
        private const float MaxFrameDeltaTime = FixedDeltaTime * MaxTickPerFrame;

        // 所有註冊的 邏輯子系統
        private readonly List<ISimulationTickable> _tickables = new List<ISimulationTickable>(32);

        // 完整 Tick 經過秒數
        private float _accumulator;

        // 累積執行Tick數
        public int CurrentTick {get; private set;}

        // 內插權重 [0, 1)：蓄水池剩餘零頭佔 1 個 Tick 的比例，供表現層做 Lerp 補幀
        public float InterpolationAlpha {get; private set;}

        // 是否暫停邏輯推進
        public bool IsPaused {get; set;}

        // 最近一次 渲染幀執行的邏輯Tick數
        public int LastFrameTickCount {get; private set;}

        // [新增] 暴露當前活躍模擬核心實例，由 GameBootstrapper 啟動時註冊，
        // 讓 Project.View 直接從合法下層依賴 Project.Simulation 取得實例，徹底消除與 Bootstrap 的循環依賴
        public static GameSimulation Active{get; private set;}

        public static void SetActiveInstance(GameSimulation instance)
        {
            Active = instance;
        }

        /// <summary>
        /// 註冊需要隨 60Hz 推進的邏輯模組
        /// </summary>
        public void RegisterTickable(ISimulationTickable tickable)
        {
            if(tickable == null || _tickables.Contains(tickable)) return;

            _tickables.Add(tickable);
        }

        /// <summary>
        /// 註銷邏輯模組。
        /// </summary>
        public void UnregisterTickable(ISimulationTickable tickable)
        {
            if(tickable == null) return;

            _tickables.Remove(tickable);
        }

        /// <summary>
        /// 切場或重開戰局時重製所有計數器、時間蓄水池與已註冊子系統清單
        /// </summary>
        public void Reset()
        {
            _tickables.Clear();
            _accumulator = 0f;
            CurrentTick = 0;
            InterpolationAlpha = 0f;
            IsPaused = false;
            LastFrameTickCount = 0;
        }

        /// <summary>
        /// 由 GameBootstrapper.Update() 每幀驅動，將本幀流逝的真實時間注入蓄水池並消費 Tick。
        /// </summary>
        public void Step(float frameDeltaTime)
        {
            // 遊戲暫停 直接返回
            if(IsPaused || frameDeltaTime <= 0f)
            {
                LastFrameTickCount = 0;
                return;
            }

            // 2. 入口時間截斷（防卡頓暴衝）：
            // - 正常 60 FPS 時：frameDeltaTime 約 0.0167s，小於 0.0667s，完全不會被截斷。
            // - 極端卡頓時（例如切出視窗 2 秒）：frameDeltaTime 為 2.0s，會被強制削平為 0.0667s（4 份邏輯步的時間），
            //   避免恢復瞬間在同一個畫面內連跑 120 次邏輯導致角色穿牆瞬移。
            float clampedDelta = frameDeltaTime > MaxFrameDeltaTime ? MaxFrameDeltaTime : frameDeltaTime;
            _accumulator += clampedDelta;

            // 記錄「這一個渲染幀」內已經執行了幾次邏輯更新
            int ticksExecuted = 0;

            // 3. 蓄水池消費迴圈（決定這 1 張渲染畫面要跑 0 ~ 4 次邏輯步）：
            // - 正常 60 FPS 時：池子裡只有約 0.0167s，迴圈跑「1 次」扣光水量後，左邊條件 (_accumulator >= FixedDeltaTime)
            //   就會變成 false 而自然結束（此時 ticksExecuted = 1，根本不會碰觸到上限 4）。
            // - 嚴重卡頓（< 15 FPS）時：池子裡有 4 份以上水量，迴圈連跑「4 次」後撞到右邊條件 (ticksExecuted < 4) 強制煞車。
            while(_accumulator >= FixedDeltaTime && ticksExecuted < MaxTickPerFrame)
            {
                _accumulator -= FixedDeltaTime; // 減少蓄水池
                CurrentTick++;                  // 增加總Tick
                ExecuteSingleTick();            // 執行一次邏輯
                ticksExecuted++;                // 當前幀執行次數+1
            }
            
            // 4. 極端卡頓清債歸零（正常遊玩永遠不會執行到這裡）：
            // 唯有本張畫面已經跑滿 4 次上限（代表幀率跌破 15 FPS）、且池子裡還剩超過 1 份時間時才會觸發。
            // 直接把多餘的時間債清零丟棄，防止欠債滾雪球到下一張畫面引發「死亡螺旋（越卡越慢直至當機）」。
            if(ticksExecuted >= MaxTickPerFrame && _accumulator >= FixedDeltaTime)
            {
                _accumulator = 0f;
            }

            // 記錄本張渲染畫面實際執行的邏輯步數
            LastFrameTickCount = LastFrameTickCount;

            // 5. 將蓄水池裡不夠 1 個邏輯步的「殘餘零頭時間」換算成 0.0 ~ 1.0 比例，供表現層做高刷平滑插值
            InterpolationAlpha = _accumulator / FixedDeltaTime;
        }

        /// <summary>
        /// 執行更新
        /// </summary>
        private void ExecuteSingleTick()
        {
            int count = _tickables.Count;

            for(int i = 0; i<count; i++)
            {
                _tickables[i].CapturePreviousState();
            }

            for(int i = 0; i<count; i++)
            {
                _tickables[i].OnFixedTick(CurrentTick, FixedDeltaTime);
            }
        }
    }
}