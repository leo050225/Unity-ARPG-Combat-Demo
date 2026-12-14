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
            private static readonly List<Action<T>> Listeners = new List<Action<T>>(8);
            private static readonly List<Action<T>> PendingAdd = new List<Action<T>>(4);
            private static readonly List<Action<T>> PendingRemove = new List<Action<T>>(4);
            private static bool _isPublishing;

            static Channel()
            {
                ClearAction.Add(Clear);
            }

            public static void AddListener(Action<T> listener)
            {
                if(_isPublishing)
                {
                    // 派發期間延遲加入，避免修改正在遍歷的集合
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

            public static void RemoveListener(Action<T> listener)
            {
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
                    FlushPendingChange();
                }
            }

            /// <summary>
            /// 廣播期間累積的延遲移除與延遲加入請求一次性套用到 Listeners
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
            /// 清空此頻道的所有監聽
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