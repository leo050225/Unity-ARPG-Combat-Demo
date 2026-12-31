using System;
using UnityEngine;

namespace Project.Core.Events
{
    /// <summary>
    /// 狀態機第一層 全域戰局流程狀態
    /// 負責統管整場戰鬥的宏觀節奏、特寫演繹與獨立多時鐘倍率，而不干擾個別角色的招式邏輯
    /// </summary>
    public enum CombatFlowState : byte
    {
        Normal = 0,     // 常規即時戰鬥
        VitalView = 1,  // 極限閃避／迴避支援觸發的時空斷裂
        ParryClash = 2, // 招架彈刀拼刀狀態
        ChainSelect = 3 // Boss 失衡破韌後吃重擊觸發的連攜選角慢動作
    }
    
    /// <summary>
    /// 狀態機第二層 角色在場權狀態
    /// 負責處理角色是否在場上、角色是否接受玩家輸入，實現切人合軸
    /// </summary>
    public enum CharacterPresenceState : byte
    {
        OffField = 0,           // 離場待機隱藏
        OnField_Controlled = 1, // 當前主控（接收輸入與鏡頭焦點）
        OnField_Residual = 2,   // 合軸殘留（無敵/霸體播完當前招式後自動退場）
    }
    
    /// <summary>
    /// 狀態機第三層 角色動作 HFSM 具體子狀態
    /// 依功能區塊預留編號間距
    /// </summary>
    public enum ActionStateId : byte
    {
        // 移動
        Idle = 0,
        Walk = 1,
        Run = 2,

        // 防禦 閃避
        Dodge = 10,         // 普通閃避
        PerfectDodge = 11,  // 極限閃避
        DodgeCounter = 12,  // 閃避反擊

        // 進攻招式
        BasicAttack = 20,   // 普攻連段
        DashAttack = 21,    // 衝刺攻擊
        SpecialSkill = 22,  // 一般特殊技
        EX_Special = 23,    // 強化特殊技

        // 切換／支援協同層
        QuickSwap = 30,         // 主動無縫切人
        DefensiveAssist = 31,   // 黃光招架支援（彈刀切人）
        EvasiveAssist = 32,     // 紅／黃光迴避支援（極限閃避切人）
        ChainAttack = 33,       // 破韌連攜技

        // Hit / Dead
        LightHit = 40,          // 輕受擊硬直
        HeavyKnockback = 41,    // 重擊飛／擊倒
        Dead = 50,              // 陣亡（最高優先級，不可被其他動作打斷）
    }
    
    /// <summary>
    /// 單一招式內部的四段時間軸
    /// 決定招式何時蓄力、何時掃描命中、何時開放連段／閃避取消
    /// </summary>
    public enum SkillPhase : byte
    {
        None = 0,       // 未處於任何招式中
        Startup = 1,    // 前搖 起手蓄力與位移啟動，尚未產生攻擊判定
        Active = 2,     // 判定期 執行幾何範圍掃描並觸發命中結算
        Branch = 3,     // 派生／取消窗 檢查 CancelTags 消費預輸入（銜接下一段連段、技能或閃避）
        Recovery = 4,   // 後搖 收招動作，開放直接以移動輸入取消以提升手感
    }
    
    /// <summary>
    /// 招式取消權限的位元遮罩
    /// 透過位元運算（如 (allowed &amp; CancelTags.Dodge) != 0）在 O(1) 時間、0 GC 下完成多條件取消判斷
    /// </summary>
    [Flags]
    public enum CancelTags : ushort
    {
        None = 0,               // 不可被任何操作打斷
        Move = 1 << 0,          // 允許移動輸入取消（常用於後搖收招）
        BasicCombo = 1 << 1,    // 允許銜接下一段普攻連段
        Dodge = 1 << 2,         // 允許閃避強制取消
        Special = 1 << 3,       // 允許一般特殊技取消
        EX_Special = 1 << 4,    // 允許 EX 強化技取消
        QuickSwap = 1 << 5,     // 允許切人（合軸）取消
        Assist = 1 << 6,        // 允許支援技取消

        // 常用組合預設 普攻派生窗預設開放連段、閃避、技能與切人
        DefaultBasic = BasicCombo | Dodge | Special | EX_Special | QuickSwap,
        // 全開放遮罩
        All = 0xFFFF
    }

    /// <summary>
    ///【跨層事件】
    /// 邏輯層向表現層發出的特效播放請求
    /// 透過字串 Key 與空間座標解耦，讓純 C# 的 Simulation 層完全不需引用粒子或 GameObject 元件
    /// 由 View 層的 VfxManager 訂閱並從物件池取出對應特效播放
    /// </summary>
    public readonly struct PlayVfxEvent
    {
        public readonly string AssetKey;        // Addressables 特效資源 Key
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly float DurationSeconds;  // 特效預計存活秒數

        public PlayVfxEvent(string assetKey, Vector3 pos, Quaternion rot, float durationSeconds)
        {
            AssetKey = assetKey;
            Position = pos;
            Rotation = rot;
            DurationSeconds = durationSeconds;
        }
    }

