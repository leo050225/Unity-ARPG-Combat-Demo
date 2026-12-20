using Project.Core.Events;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 第一層狀態機：戰局流程層（CombatFlowFSM）。
    /// 專責控管全域戰鬥節奏與獨立多時鐘（Player / Enemy / VFX），嚴禁修改 Unity 全域 Time.timeScale。
    /// </summary>
    public sealed class CombatFlowFSM : ISimulationTickable
    {
        public CombatFlowState CurrentState {get; private set;} = CombatFlowState.Normal;
        public float PlayerTimeScale {get; private set;} = 1f;
        public float EnemyTimeScale {get; private set;} = 1f;
        public float VfxTimeScale {get; private set;} = 1f;

        private int _remainingStateTicks;

        public void CapturePreviousState() {}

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
        /// 進入極限視域慢動作（預設敵方 0.2x、玩家 1.0x、持續 2.5 秒）
        /// </summary>
        public void EnterVitaView(float durationSeconds = 2.5f, float enemyScale = 0.2f, float vfxScale = 0.35f)
        {
            int ticks = SecondsToTicks(durationSeconds);
            TransitionTo(CombatFlowState.VitalView, 1f, enemyScale, vfxScale, ticks);
        }

        /// <summary>
        /// 進入彈刀拼刀特寫（短暫大卡肉，後續由 Phase 3 黃光支援呼叫）。
        /// </summary>
        public void EnterParryClash(float durationSeconds = 0.25f)
        {
            int ticks = SecondsToTicks(durationSeconds);
            TransitionTo(CombatFlowState.ParryClash, 0.05f, 0.05f, 0.1f, ticks);
        }

        /// <summary>
        /// 進入破韌連攜選角慢動作
        /// </summary>
        public void EnterChainSelect(float durationSeconds = 3.0f)
        {
            int ticks = SecondsToTicks(durationSeconds);
            TransitionTo(CombatFlowState.ChainSelect, 0.1f, 0.05f, 0.15f, ticks);
        }

        public void ForceReturnNormal()
        {
            if(CurrentState == CombatFlowState.Normal) return;
            TransitionTo(CombatFlowState.Normal, 1f, 1f, 1f, 0);
        }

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

        private static int SecondsToTicks(float seconds)
        {
            int ticks = (int)(seconds * GameSimulation.TickRate + 0.5f);
            return ticks < 1 ? 1 : ticks;
        }
    }
}