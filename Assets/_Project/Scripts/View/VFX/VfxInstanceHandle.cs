using Project.Core.Pool;
using UnityEngine;

namespace Project.View.VFX
{
    /// <summary>
    /// 單一特效實例的控制元件（供物件池借還時重置粒子與拖尾）
    /// </summary>
    public sealed class VfxInstanceHandle : MonoBehaviour, IPoolable
    {
        private ParticleSystem[] _particles;    // 管粒子效果的重播、清空與慢動作變速
        private TrailRenderer[] _trails;        // 管運動拖尾的舊頂點清除，防物件池「跨場拉絲」

        private void Awake()
        {
            _particles = GetComponentsInChildren<ParticleSystem>(true);
            _trails = GetComponentsInChildren<TrailRenderer>(true);
        }

        /// <summary>
        /// 先清除拖尾舊頂點，再將所有粒子系統重置並從第 0 秒重新播放，確保每次出池都是乾淨的起手演出
        /// </summary>
        public void OnSpawned()
        {
            // 先清空所有拖尾緩衝，防止上一輪座標殘留的頂點在瞬移到新受擊點時拉出橫跨場景的長線
            for(int i = 0; i<_trails.Length; i++)
            {
                _trails[i].Clear();
            }

            // 清空舊粒子並立刻重播
            for(int i = 0; i<_particles.Length; i++)
            {
                _particles[i].Clear(true);
                _particles[i].Play(true);
            }
        }
        
        /// <summary>
        /// 強制停止發射並立刻清空所有殘留粒子與拖尾幾何，避免下次啟用瞬間閃出上一輪未播完的舊火花
        /// </summary>
        public void OnDespawned()
        {
            // 必須指定 StopEmittingAndClear（而非僅 StopEmitting），確保場上已發射的殘留粒子同步清除
            for(int i = 0; i<_particles.Length; i++)
            {
                _particles[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }

            for(int i = 0; i<_trails.Length; i++)
            {
                _trails[i].Clear();
            }
        }

        /// <summary>
        /// 動態縮放本特效所有粒子系統的模擬播放速率（專供獨立多時鐘 VfxTimeScale 驅動）。
        /// 透過修改 ParticleSystem.main.simulationSpeed 實現特效慢動作或頓幀，完全不碰觸 Unity 全域 Time.timeScale。
        /// </summary>
        public void ApplySimulationSpeed(float speedScale)
        {
            for(int i = 0; i<_particles.Length; i++)
            {
                ParticleSystem.MainModule main = _particles[i].main;
                main.simulationSpeed = speedScale;
            }
        }
    }
}