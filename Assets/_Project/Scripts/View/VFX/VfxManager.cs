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
        /// <summary>
        /// 單一特效資源的進場預熱設定項目
        /// </summary>
        [Serializable]
        public struct VfxPrewarmEntry
        {
            public string assetKey; // 資產鍵名
            public int prewarmCount;// 預設池內數量
        }
        
        /// <summary>
        /// 場上單一活躍特效的追蹤槽位
        /// </summary>
        private struct ActiveVfxSlot
        {
            public GameObject Instance;     // 特效根物件
            public VfxInstanceHandle Handle;// 預先抓取的粒子／拖尾句柄
            public float RemainingTime;     // 距離自動回收至物件池的剩餘模擬秒數
        }
        
        // 同屏允許追蹤的最大活躍特效上限
        private const int MaxActiveVfx = 128;

        [Header("進場預熱清單（對應 Addressables VFX 分組 Key）")]
        [SerializeField] private VfxPrewarmEntry[] prewarmEntries;

        // 預分配的活躍特效追蹤緩衝區
        private readonly ActiveVfxSlot[] _activeSlots = new ActiveVfxSlot[MaxActiveVfx];
        private int _activeCount;

        // 獨立 VFX 時間縮放倍率（1.0f 為原速，0.0f 為完全定格）
        private float _vfxTimeScale = 1f;

        private Action<PlayVfxEvent> _onPlayerVfxHandler;

        // 用於在場景卸載／物件銷毀時安全中止仍在執行中的非同步預熱任務
        private CancellationTokenSource _cts;

        /// <summary>特效系統專屬時間流速倍率</summary>
        public float VfxTimeScale
        {
            get => _vfxTimeScale;
            set
            {
                float clamped = value < 0f ? 0f : value;

                // 過濾重複寫入
                if(Mathf.Approximately(_vfxTimeScale, clamped)) return;

                _vfxTimeScale = clamped;
                SyncActiveParticleSpeeds(_vfxTimeScale);
            }
        }

        // 對外暴露當前場上活躍中的特效數量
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

        /// <summary>
        /// 場景啟動時背景非同步預熱清單中的所有 Addressables 特效至 ObjectPoolMgr
        /// </summary>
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
        
        /// <summary>
        /// 每渲染幀以「真實時間 × VFX 獨立倍率」推進所有活躍特效倒數，到期即以 O(1) Swap-and-Pop 歸還物件池。
        /// </summary>
        private void Update()
        {
            if(_activeCount == 0) return;

            // 同步速率
            float dt = Time.unscaledDeltaTime * _vfxTimeScale;
            if(dt <= 0f) return;

            ObjectPoolMgr pool = ObjectPoolMgr.Active;

            // 必須採「倒序遍歷」：因下方會把陣列尾端有效元素搬移到當前索引 i，
            // 倒序可確保剛被搬過來的尾端元素之前早已檢查過，不會發生漏檢或索引越界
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

        /// <summary>
        /// 依序非同步預熱 Inspector 清單中的特效資產；若途中場景切換觸發取消權杖則安靜提早返回
        /// </summary>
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

        /// <summary>
        /// 從已預熱物件池同步取出並播放特效，同步套用當前 VFX 獨立時鐘倍率後寫入活躍追蹤表（全程 0 GC）。
        /// 若已達同屏上限（128）或該 Key 尚未完成預熱，則靜默略過以保幀率穩定。
        /// </summary>
        public void Play(string assetKey, Vector3 position, Quaternion rotation, float durationSeconds)
        {
            if(_activeCount >= MaxActiveVfx || string.IsNullOrEmpty(assetKey)) return;

            
            ObjectPoolMgr pool = ObjectPoolMgr.Active;
            if(pool == null) return;

            // 嚴格採用同步取池
            GameObject go = pool.SpawnPrewarmed(assetKey, position, rotation);
            if(go == null) return;

            // 取出句柄並立刻套用當前 _vfxTimeScale
            go.TryGetComponent(out VfxInstanceHandle handle);
            handle?.ApplySimulationSpeed(_vfxTimeScale);

            // 登記至緊密陣列尾端；若傳入不合理過短秒數（<= 0.01s）則給予 0.5s 保底存活期
            _activeSlots[_activeCount++] = new ActiveVfxSlot
            {
                Instance = go,
                Handle = handle,
                RemainingTime = durationSeconds > 0.01f ? durationSeconds : 0.5f
            };
        }

        /// <summary>
        /// 立即強制回收場上所有活躍特效並重置計數與參考
        /// </summary>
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

        /// <summary>EventBus 的 PlayVfxEvent 接收入口，直接轉發至 Play()</summary>
        private void OnPlayerVfxEvent(PlayVfxEvent evt)
        {
            Play(evt.AssetKey, evt.Position, evt.Rotation, evt.DurationSeconds);
        }

        /// <summary>
        /// 批次更新所有場上活躍特效的粒子模擬速率
        /// </summary>
        private void SyncActiveParticleSpeeds(float speed)
        {
            for(int i = 0; i<_activeCount; i++)
            {
                _activeSlots[i].Handle?.ApplySimulationSpeed(speed);
            }
        }
    }
}