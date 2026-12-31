using System;
using Project.Core.Events;
using UnityEngine;

namespace Project.Core.Combat
{
    /// <summary>
    /// 招式執行期間的位移解算策略
    /// </summary>
    public enum SkillMovementType : byte
    {
        DisplacementCurve = 0,  // 標準曲線位移：依 AnimationCurve 採樣增量，並視開關搭配 Motion Warping 動態吸附敵人
        SafeTeleport = 1,       // 安全瞬移：執行防卡牆多步驟落點解算，並通知表現層 SkipInterpolation 防止高刷拉影
        ObstacleCheckedDash = 2,// 障礙偵測突進：高速位移前以 CapsuleCast 偵測牆體與掩體柱，防止穿模卡進障礙物）
    }

    /// <summary>
    /// 招式在 Active 判定期採用的純數學幾何掃描形狀
    /// </summary>
    public enum HitShapeType : byte
    {
        None = 0,       // 無攻擊判定（適用於純位移、瞬移或增益類技能)
        SectorXZ = 1,   // 水平扇形 + Y 高度（拳擊連段、烈風掃踢）
        CylinderXZ = 2  // 水平圓形 + Y 高度（震地、旋風連環踢 AoE）
    }

    /// <summary>
    /// 招式時間軸的 純整數 Tick 快照
    /// </summary>
    public readonly struct SkillTimelineTicks
    {
        public readonly int StartupEndTick;     // 前搖結束界線
        public readonly int ActiveEndTick;      // 判定結束界線
        public readonly int BranchEndTick;      // 派生窗結束界線
        public readonly int TotalTicks;         // 招式總長度
        public readonly int InvincibleStartTick;// 無敵幀起始 Tick（含）
        public readonly int InvincibleEndTick;  // 無敵幀結束 Tick（不含)
        public readonly int HitIntervalTicks;   // 多段攻擊重置去重表的間隔 Tick；0 表示單段攻擊，> 0 表示每隔 N Tick 可重新命中同一目標

        public SkillTimelineTicks(
            int startupTicks,
            int activeTicks,
            int branchTicks,
            int recoveryTicks,
            int invincibleStartTick,
            int invincibleEndTick,
            int hitIntervalTicks
        )
        {
            StartupEndTick = startupTicks;
            ActiveEndTick = StartupEndTick + activeTicks;
            BranchEndTick = ActiveEndTick + branchTicks;
            TotalTicks = BranchEndTick + recoveryTicks;
            InvincibleStartTick = invincibleStartTick;
            InvincibleEndTick = invincibleEndTick;
            HitIntervalTicks = hitIntervalTicks;
        }

        /// <summary>
        /// 依據招式已推進的 Tick 數，查表回傳當前所在的時間軸階段
        /// </summary>
        public SkillPhase EvaluatePhase(int elpsedTick)
        {
            if(elpsedTick < StartupEndTick) return SkillPhase.Startup;
            if(elpsedTick < ActiveEndTick) return SkillPhase.Active;
            if(elpsedTick < BranchEndTick) return SkillPhase.Branch;
            if(elpsedTick < TotalTicks) return SkillPhase.Recovery;
            return SkillPhase.None;
        }

        /// <summary>
        /// 判斷角色在指定 Tick 是否處於該招式賦予的無敵幀區間內
        /// 先 End > Start 確保有效
        /// </summary>
        public bool IsInvincibleAt(int elapsedTick)
        {
            return InvincibleEndTick > InvincibleStartTick &&
                    elapsedTick >= InvincibleStartTick &&
                    elapsedTick < InvincibleEndTick;
        }
    }

    /// <summary>
    /// 數據驅動的單一招式配置資產
    /// </summary>
    [CreateAssetMenu(fileName = "Skill_New", menuName = "Project/Combat/Skill Config")]
    public sealed class SkillConfig : ScriptableObject
    {
        [Header("基礎識別")]
        public string skillId = "Fist_N1";
        public ActionStateId actionStateId = ActionStateId.BasicAttack;
        public string animatorStateName = "Attack_N1";
        public bool isHeavyAttack = false;

        [Header("招式時間軸切片（統一以秒數配置）")]
        [Min(0f)] public float startupSeconds = 0.12f;
        [Min(0.01f)] public float activeSeconds = 0.1f;
        [Min(0f)] public float branchSeconds = 0.18f;
        [Min(0f)] public float recoverySeconds = 0.2f;

        [Header("無敵幀時間區間（秒，相對於出招起點）")]
        [Min(0f)] public float invincibleStartSeconds = 0f;
        [Min(0f)] public float invincibleEndSeconds = 0f;

        [Header("取消規則與連段派生")]
        // 派生窗期間允許用來打斷本招的操作位元遮罩
        public CancelTags branchCancelTags = CancelTags.DefaultBasic;
        // 後搖期間允許打斷本招的操作位元遮罩
        public CancelTags recoveryCancelTags = CancelTags.Move | CancelTags.Dodge | CancelTags.Special | CancelTags.QuickSwap;
        // 單向鏈結指向下一段普攻資產
        public SkillConfig nextComboSkill;

