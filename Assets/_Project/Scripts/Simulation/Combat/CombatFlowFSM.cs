using Project.Core.Events;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 第一層狀態機：戰局流程層（CombatFlowFSM）。
    /// 專責控管全域戰鬥節奏與獨立多時鐘（Player / Enemy / VFX），嚴禁修改 Unity 全域 Time.timeScale。
    /// </summary>
    public sealed class CombatFlowFSM : ISimulationTickable
    {
        // 當前全域戰局流程狀態（Normal / VitalView / ParryClash / ChainSelect）
        public CombatFlowState CurrentState {get; private set;} = CombatFlowState.Normal;

        // 三條獨立時間流速倍率
        public float PlayerTimeScale {get; private set;} = 1f;  // 玩家方動作與招式流速倍率
        public float EnemyTimeScale {get; private set;} = 1f;   // 敵方 AI、攻擊與彈道流速倍率
        public float VfxTimeScale {get; private set;} = 1f;     // 粒子特效與視覺演繹流速倍率

        // 當前特殊流程狀態的剩餘Tick
        private int _remainingStateTicks;

        /// <summary>不具備空間座標或旋轉 空實作</summary>
        public void CapturePreviousState() {}

        /// <summary>
        /// 每Tick推進一次狀態倒數計時
        /// 時間到返回普通狀態
        /// </summary>
        public void OnFixedTick(int currentTick, float fixedDeltaTime)
        {
            if(CurrentState == CombatFlowState.Normal) return;

            if(_remainingStateTicks > 0)
            {
                _remainingStateTicks--;
                if(_remainingStateTicks == 0)
                {
                    TransitionTo(CombatFlowState.Normal, 1f, 1f, 1f, 0);
                }
            }
        }

        /// <summary>
        /// 進入「極限視域（時空斷裂）」不對稱慢動作
        /// 玩家維持原速度 敵人和特效降速
        /// </summary>
        /// /// <param name="durationSeconds">慢動作持續真實秒數</param>
        /// <param name="enemyScale">敵方時間倍率</param>
        /// <param name="vfxScale">特效時間倍率</param>
        public void EnterVitalView(float durationSeconds = 2.5f, float enemyScale = 0.2f, float vfxScale = 0.35f)
        {
            int ticks = SecondsToTicks(durationSeconds);
            TransitionTo(CombatFlowState.VitalView, 1f, enemyScale, vfxScale, ticks);
        }

        /// <summary>
        /// 進入「彈刀拼刀特寫」重度頓幀狀態
        /// 敵我雙方同步驟降至幾乎凝結 特效降速 透過極短持續時間製造出卡肉效果
        /// </summary>
        public void EnterParryClash(float durationSeconds = 0.25f)
        {
            int ticks = SecondsToTicks(durationSeconds);
            TransitionTo(CombatFlowState.ParryClash, 0.05f, 0.05f, 0.1f, ticks);
        }

        /// <summary>
        /// 進入「破韌連攜選角」極慢動作窗
        /// 降低敵我雙方的速度 特效降速 長達3秒的選擇時間
        /// </summary>
        public void EnterChainSelect(float durationSeconds = 3.0f)
        {
            int ticks = SecondsToTicks(durationSeconds);
            TransitionTo(CombatFlowState.ChainSelect, 0.1f, 0.05f, 0.15f, ticks);
        }

        /// <summary>
        /// 強制提前結束當前慢動作
        /// </summary>
        public void ForceReturnNormal()
        {
            if(CurrentState == CombatFlowState.Normal) return;
            TransitionTo(CombatFlowState.Normal, 1f, 1f, 1f, 0);
        }

        /// <summary>
        /// 統一狀態切換內部收口：覆寫三條時鐘倍率與剩餘 Tick 數，並透過 0 GC EventBus 廣播變更事件。
        /// 刻意不做 `if (CurrentState == nextState) return` 攔截，讓連續觸發同狀態（例如連閃兩次極限閃避）時能正常刷新剩餘時間並通知表現層重觸發特效。
        /// </summary>
        private void TransitionTo(
            CombatFlowState nextState,
            float playerScale,
            float enemyScale,
            float vfxScale,
            int durationTicks
        )
        {
            CombatFlowState prev = CurrentState;
            CurrentState = nextState;
            PlayerTimeScale = playerScale;
            EnemyTimeScale = enemyScale;
            VfxTimeScale = vfxScale;
            _remainingStateTicks = durationTicks;
        
            EventBus.Publish(new CombatFlowChangedEvent(prev, nextState, playerScale,enemyScale, vfxScale));
        }

        /// <summary>
        /// 秒數轉Tick
        /// </summary>
        private static int SecondsToTicks(float seconds)
        {
            int ticks = (int)(seconds * GameSimulation.TickRate + 0.5f);
            return ticks < 1 ? 1 : ticks;
        }
    }
}