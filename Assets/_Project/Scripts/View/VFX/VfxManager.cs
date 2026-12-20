using System;
using System.Threading;
using System.Threading.Tasks;
using Project.Core.Events;
using Project.Core.Pool;
using UnityEngine;


namespace Project.View.VFX
{
    public sealed class VfxManager : MonoBehaviour
    {
        [Serializable]
        public struct VfxPrewarmEntry
        {
            public string assetKey;
            public int prewarmCount;
        }

        private struct ActiveVfxSlot
        {
            public GameObject Instance;
            public VfxInstanceHandle Handle;
            public float RemainingTime;
        }

        private const int MaxActiveVfx = 128;

        [Header("進場預熱清單（對應 Addressables VFX 分組 Key）")]
        [SerializeField] private VfxPrewarmEntry[] prewarmEntries;

        private readonly ActiveVfxSlot[] _activeSlots = new ActiveVfxSlot[MaxActiveVfx];
        private int _activeCount;
        private float _vfxTimeScale = 1f;
        private Action<PlayVfxEvent> _onPlayerVfxHandler;
        private CancellationTokenSource _cts;

        public float VfxTimeScale
        {
            get => _vfxTimeScale;
            set
            {
                float clamped = value < 0f ? 0f : value;
                if(Mathf.Approximately(_vfxTimeScale, clamped)) return;
                _vfxTimeScale = clamped;
                SyncActiveParticleSpeeds(_vfxTimeScale);
            }
        }

        public int ActiveVfxCount => _activeCount;

        private void Awake() 
        {
            _onPlayerVfxHandler = OnPlayerVfxEvent;
            _cts = new CancellationTokenSource();
        }

        private void OnEnable() 
        {
            EventBus.Subscribe(_onPlayerVfxHandler);
        }

        private async void Start() {
            await PrewarmAllAsync(_cts.Token);
        }

        private void OnDisable() {
            EventBus.Unsubscribe(_onPlayerVfxHandler);
        }

        private void OnDestroy() {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
            DespawnAllActive();
        }

        private void Update()
        {
            if(_activeCount == 0) return;

            float dt = Time.unscaledDeltaTime * _vfxTimeScale;
            if(dt <= 0f) return;

            ObjectPoolMgr pool = ObjectPoolMgr.Active;
        
            for(int i = _activeCount - 1; i>=0; i--)
            {
                _activeSlots[i].RemainingTime -= dt;
                if(_activeSlots[i].RemainingTime <= 0f)
                {
                    GameObject go = _activeSlots[i].Instance;
                    _activeSlots[i] = _activeSlots[--_activeCount];
                    _activeSlots[_activeCount] = default;

                    if(go != null)
                    {
                        pool?.Despawn(go);
                    }
                }
            }
        }

        private async Task PrewarmAllAsync(CancellationToken ct)
        {
            ObjectPoolMgr pool = ObjectPoolMgr.Active;
            if(pool == null || prewarmEntries == null) return;

            for(int i = 0; i<prewarmEntries.Length; i++)
            {
                VfxPrewarmEntry entry = prewarmEntries[i];
                if(string.IsNullOrEmpty(entry.assetKey) || entry.prewarmCount <= 0) continue;

                try
                {
                    await pool.PrewarmAsync(entry.assetKey, entry.prewarmCount, ct);
                }
                catch(OperationCanceledException)
                {
                    return;
                }
            }
        }

        public void Play(string assetKey, Vector3 position, Quaternion rotation, float durationSeconds)
        {
            if(_activeCount >= MaxActiveVfx || string.IsNullOrEmpty(assetKey)) return;

            ObjectPoolMgr pool = ObjectPoolMgr.Active;
            if(pool == null) return;

            GameObject go = pool.SpawnPrewarmed(assetKey, position, rotation);
            if(go == null) return;

            go.TryGetComponent(out VfxInstanceHandle handle);
            handle?.ApplySimulationSpeed(_vfxTimeScale);

            _activeSlots[_activeCount++] = new ActiveVfxSlot
            {
                Instance = go,
                Handle = handle,
                RemainingTime = durationSeconds > 0.01f ? durationSeconds : 0.5f
            };
        }

        public void DespawnAllActive()
        {
            ObjectPoolMgr pool = ObjectPoolMgr.Active;
            for(int i = _activeCount - 1; i>=0; i--)
            {
                GameObject go = _activeSlots[i].Instance;
                _activeSlots[i] = default;
                if(go != null)
                {
                    pool?.Despawn(go);
                }
            }
            _activeCount = 0;
        }

        private void OnPlayerVfxEvent(PlayVfxEvent evt)
        {
            Play(evt.AssetKey, evt.Position, evt.Rotation, evt.DurationSeconds);
        }

        private void SyncActiveParticleSpeeds(float speed)
        {
            for(int i = 0; i<_activeCount; i++)
            {
                _activeSlots[i].Handle?.ApplySimulationSpeed(speed);
            }
        }
    }
}