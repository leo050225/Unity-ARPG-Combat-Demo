using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace Project.Core.Resources
{
    /// <summary>
    /// 單一追蹤資源的唯讀除錯快照
    /// </summary>
    public readonly struct AssetDebugInfo
    {
        public readonly string Key;         // Addressables 資源鍵名
        public readonly int RefCount;       // 目前活躍的引用次數
        public readonly bool IsPersistent;  // 是否標記為跨場景常駐
        public readonly bool IsLoad;        // 對應的 AsyncOperationHandle 是否有效且已完成載入

        public AssetDebugInfo(string key, int count, bool isPersisent, bool isLoad)
        {
            Key = key;
            RefCount = count;
            IsPersistent = isPersisent;
            IsLoad = isLoad;
        }
    }

    /// <summary>
    /// 資源存取介面
    /// </summary>
    public interface IResourceMgr
    {
        /// <summary>非同步載入並遞增指定 Key 的引用計數</summary>
        Task<T> LoadAssetAsync<T>(string key, CancellationToken cancellationToken = default, bool isPersistnet = false)
            where T : UnityEngine.Object;

        /// <summary>遞減指定 Key 的引用計數；當計數歸零時立即釋放底層 Addressables Handle</summary>
        void Release(string key);

        /// <summary>切換場景時強制清理所有「非常駐」場景資源，並針對未歸零的殘留項目輸出洩漏警告</summary>
        void ReleaseSceneAssets();
        
        /// <summary>將目前追蹤中的所有資源狀態寫入外部提供的複用清單，供除錯介面零配置讀取</summary>
        void FillDebugSnapshot(List<AssetDebugInfo> buffer);
    }

    /// <summary>
    /// 基於 Addressables 的集中式資源管理器
    /// </summary>
    public sealed class ResourceMgr : IResourceMgr
    {
        /// <summary>
        /// 內部資源追蹤條
        /// 封裝單一 Addressables Key 對應的底層控制柄與引用狀態
        /// </summary>
        private sealed class AssetEntry
        {
            public string Key;
            public AsyncOperationHandle Handle; // 以非泛型 Handle 儲存，讓不同型別的資源能統一放進同一個 Dictionary
            public int RefCount;                // 活躍持有者數量
            public bool IsPersistent;           // 一旦標記為 true，切場清場時將跳過此條目
        }

        // 活躍資源總表 Key -> 追蹤條目
        private readonly Dictionary<string, AssetEntry> _entries = new Dictionary<string, AssetEntry>(64);

        // 切場清場專用的複用暫存名單
        private readonly List<string> _tempReleaseKeys = new List<string>(32);
        
        /// <summary>
        /// 非同步申請資源
        /// 成功返回資產前會先佔用 1 份引用計數
        /// 若途中取消、載入失敗或型別不符，皆會保證自動回滾計數
        /// </summary>
        public async Task<T> LoadAssetAsync<T>(
            string key,
            CancellationToken cancellationToken = default,
            bool isPersisent = false) where T : UnityEngine.Object
        {
            // 空鍵返回
            if(string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("Addressable key 不可為空。", nameof(key));
            }

            // 在動到引用計數與發起底層載入前，先檢查請求是否已被取消
            cancellationToken.ThrowIfCancellationRequested();

            // 1. 查表複用或建立新追蹤條目
            AssetEntry entry;
            if(_entries.TryGetValue(key, out entry))
            {
                entry.RefCount++;

                // 是否升級成常駐資源
                if(isPersisent)
                {
                    entry.IsPersistent = true;
                }
            }
            else
            {
                // 首次載入 向 Addressables 發起非同步讀取並建立追蹤紀錄
                AsyncOperationHandle<T> typeHandle = Addressables.LoadAssetAsync<T>(key);
                entry = new AssetEntry
                {
                    Key = key,
                    Handle = typeHandle,
                    RefCount = 1,
                    IsPersistent = isPersisent,
                };
                _entries.Add(key, entry);
            }

            // 回滾防重入旗標：標記本次請求剛才 +1 的 RefCount 是否已在 try 區塊中歸還，
            // 避免 try 內手動 Release 後拋出例外，進入 catch 又被錯誤多扣一次計數
            bool hasRolledBack = false;

            try
            {
                // 2.若底層 Handle 尚未完成 非同步等待至完成
                if(!entry.Handle.IsDone)
                {
                    await entry.Handle.Task;
                }

                // 3.await 恢復執行後，立即檢查等待期間是否發生切場／取消
                if(cancellationToken.IsCancellationRequested)
                {
                    Release(key);
                    hasRolledBack = true;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                // 4. 確認 Addressables 載入結果狀態
                if(entry.Handle.Status != AsyncOperationStatus.Succeeded)
                {
                    // 必須在 Release 釋放 Handle 之前先取出內部例外，否則釋放後 Handle 失效將無法讀取
                    Exception loadEx = entry.Handle.OperationException;
                    Release(key);
                    hasRolledBack = true;
                    throw new InvalidOperationException(
                        $"[ResourceManager] 載入資源失敗 Key={key}", loadEx);
                }

                // 5. 驗證實際載入的物件型別與泛型參數 T 是否相符
                if(entry.Handle.Result is T typedAsset)
                {
                    return typedAsset;
                }

                // 型別不符 回滾本次請求的引用計數
                Release(key);
                hasRolledBack = true;
                throw new InvalidCastException(
                    $"[ResourceManager] 資源型別不符 Key={key}, 預期={typeof(T).Name}, 實際={entry.Handle.Result?.GetType().Name}");
            }
            catch
            {
                // 最後保險
                // 如果拋出預期之外的錯誤 刪減次數
                if(!hasRolledBack)
                {
                    Release(key);
                }
                throw;
            }
        }

        /// <summary>
        /// 歸還單次資源引用
        /// RefCount 降至 0時 從記憶體釋放此資源
        /// </summary>
        public void Release(string key)
        {
            if(string.IsNullOrEmpty(key) || !_entries.TryGetValue(key, out AssetEntry entry))
            {
                return;
            }

            entry.RefCount--;
            if(entry.RefCount <= 0)
            {
                _entries.Remove(key);

                // 先確認 Handle 還是有效的再釋放，避免重複釋放讓 Unity 跳紅字報錯
                if(entry.Handle.IsValid())
                {
                    Addressables.Release(entry.Handle);
                }
            }
        }

        /// <summary>
        /// 切場兜底清理
        /// </summary>
        public void ReleaseSceneAssets()
        {
            _tempReleaseKeys.Clear();
            
            // 1. 記錄需要清理的資源Key
            foreach(KeyValuePair<string, AssetEntry> kvp in _entries)
            {
                if(!kvp.Value.IsPersistent)
                {
                    _tempReleaseKeys.Add(kvp.Key);
                }
            }

            // 2. 照順序清理非常駐資源
            for(int i = 0; i<_tempReleaseKeys.Count; i++)
            {
                string key = _tempReleaseKeys[i];
                if(_entries.TryGetValue(key, out AssetEntry entry))
                {
                    // 抓漏
                    if(entry.RefCount > 0)
                    {
                        Debug.LogWarning(
                            $"[ResourceManager] 切場清場發現未歸零的場景資源 Key={key}, 殘留 RefCount={entry.RefCount}，將強制釋放。");
                    }

                    _entries.Remove(key);
                    if(entry.Handle.IsValid())
                    {
                        Addressables.Release(entry.Handle);
                    }
                }
            }
            _tempReleaseKeys.Clear();
        }

        /// <summary>
        /// 匯出當前資源追蹤表的狀態快照至呼叫端傳入的 buffer
        /// 用「呼叫端提供並複用 List」的模式，確保除錯面板定期刷新時零配置
        /// </summary>
        public void FillDebugSnapshot(List<AssetDebugInfo> buffer)
        {
            buffer.Clear();
            foreach(KeyValuePair<string, AssetEntry> kvp in _entries)
            {
                AssetEntry entry = kvp.Value;
                buffer.Add(new AssetDebugInfo(
                    entry.Key,
                    entry.RefCount,
                    entry.IsPersistent,
                    entry.Handle.IsValid() && entry.Handle.IsDone
                ));
            }
        }
    }
}