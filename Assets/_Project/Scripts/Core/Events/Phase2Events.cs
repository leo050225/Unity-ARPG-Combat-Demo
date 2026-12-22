using System;
using Codice.CM.Common;
using UnityEngine;
using UnityEngine.LightTransport;

namespace Project.Core.Events
{
    /// <summary>
    /// 第一層：戰局流程狀態（控管獨立多時鐘、特寫與慢動作）
    /// </summary>
    public enum CombatFlowState : byte
    {
        Normal = 0,
        VitalView = 1,  // 極限閃避／迴避支援：敵方 0.2x、玩家 1.0x
        ParryClash = 2, // 招架彈刀拼刀特寫與大卡肉
        ChainSelect = 3 // Boss 破韌吃重擊後的連攜選角慢動作
    }
    
    /// <summary>
    /// >第二層：角色在場權狀態（將「在場權」與「輸入控制權」分離以實現合軸殘留）
    /// </summary>
    public enum CharacterPresenceState : byte
    {
        offField = 0,           // 離場待機隱藏
        OnField_Controlled = 1, // 當前主控（接收輸入與鏡頭焦點）
        OnField_Residual = 2,   // 合軸殘留（無敵/霸體播完當前招式後自動退場）
    }
    
    /// <summary>
    /// 第三層：角色動作 HFSM 具體子狀態
    /// </summary>
    public enum ActionStateId : byte
    {
        // Locomotion
        Idle = 0,
        Walk = 1,
        Run = 2,

        // Defense
        Dodge = 10,
        PerfectDodge = 11,
        DodgeCounter = 12,

        // Offense
        BasicAttack = 20,
        DashAttack = 21,
        SpecialSkill = 22,
        EX_Special = 23,

        // Assist / Tag
        QuickSwap = 30,
        DefensiveAssist = 31,
        EvasiveAssist = 32,
        ChainAttack = 33,

        // Hit / Dead
        LightHit = 40,
        HeavyKnockback = 41,
        Dead = 50,
    }

    public enum SkillPhase : byte
    {
        None = 0,
        Startup = 1,    // 前搖（蓄力與位移起步）
        Active = 2,     // 判定期（執行 0 GC 幾何掃描）
        Branch = 3,     // 派生／取消窗（依 CancelTags 消費 150ms 預輸入）
        Recovery = 4,   // 後搖（支援移動即時取消）
    }
    
    /// <summary>
    /// 招式允許被取消的行為位元遮罩（0 GC 位元運算）
    /// </summary>
    [Flags]
    public enum CancelTags : ushort
    {
        None = 0,
        Move = 1 << 0,
        BasicCombo = 1 << 1,
        Dodge = 1 << 2,
        Special = 1 << 3,
        EX_Special = 1 << 4,
        QuickSwap = 1 << 5,
        Assist = 1 << 6,

        DefaultBasic = BasicCombo | Dodge | Special | EX_Special | QuickSwap,
        All = 0xFFFF
    }

    /// <summary>
    /// 由 Simulation 層發出的 0 GC 特效播放請求。
    /// 邏輯層只需給出 Addressable Key、世界座標、旋轉與壽命，絕不直接引用粒子元件。
    /// </summary>
    public readonly struct PlayVfxEvent
    {
        public readonly string AssetKey;
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;
        public readonly float DurationSeconds;

        public PlayVfxEvent(string assetKey, Vector3 pos, Quaternion rot, float durationSeconds)
        {
            AssetKey = assetKey;
            Position = pos;
            Rotation = rot;
            DurationSeconds = durationSeconds;
        }
    }

    /// <summary>
    /// 第一層戰局流程狀態變更事件（供 URP VitalViewRendererFeature、音效與 VfxManager 訂閱）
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
    /// 第二層角色在場權變更事件（供 View 層控管顯示、淡出退場與鏡頭交接）
    /// </summary>
    public readonly struct CharacterPresenceChangedEvent
    {
        public readonly int CharacterEntityId;
        public readonly CharacterPresenceState PreviousState;
        public readonly CharacterPresenceState CurrentState;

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
    /// 戰鬥命中確認事件（供卡肉、微震屏、受擊閃白、音效與飄字訂閱）。
    /// </summary>
    public readonly struct CombatHitConfirmedEvent
    {
        public readonly int AttackInstanceId;
        public readonly int AttackerEntityId;
        public readonly int TargetEntityId;
        public readonly float Damge;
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
            Damge = damge;
            DazeValue = dazeValue;
            IsHeavyAttack = isHeavyAttack;
            HitstopTicks = hitstopTicks;
            HitPoint = hitPoint;
        }
    }

    /// <summary>
    /// 招式起手瞬間廣播（供 View 層安全觸發 Animator 狀態與出招音效）
    /// </summary>
    public readonly struct SkillStartedEvent
    {
        public readonly int CharacterEntityId;
        public readonly string SkillId;
        public readonly int AnimatorStateHash;
        public readonly ActionStateId ActionState;
        public readonly bool IsHeavyAttack;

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
    /// 拳系瞬移等閃避型技能觸發成功時廣播（Phase 3 用於清除 Boss 追蹤能量飛彈）
    /// </summary>
    public readonly struct EvadeSuccessEvent
    {
        public readonly int CharacterEntityId;
        public readonly Vector3 LandingPosition;

        public EvadeSuccessEvent(int characterEntityId, Vector3 landingPos)
        {
            CharacterEntityId = characterEntityId;
            LandingPosition = landingPos;
        }
    }

    /// <summary>
    /// 實戰無縫切人（QuickSwap）完成時廣播（供鏡頭交接、音效與 HUD 技能槽切換訂閱）
    /// </summary>
    public readonly struct SquadSwappedEvent
    {
        public readonly int OutgoingEntityId;
        public readonly int IncomingEntityId;
        public readonly int IncomingSlotIndex;
        public readonly Vector3 EntryPosition;

        public SquadSwappedEvent(
            int outgoingEntityId,
            int incomingEntityId,
            int incomingSlotindex,
            Vector3 entryPosition
        )
        {
            OutgoingEntityId = outgoingEntityId;
            IncomingEntityId = incomingEntityId;
            IncomingSlotIndex = incomingSlotindex;
            EntryPosition = entryPosition;
        }
    }
}