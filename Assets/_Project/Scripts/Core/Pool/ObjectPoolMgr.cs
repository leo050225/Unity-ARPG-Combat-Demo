using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Project.Core.Resources;
using UnityEngine;

namespace Project.Core.Pool
{
    /// <summary>
    /// 池化物件可選實作的生命週期回調介面
    /// </summary>
    public interface IPoolable
    {
        void OnSpawned();
        void OnDespawned();
    }
    
    /// <summary>
    /// 通用物件池管理器
    /// </summary>
    public sealed class ObjectPoolMgr
    {
        /// <summary>
        /// 單一種 Prefab 對應的獨立池桶
        /// </summary>
        private sealed class PoolBucket
        {
            public string AssetKey;
            public GameObject PrefabTemplate;

            // 閒置隊列 等待復用的
            public readonly Queue<GameObject> InactiveQueue = new Queue<GameObject>(16);

            // 活躍集合 目前在場上運作的
            public readonly HashSet<GameObject> ActiveSet = new HashSet<GameObject>();
        }

        // 底層資源管理器
        private readonly IResourceMgr _resourceMgr;
        // 統一收納閒置物件的場景父節點
        private readonly Transform _poolRoot;
        
        // 對應物件池桶
        private readonly Dictionary<string, PoolBucket> _buckets = new Dictionary<string, PoolBucket>(32);
    
        // 實例 InstanceID -> 所屬 AssetKey 的反向索引表
        private readonly Dictionary<EntityId,string> _instanceToKey = new Dictionary<EntityId, string>();

        // 靜態存取
        public static ObjectPoolMgr Active {get; private set;}
        public static void SetActiveInstance(ObjectPoolMgr instance) => Active = instance;

        public ObjectPoolMgr(IResourceMgr resourceMgr, Transform poolRoot)
        {
            _resourceMgr = resourceMgr ?? throw new ArgumentNullException(nameof(resourceMgr));
            _poolRoot = poolRoot ?? throw new ArgumentNullException(nameof(poolRoot));
        }

        /// <summary>
        /// 非同步預載 Prefab 並預先實例化指定數量的閒置物件放入池中
        /// </summary>
        public async Task PrewarmAsync(string assetKey, int count, CancellationToken cancellationToken = default)
        {
            PoolBucket bucket = await GetOrCreateBucketAsync(assetKey, cancellationToken);
            if(bucket == null) return;

            for(int i = 0; i<count; i++)
            {
                // 若預熱中途發生切場，立刻中斷迴圈
                cancellationToken.ThrowIfCancellationRequested();

                GameObject instance = CreateNewInstance(bucket);
                instance.SetActive(false);
                bucket.InactiveQueue.Enqueue(instance);
            }
        }

        /// <summary>
        /// 非同步取出物件實例：若尚未建桶會自動向 IResourceMgr 載入模板後再生成
        /// 適用於允許等待載入的非熱路徑（如初始化階段或動態載入道具）
        /// </summary>
        public async Task<GameObject> SpawnAsync(
            string assetKey,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null,
            CancellationToken cancellationToken = default
            )
        {
            PoolBucket bucket = await GetOrCreateBucketAsync(assetKey, cancellationToken);
            if(bucket == null) return null;

            return SpawnInternal(bucket, position, rotation, parent);
        }
        
        /// <summary>
        /// 同步零等待取出物件實例
        /// 呼叫前必須確保該 assetKey 已經過 PrewarmAsync 建桶；若找不到對應池桶會靜默回傳 null
        /// </summary>
        public GameObject SpawnPrewarmed(
            string assetKey,
            Vector3 position,
            Quaternion rotation,
            Transform parent = null
        )
        {
            if(!_buckets.TryGetValue(assetKey, out PoolBucket bucket))
            {
                // Debug.LogError($"[ObjectPoolMgr] 嘗試同步取出未預熱的資源 Key={assetKey}，請先執行 PrewarmAsync。");
                return null;
            }

            return SpawnInternal(bucket, position, rotation, parent);
        }

