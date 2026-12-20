using Project.Core.Pool;
using UnityEngine;

namespace Project.View.VFX
{
    /// <summary>
    /// 掛載於每一個池化 VFX Prefab 根節點。
    /// 啟動時一次性快取所有 ParticleSystem 與 TrailRenderer，實現播放與回收全程 0 GC。
    /// </summary>
    public sealed class VfxInstanceHandle : MonoBehaviour, IPoolable
    {
        private ParticleSystem[] _particles;
        private TrailRenderer[] _trails;

        private void Awake()
        {
            _particles = GetComponentsInChildren<ParticleSystem>(true);
            _trails = GetComponentsInChildren<TrailRenderer>(true);
        }

        public void OnSpawned()
        {
            for(int i = 0; i<_trails.Length; i++)
            {
                _trails[i].Clear();
            }

            for(int i = 0; i<_particles.Length; i++)
            {
                _particles[i].Clear(true);
                _particles[i].Play(true);
            }
        }

        public void OnDespawned()
        {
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
        /// 供 Phase 3 獨立多時鐘同步縮放粒子模擬速率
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