    /// <summary>
    ///【跨層事件】
    /// 第一層戰局流程狀態改變時廣播
    /// 攜帶三條獨立時鐘倍率（不改全域 Time.timeScale），供後處理、特效池、動畫與音效系統各自套用對應流速
    /// </summary>
    public readonly struct CombatFlowChangedEvent
    {
        public readonly CombatFlowState PreviousState;
        public readonly CombatFlowState CurrentState;
        public readonly float PlayerTimeScale;
        public readonly float EnemyTimeScale;
        public readonly float VfxTimeScale;

        public CombatFlowChangedEvent(
            CombatFlowState prev,
            CombatFlowState curr,
            float playerTimeScale,
            float enemyTimeScale,
            float vfxTimeScale
        )
        {
            PreviousState = prev;
            CurrentState = curr;
            PlayerTimeScale = playerTimeScale;
            EnemyTimeScale = enemyTimeScale;
            VfxTimeScale = vfxTimeScale;
        }
    }

    /// <summary>
    ///【跨層事件】
    /// 第二層角色在場權狀態切換時廣播
    /// 供對應的 PlayerViewController 控制角色模型顯隱、CharacterController 開關以及殘留退場消散特效
    /// </summary>
    public readonly struct CharacterPresenceChangedEvent
    {
        public readonly int CharacterEntityId;                  // 發生狀態變化的角色實體 ID
        public readonly CharacterPresenceState PreviousState;   // 原本的在場權狀態
        public readonly CharacterPresenceState CurrentState;    // 新的在場權狀態

        public CharacterPresenceChangedEvent(
            int entityId,
            CharacterPresenceState prev,
            CharacterPresenceState curr
        )
        {
            CharacterEntityId = entityId;
            PreviousState = prev;
            CurrentState = curr;
        }
    }

    /// <summary>
    ///【跨層事件】
    /// 攻擊幾何判定命中目標並通過防重複檢核後廣播
    /// 作為所有「打擊感回饋」的統一入口：卡肉（Hitstop）、震屏、受擊閃白、音效、飄字與失衡條都訂閱此事件
    /// </summary>
    public readonly struct CombatHitConfirmedEvent
    {
        public readonly int AttackInstanceId;
        public readonly int AttackerEntityId;
        public readonly int TargetEntityId;
        public readonly float Damage;
        public readonly float DazeValue;
        public readonly bool IsHeavyAttack;
        public readonly int HitstopTicks;
        public readonly Vector3 HitPoint;

        public CombatHitConfirmedEvent(
            int attackInstanceId,
            int attackerEntityId,
            int targetEntityId,
            float damge,
            float dazeValue,
            bool isHeavyAttack,
            int hitstopTicks,
            Vector3 hitPoint
        )
        {
            AttackInstanceId = attackInstanceId;
            AttackerEntityId = attackerEntityId;
            TargetEntityId = targetEntityId;
            Damage = damge;
            DazeValue = dazeValue;
            IsHeavyAttack = isHeavyAttack;
            HitstopTicks = hitstopTicks;
            HitPoint = hitPoint;
        }
    }

    /// <summary>
    ///【跨層事件】
    /// 角色正式進入某一招式的第一幀（Startup 開始）時廣播
    /// 供表現層依據預先算好的 AnimatorStateHash 直接 CrossFade 播動作並播放出招音效
    /// </summary>
    public readonly struct SkillStartedEvent
    {
        public readonly int CharacterEntityId;      // 出招角色的實體 ID
        public readonly string SkillId;             // 招式文字識別碼
        public readonly int AnimatorStateHash;      // Animator 狀態雜湊值
        public readonly ActionStateId ActionState;  // 該招式歸屬的第三層動作分類
        public readonly bool IsHeavyAttack;         // 是否標記為重擊招式

        public SkillStartedEvent(
            int characterEntityId,
            string skillId,
            int animatorStateHash,
            ActionStateId actionState,
            bool isHeavyAttack
        )
        {
            CharacterEntityId = characterEntityId;
            SkillId = skillId;
            AnimatorStateHash = animatorStateHash;
            ActionState = actionState;
            IsHeavyAttack = isHeavyAttack;
        }
    }

    /// <summary>
    ///【跨層事件】
    /// 瞬移類或閃避類技能成功脫離危險時廣播
    /// 供表現層播閃避成功回饋，亦預留給敵方飛彈系統監聽以清除追蹤自身的投射物
    /// </summary>
    public readonly struct EvadeSuccessEvent
    {
        public readonly int CharacterEntityId;      // 觸發閃避成功的角色 ID
        public readonly Vector3 LandingPosition;    // 閃避或瞬移後的最終落點世界座標

        public EvadeSuccessEvent(int characterEntityId, Vector3 landingPos)
        {
            CharacterEntityId = characterEntityId;
            LandingPosition = landingPos;
        }
    }

    /// <summary>
    ///【跨層事件】小隊實戰無縫切人 完成後廣播
    /// 供攝影機切換跟隨目標、播放切人音效與更新 HUD 當前主控槽位
    /// </summary>
    public readonly struct SquadSwappedEvent
    {
        public readonly int OutgoingEntityId;   // 交出控制權的舊主控角色 ID
        public readonly int IncomingEntityId;   // 新接管控制權的角色 ID
        public readonly int IncomingSlotIndex;  // 新主控角色在小隊中的槽位索引
        public readonly Vector3 EntryPosition;  // 新角色經防卡牆解算後的安全入場世界座標

        public SquadSwappedEvent(
            int outgoingEntityId,
            int incomingEntityId,
            int incomingSlotIndex,
            Vector3 entryPosition
        )
        {
            OutgoingEntityId = outgoingEntityId;
            IncomingEntityId = incomingEntityId;
            IncomingSlotIndex = incomingSlotIndex;
            EntryPosition = entryPosition;
        }
    }
}