        /// <summary>
        /// 將場上活躍物件歸還回原所屬池桶
        /// </summary>
        public void Despawn(GameObject instance)
        {
            if(instance == null) return;

            EntityId id = instance.GetEntityId();

            if(!_instanceToKey.TryGetValue(id, out string assetKey) || 
                !_buckets.TryGetValue(assetKey, out PoolBucket bucket))
            {
                Debug.LogWarning($"[ObjectPoolMgr] 嘗試回收非本池管理的物件：{instance.name}，將直接銷毀。");
                UnityEngine.Object.Destroy(instance);
                return;
            }

            // 防禦重複回收
            // 若物件不在 ActiveSet 中，代表已經回收過了，直接忽略
            if(!bucket.ActiveSet.Remove(instance))
            {
                return;
            }

            // 通知實作 IPoolable 的元件清理狀態
            if(instance.TryGetComponent(out IPoolable poolable))
            {
                poolable.OnDespawned();
            }

            instance.SetActive(false);
            instance.transform.SetParent(_poolRoot);
            bucket.InactiveQueue.Enqueue(instance);
        }

        /// <summary>
        /// 銷毀所有池桶中的閒置與活躍實例
        /// </summary>
        public void ClearAll()
        {
            foreach(KeyValuePair<string, PoolBucket> kvp in _buckets)
            {
                PoolBucket bucket = kvp.Value;

                while(bucket.InactiveQueue.Count > 0)
                {
                    GameObject go = bucket.InactiveQueue.Dequeue();
                    if(go != null) GameObject.Destroy(go);
                }

                foreach(GameObject go in bucket.ActiveSet)
                {
                    if(go != null) GameObject.Destroy(go);
                }
                bucket.ActiveSet.Clear();

                _resourceMgr.Release(bucket.AssetKey);
            }

            _buckets.Clear();
            _instanceToKey.Clear();
        }

        /// <summary>
        /// 取得指定 Key 的既有池桶；若不存在則非同步載入 Prefab 並建立新桶
        /// 內建併發去重檢核，確保每個池桶在 IResourceMgr 裡精準只佔用 1 份引用計數
        /// </summary>
        private async Task<PoolBucket> GetOrCreateBucketAsync(string assetKey, CancellationToken cancellationToken)
        {
            if(_buckets.TryGetValue(assetKey, out PoolBucket existing))
            {
                return existing;
            }

            // 透過統一資源管理器載入模板（RefCount +1）
            GameObject prefab = await _resourceMgr.LoadAssetAsync<GameObject>(assetKey, cancellationToken);
            
            // 【併發防重覆建立檢核】
            // 若在剛剛 await 期間，另一處程式碼已經先一步載完並建好了同 Key 的池桶，
            // 則必須立刻呼叫 Release 把本次多申請的 1 次引用還回去，避免 RefCount 永遠多 1 而無法卸載。
            if(_buckets.TryGetValue(assetKey, out existing))
            {
                _resourceMgr.Release(assetKey);
                return existing;
            }

            var newBucket = new PoolBucket
            {
                AssetKey = assetKey,
                PrefabTemplate = prefab,
            };
            _buckets.Add(assetKey, newBucket);
            return newBucket;
        }

        /// <summary>
        /// 實際執行取件流程
        /// 優先從閒置佇列複用，佇列耗盡時自動動態擴容
        /// 設定父節點與世界座標後啟用物件，登記為活躍並觸發 IPoolable.OnSpawned()
        /// </summary>
        private GameObject SpawnInternal(PoolBucket bucket, Vector3 position, Quaternion rotation, Transform parnet)
        {
            // 若閒置佇列有貨就直接複用；若耗盡則動態擴容生成新實例
            GameObject instance = bucket.InactiveQueue.Count > 0 ? 
                bucket.InactiveQueue.Dequeue() :
                CreateNewInstance(bucket);

            Transform tr = instance.transform;
            tr.SetParent(parnet, false);

            tr.SetPositionAndRotation(position, rotation);
            instance.SetActive(true);

            bucket.ActiveSet.Add(instance);

            if(instance.TryGetComponent(out IPoolable poolable))
            {
                poolable.OnSpawned();
            }

            return instance;
        }

        /// <summary>
        /// 依池桶模板實例化新物件並登記其 InstanceID 反向映射
        /// </summary>
        private GameObject CreateNewInstance(PoolBucket bucket)
        {
            GameObject go = UnityEngine.Object.Instantiate(bucket.PrefabTemplate, _poolRoot);
            _instanceToKey[go.GetEntityId()] = bucket.AssetKey;
            return go;
        }
    }
}