namespace Project.Simulation.Player
{
    /// <summary>
    /// 可被預輸入緩衝記錄的動作指令類型
    /// </summary>
    public enum BufferedActionType : byte
    {
        None = 0,       // 空槽
        Dodge = 1,      // 閃避
        BasicAttack = 2,// 普攻
        SpeciaSkill = 3,// 技能 1
        Skill2 = 4,     // 技能 2
        ExSpecial = 5,  // 特殊技
    }

    /// <summary>
    /// 純 C# 0 GC 預輸入緩衝器（預設 150ms 視窗）
    /// </summary>
    public sealed class PlayerInputBuffer
    {
        // 緩衝視窗長度
        private readonly int _bufferTick;
        // 當前暫存的預輸入指令類型
        private BufferedActionType _bufferedAction;
        // 此筆預輸入的截止有效 Tick 編號
        private int _expireTick;

        public PlayerInputBuffer(float bufferWindowSeconds = 0.15f)
        {
            // 依 60Hz 固定步長換算成邏輯 Tick 數
            _bufferTick = (int)(bufferWindowSeconds * GameSimulation.TickRate + 0.5f);

            // 至少保留 1 個 Tick 的有效視窗，防止按鍵瞬間失效。
            if(_bufferTick < 1) _bufferTick = 1;
        }

        /// <summary>
        /// 寫入新的玩家按鍵操作
        /// </summary>
        public void Push(BufferedActionType action, int currentTick)
        {
            if(action == BufferedActionType.None) return;

            _bufferedAction = action;
            // 計算過期截止點：從寫入當下往後推算 _bufferTicks 個邏輯步
            _expireTick = currentTick + _bufferTick;
        }

        /// <summary>
        /// 依指定動作類型嘗試消費預輸入 判斷當下要執行的功能是否正確以及是否在時間內
        /// 設計上配合「由高到低優先級」依序詢問（例如狀態機先問 Dodge，再問 ExSpecial，最後問 BasicAttack）
        /// </summary>
        public bool TryConsume(BufferedActionType expectedAction, int currentTick)
        {
            // 1. 指令不符時直接返回 false，且「不清空緩衝」，讓其他優先級或後續條件檢查仍有機會消費這筆預輸入。
            if(_bufferedAction != expectedAction) return false;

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