        [Header("0 GC 幾何判定參數")]
        public HitShapeType hitShape = HitShapeType.SectorXZ;
        [Min(0.1f)] public float hitRadius = 2.6f;
        [Range(1f, 180f)] public float hitHalfAngleDeg = 60f;
        [Min(0.1f)] public float hitHeight = 2.2f;
        public float hitForwardOffset = 0.2f;                   // 判定中心沿角色正前方的偏移量（公尺，可為負值往身後拉）
        [Tooltip("大於 0 表示多段判定（例如旋風連環踢每 0.12s 清空去重陣列再掃一次）")]
        [Min(0f)] public float hitIntervalSeconds = 0f;         // 多段攻擊的命中重置週期（秒）；0 表示整個 Active 期間對同目標僅命中一次

        [Header("傷害、失衡與打擊感")]  
        public float damgeMultiplier = 1.0f;    // 招式傷害倍率（乘上角色基礎攻擊力計算最終傷害）
        public float dazeValue = 12f;           // 命中時對目標累積的失衡／削韌值
        public float knockbackDistance = 0.6f;  // 命中時對目標施加的擊退距離（公尺)
        [Min(0)] public int hitstopTicks = 3;   // 命中瞬間觸發的局部頓幀（卡肉）邏輯 Tick 數

        [Header("位移曲線與 Motion Warping（Day 11–12 啟用）")]
        [Tooltip("X 軸 0~1 代表招式進度，Y 軸代表累計位移進度 0~1")]
        public SkillMovementType movementType = SkillMovementType.DisplacementCurve;    // 本招使用的位移解算器類型
        [Tooltip("僅 movementType == SafeTeleport 時生效（拳系瞬移最大距離）")]
        [Min(0.5f)] public float teleportDistance = 6.5f;                               // 瞬移類技能的目標最大躍遷距離
        public AnimationCurve displacementCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);// 歸一化累計位移曲線：透過相鄰兩 Tick 的 Y 差值決定本 Tick 推進比例
        public float baseForwardDistance = 1.2f;                                        // 無目標可吸附時的預設基礎前進總距離（公尺）
        public bool useMotionWarping = true;                                            // 是否啟用動態索敵位移縮放（自動拉近或煞車，避免打空或穿過敵人）
        public float maxWarpDistance = 4.0f;                                            // Motion Warping 允許拉長追蹤的最大距離上限（公尺）
        public float stopDistanceFromTarget = 1.1f;                                     // Motion Warping 煞車留白距離：停在目標身前此距離處，防止模型重疊穿模

        [Header("表現層特效鍵（對應 Addressables VFX Group）")] 
        public string hitVfxAssetKey = "Vfx_HitSpark_Test"; // 命中時透過 PlayVfxEvent 請求播放的 Addressables 特效鍵名
        public float hitVfxDuration = 0.4f;                 // 命中特效的存活秒數（供 VfxManager 輪詢回收用）

        // 執行期快取的 Animator 狀態整數雜湊（不序列化，避免熱路徑重複執行 Animator.StringToHash）
        private int _cachedAnimHash;

        /// <summary>
        /// Unity 編輯器回呼：在 Inspector 修改任何欄位時自動清零雜湊快取，
        /// 確保熱調 animatorStateName 後下一次存取能立刻算出新的 Hash，而不必重啟 Unity。
        /// </summary>
        private void OnValidate()
        {
            _cachedAnimHash = 0;
        }

        /// <summary>
        /// 延遲初始化並回傳 Animator 狀態整數 Hash
        /// </summary>
        public int AnimatorStateHash
        {
            get
            {
                if(_cachedAnimHash == 0 && !string.IsNullOrEmpty(animatorStateName))
                {
                    _cachedAnimHash = Animator.StringToHash(animatorStateName);
                }
                return _cachedAnimHash;
            }
        }

        /// <summary>
        /// 將秒數設定依傳入的固定邏輯頻率換算為精準 Tick 區間
        /// </summary>
        public SkillTimelineTicks BuildTimeline(int tickRate)
        {
            int startup = SecondsToTicks(startupSeconds, tickRate, 0);
            int active = SecondsToTicks(activeSeconds, tickRate, 1);
            int branch = SecondsToTicks(branchSeconds, tickRate, 0);
            int recovery = SecondsToTicks(recoverySeconds, tickRate, 0);
            int invStart = SecondsToTicks(invincibleStartSeconds, tickRate, 0);
            int invEnd = SecondsToTicks(invincibleEndSeconds, tickRate, 0);
            int interval = hitIntervalSeconds > 0.001f
                            ? SecondsToTicks(hitIntervalSeconds, tickRate, 1)
                            : 0;

            return new SkillTimelineTicks(startup, active, branch, recovery, invStart, invEnd, interval);
        }

        /// <summary>
        /// 將秒數四捨五入換算為邏輯 Tick 數，並套用最小值下限保護
        /// </summary>
        private static int SecondsToTicks(float seconds, int tickRate, int minTicks)
        {
            int ticks = Mathf.RoundToInt(seconds * tickRate);
            return ticks < minTicks ? minTicks : ticks;
        }
    }
}