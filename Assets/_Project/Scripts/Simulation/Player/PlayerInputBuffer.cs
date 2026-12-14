namespace Project.Simulation.Player
{
    /// <summary>
    /// 可被預輸入緩衝記錄的動作指令類型
    /// </summary>
    public enum BufferedActionType : byte
    {
        None = 0,       // 無任何待消費的預輸入
        Dodge = 1,      // 閃避
        BasicAttack = 2,// 普攻
        SpeciaSkill = 3,// 技能
    }

    /// <summary>
    /// 純 C# 0 GC 預輸入緩衝器（預設 150ms 視窗）。
    ///
    /// 【核心設計原則】
    /// 1. 幀率無關的寬容度：對外以「秒數（float）」配置，內部依 60Hz 固定步長（GameSimulation.TickRate）
    ///    換算為邏輯 Tick 數。無論玩家在 30 / 60 / 144Hz 螢幕遊玩，預輸入的實際體感視窗都嚴格一致。
    /// 2. 單槽覆蓋、零 GC 配置：不使用 Queue 或 List 堆疊歷史按鍵，只用兩個基本欄位記錄最新一筆意圖，
    ///    戰鬥熱迴圈中完全不產生堆積配置（0 Allocation），同時避免舊指令積壓造成「莫名多砍一刀」的遲鈍感。
    /// 3. 標記為 `sealed`：明確封閉繼承，利於 C# JIT / IL2CPP 進行去虛擬化（Devirtualization）最佳化。
    /// </summary>
    public sealed class PlayerInputBuffer
    {
        // 緩衝視窗長度
        private readonly int _bufferTick;
        // 當前暫存的預輸入指令類型
        private BufferedActionType _bufferedAction;
        // 此筆預輸入的截止有效 Tick 編號
        private int _expireTick;

        /// <summary>
        /// 初始化預輸入緩衝器，將秒數視窗換算為固定邏輯 Tick 數。
        /// </summary>
        public PlayerInputBuffer(float bufferWindowSeconds = 0.15f)
        {
            // 依 60Hz 固定步長換算成邏輯 Tick 數（1s = 60 Ticks / 0.15s = 9 Ticks）
            _bufferTick = (int)(bufferWindowSeconds * GameSimulation.TickRate + 0.5f);

            // 保底防禦：即使外部傳入極小值或負數，至少保留 1 個 Tick 的有效視窗，防止按鍵瞬間失效。
            if(_bufferTick < 1) _bufferTick = 1;
        }

        /// <summary>
        /// 寫入一筆預輸入，新指令直接覆蓋舊指令（保留玩家最新意圖)
        /// </summary>
        public void Push(BufferedActionType action, int currentTick)
        {
            if(action == BufferedActionType.None) return;

            _bufferedAction = action;
            // 計算過期截止點：從寫入當下往後推算 _bufferTicks 個邏輯步
            _expireTick = currentTick + _bufferTick;
        }

        /// <summary>
        /// 嘗試消費指定的預期動作指令。
        /// 呼叫端（如狀態機或移動核心）在「當前狀態允許觸發某動作」的條件成立時呼叫此方法。
        /// </summary>
        public bool TryConsume(BufferedActionType expectedAction, int currentTick)
        {
            // 1. 指令不符時直接返回 false，且「不清空緩衝」，
            //    讓其他優先級或後續條件檢查仍有機會消費這筆預輸入。
            if(_bufferedAction == expectedAction) return false;

            // 2. 仍在有效視窗內：立即消費（歸零防止同一個按鍵被重複觸發兩次）並回傳成功
            if(currentTick <= _expireTick)
            {
                _bufferedAction = BufferedActionType.None;
                return true;
            }
            
            // 3. 指令雖吻合但已超過 150ms 寬容期：惰性清理（Lazy Cleanup）順手清空，避免後續重複比對
            _bufferedAction = BufferedActionType.None;
            return false;
        }

        /// <summary>
        /// 安全區切換或硬直重置時清空緩衝
        /// </summary>
        public void Clear()
        {
            _bufferedAction = BufferedActionType.None;
            _expireTick = 0;
        }
    }
}