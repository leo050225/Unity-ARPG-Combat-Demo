using System;
using System.Collections.Generic;
using UnityEngine;

namespace Project.Core.Events
{
    public static class EventBus
    {
        private static readonly List<Action> ClearAction = new List<Action>(64);

        /// <summary>
        /// 每個事件型別 T 獨立對應的靜態頻道
        /// </summary>
        private static class Channel<T> where T : struct
        {
            // 目前監聽
            private static readonly List<Action<T>> Listeners = new List<Action<T>>(8);
            // 延遲用
            private static readonly List<Action<T>> PendingAdd = new List<Action<T>>(4);
            private static readonly List<Action<T>> PendingRemove = new List<Action<T>>(4);
            private static bool _isPublishing;  // 鎖定 是否在派發事件

            static Channel()
            {
                ClearAction.Add(Clear);
            }

            /// <summary>
            /// 註冊監聽
            /// </summary>
            public static void AddListener(Action<T> listener)
            {
                // 目前鎖定 延遲註冊
                if(_isPublishing)
                {
                    
                    PendingRemove.Remove(listener);
                    if(!PendingAdd.Contains(listener))
                    {
                        PendingAdd.Add(listener);
                    }
                    return;
                }
                
                if(!Listeners.Contains(listener))
                {
                    Listeners.Add(listener);
                }
            }

            /// <summary>
            /// 移除監聽
            /// </summary>
            public static void RemoveListener(Action<T> listener)
            {
                // 目前鎖定 延遲移除
                if(_isPublishing)
                {
                    PendingAdd.Remove(listener);
                    if(!PendingRemove.Contains(listener))
                    {
                        PendingRemove.Add(listener);
                    }
                    return;
                }

                Listeners.Remove(listener);
            }

            /// <summary>
            /// 觸發所有監聽
            /// </summary>
            public static void Invoke(in T evt)
            {
                if(Listeners.Count == 0) return;

                _isPublishing = true;
                try
                {
                    for(int i = 0; i<Listeners.Count; i++)
                    {
                        try
                        {
                            Listeners[i]?.Invoke(evt);
                        }
                        catch(Exception e)
                        {
                            Debug.LogException(e);
                        }
                    }
                }
                finally
                {
                    _isPublishing = false;
                    // 結算所有延遲處理
                    FlushPendingChange();
                }
            }

            /// <summary>
            /// 結算延遲
            /// </summary>
            private static void FlushPendingChange()
            {
                if(PendingRemove.Count > 0)
                {
                    for(int i = 0; i<PendingRemove.Count; i++)
                    {
                        Listeners.Remove(PendingRemove[i]);
                    }
                    PendingRemove.Clear();
                }

                if(PendingAdd.Count > 0)
                {
                    for(int i = 0; i<PendingAdd.Count; i++)
                    {
                        if(!Listeners.Contains(PendingAdd[i]))
                        {
                            Listeners.Add(PendingAdd[i]);
                        }
                    }
                    PendingAdd.Clear();
                }
            }

            /// <summary>
            /// 清空所有監聽
            /// </summary>
            private static void Clear()
            {
                Listeners.Clear();
                PendingAdd.Clear();
                PendingRemove.Clear();
                _isPublishing = false;
            }
        }

        /// <summary>
        /// 訂閱型別為 T 的結構體事件
        /// </summary>
        public static void Subscribe<T>(Action<T> listener) where T : struct
        {
            if(listener == null) return;
            Channel<T>.AddListener(listener);
        }

        /// <summary>
        /// 取消訂閱型別為 T 的結構體事件
        /// </summary>
        public static void Unsubscribe<T>(Action<T> listener) where T : struct
        {
            if(listener == null) return;
            Channel<T>.RemoveListener(listener);
        }

        /// <summary>
        /// 廣播事件給所有已訂閱該型別的監聽
        /// </summary>
        public static void Publish<T>(in T evt) where T : struct
        {
            Channel<T>.Invoke(in evt);
        }

        /// <summary>
        /// 清空所有事件頻道的監聽
        /// </summary>
        public static void ClearAll()
        {
            for(int i = 0; i<ClearAction.Count; i++)
            {
                ClearAction[i]?.Invoke();
            }
        }
    }
}