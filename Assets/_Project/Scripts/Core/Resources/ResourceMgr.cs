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
    /// 給 F1 除錯面板看的「單一資源狀態小卡」。
    /// </summary>
    public readonly struct AssetDebugInfo
    {
        public readonly string Key;         // 資源名
        public readonly int RefCount;       // 使用此資源的地方數量
        public readonly bool IsPersistent;  // 是否為跨場景資源
        public readonly bool IsLoad;        // 是否讀取完畢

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
        Task<T> LoadAssetAsync<T>(string key, CancellationToken cancellationToken = default, bool isPersistnet = false)
            where T : UnityEngine.Object;
        void Release(string key);
        void ReleaseSceneAssets();
        void FillDebugSnapshot(List<AssetDebugInfo> buffer);
    }

    /// <summary>
    /// 統一管理 Addressables 資源的「借還櫃台」。
    /// 核心功能：
    /// 1. 記帳管理（RefCount）：借一次 +1、還一次 -1，沒人用了（歸零）才真正釋放記憶體。
    /// 2. 避免重複載入：如果 A 和 B 同時要同一份資源，直接共用同一份 Handle，不重複讀硬碟。
    /// 3. 切場安全防漏：配合 CancellationToken，如果在讀硬碟讀到一半突然換場景，讀完的當下會立刻自動釋放。
    /// </summary>
    public sealed class ResourceMgr : IResourceMgr
    {
        /// <summary>
        /// 單筆紀錄 紀錄目前資源狀態
        /// </summary>
        private sealed class AssetEntry
        {
            public string Key;
            public AsyncOperationHandle Handle; // Addressables 底層的載入控制柄（釋放時要靠它）
            public int RefCount;
            public bool IsPersistent;
        }

        // 用「資源名稱 Key」追蹤所有活躍中的資源條目
        private readonly Dictionary<string, AssetEntry> _entries = new Dictionary<string, AssetEntry>(64);

        // 換場景清場時暫用的名單
        private readonly List<string> _tempReleaseKeys = new List<string>(32);
        
        /// <summary>
        /// 異步借用資源
        /// </summary>
        /// <typeparam name="T">你要拿的資源型別（例如 GameObject、AudioClip）。</typeparam>
        /// <param name="key">在 Addressables 裡設定的資源名稱。</param>
        /// <param name="cancellationToken">場景的取消通知單（通常傳入 GameBootstrapper.Instance.CurrentSceneToken）。</param>
        /// <param name="isPersistent">填 true 代表跨場景常駐不釋放；預設 false 代表切場就會被清理。</param>
        public async Task<T> LoadAssetAsync<T>(
            string key,
            CancellationToken cancellationToken = default,
            bool isPersisent = false) where T : UnityEngine.Object
        {
            // 沒名字返回
            if(string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("Addressable key 不可為空。", nameof(key));
            }

            // 檢查是否已經取消載入
            cancellationToken.ThrowIfCancellationRequested();

            // 1. 檢查是否已經在追蹤此資源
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
                // 之前沒有追蹤過
                // // 正式叫 Addressables 開始非同步讀檔和登記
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

            // 如果出錯或取消，剛才 +1 的帳是不是已經扣回來了
            // 防止底下 if 扣過一次、跑到 catch 又不小心多扣一次
            bool hasRolledBack = false;

            try
            {
                // 等待讀取完資源
                if(!entry.Handle.IsDone)
                {
                    await entry.Handle.Task;
                }

                // 從await結束等待
                // 檢查是否這度期間已經切場景等
                // 如果這資源已經不用 需要刪減剛才加的次數
                // 最後拋出中斷
                if(cancellationToken.IsCancellationRequested)
                {
                    Release(key);
                    hasRolledBack = true;
                    cancellationToken.ThrowIfCancellationRequested();
                }

                // 如果Key錯誤、資源沒打包，會是失敗狀態
                // 先刪減計數
                if(entry.Handle.Status != AsyncOperationStatus.Succeeded)
                {
                    Exception loadEx = entry.Handle.OperationException;
                    Release(key);
                    hasRolledBack = true;
                    throw new InvalidOperationException(
                        $"[ResourceManager] 載入資源失敗 Key={key}", loadEx);
                }

                // 確認載入的資源是否是正確的 是的話返回
                if(entry.Handle.Result is T typedAsset)
                {
                    return typedAsset;
                }

                // 如果型別對不上
                // 刪減計數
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
        /// 歸還資源
        /// 當使用者為0時 從記憶體釋放此資源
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
        /// 切換場景時的「總清場兜底功能」：把所有非常駐（IsPersistent == false）的場景資源強制清光。
        /// 正常情況下，物件池和腳本在切場前應該都會自己還完（RefCount == 0）；
        /// 如果這裡還有掃到 RefCount > 0，會印出黃字警告，幫你抓出是哪份資源「借了沒還」。
        /// </summary>
        public void ReleaseSceneAssets()
        {
            _tempReleaseKeys.Clear();
            
            // 1. 紀錄需要清理的資源Key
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
                    // 抓漏 代表還有資源在場上使用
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
        /// 把目前帳本裡的資源狀況，填入外部傳進來的 buffer 清單中（給 F1 除錯面板顯示用）。
        /// 由外部傳入 List 重複利用，而不是在這裡 new List 回傳，可以徹底避免產生 GC。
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