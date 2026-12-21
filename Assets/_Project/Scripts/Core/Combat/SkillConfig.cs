using System;
using Project.Core.Events;
using UnityEngine;

namespace Project.Core.Combat
{
    public enum SkillMovementType : byte
    {
        DisplacementCurve = 0,  // 一般位移曲線＋Motion Warping（拳腿連段、震地、烈風掃踢、旋風踢）
        SafeTeleport = 1,       // 三步驟防卡牆瞬移＋SkipInterpolation（拳系瞬移）
        ObstacleCheckedDash = 2,// 帶 CapsuleCast 障礙檢核的高速突進（腿系 EX 隕落飛踢防穿柱）
    }

    public enum HitShapeType : byte
    {
        None = 0,
        SectorXZ = 1,   // 水平扇形 + Y 高度（拳擊連段、烈風掃踢）
        CylinderXZ = 2  // 水平圓形 + Y 高度（震地、旋風連環踢 AoE）
    }

    /// <summary>
    /// 依指定 TickRate 預先換算好的純數值時間軸（值型別、戰鬥熱路徑 0 GC 查表）。
    /// </summary>
    public readonly struct SkillTimelineTicks
    {
        public readonly int StartupEndTick;
        public readonly int ActiveEndTick;
        public readonly int BranchEndTick;
        public readonly int TotalTicks;
        public readonly int InvincibleStartTick;
        public readonly int InvincibleEndTick;
        public readonly int HitIntervalTicks;   // > 0 代表多段攻擊（如旋風連環踢）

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

        public SkillPhase EvaluatePhase(int elpsedTick)
        {
            if(elpsedTick < StartupEndTick) return SkillPhase.Startup;
            if(elpsedTick < ActiveEndTick) return SkillPhase.Active;
            if(elpsedTick < BranchEndTick) return SkillPhase.Branch;
            if(elpsedTick < TotalTicks) return SkillPhase.Recovery;
            return SkillPhase.None;
        }

        public bool IsInvincibleAt(int elapsedTick)
        {
            return InvincibleEndTick > InvincibleStartTick &&
                    elapsedTick >= InvincibleStartTick &&
                    elapsedTick < InvincibleEndTick;
        }
    }

    /// <summary>
    /// 秒數驅動的招式配置表（ScriptableObject）。
    /// 所有時間窗統一以秒（float）填寫，執行期依 GameSimulation.TickRate 自動換算成邏輯 Tick。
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
        public CancelTags branchCancelTags = CancelTags.DefaultBasic;
        public CancelTags recoveryCancelTags = CancelTags.Move | CancelTags.Dodge | CancelTags.Special | CancelTags.QuickSwap;
        public SkillConfig nextComboSkill;

        [Header("0 GC 幾何判定參數")]
        public HitShapeType hitShape = HitShapeType.SectorXZ;
        [Min(0.1f)] public float hitRadius = 2.6f;
        [Range(1f, 180f)] public float hitHalfAngleDeg = 60f;
        [Min(0.1f)] public float hitHeight = 2.2f;
        public float hitForwardOffset = 0.2f;
        [Tooltip("大於 0 表示多段判定（例如旋風連環踢每 0.12s 清空去重陣列再掃一次）")]
        [Min(0f)] public float hitIntervalSeconds = 0f;

        [Header("傷害、失衡與打擊感")]
        public float damgeMultiplier = 1.0f;
        public float dazeValue = 12f;
        public float knockbackDistance = 0.6f;
        [Min(0)] public int hitstopTicks = 3;

        [Header("位移曲線與 Motion Warping（Day 11–12 啟用）")]
        [Tooltip("X 軸 0~1 代表招式進度，Y 軸代表累計位移進度 0~1")]
        public SkillMovementType movementType = SkillMovementType.DisplacementCurve;
        [Tooltip("僅 movementType == SafeTeleport 時生效（拳系瞬移最大距離）")]
        [Min(0.5f)] public float teleportDistance = 6.5f;
        public AnimationCurve displacementCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        public float baseForwardDistance = 1.2f;
        public bool useMotionWarping = true;
        public float maxWarpDistance = 4.0f;
        public float stopDistanceFromTarget = 1.1f;

        [Header("表現層特效鍵（對應 Addressables VFX Group）")]
        public string hitVfxAssetKey = "Vfx_HitSpark_Test";
        public float hitVfxDuration = 0.4f;

        private int _cachedAnimHach;

        public int AnimatorStateHash
        {
            get
            {
                if(_cachedAnimHach == 0 && !string.IsNullOrEmpty(animatorStateName))
                {
                    _cachedAnimHach = Animator.StringToHash(animatorStateName);
                }
                return _cachedAnimHach;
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

        private static int SecondsToTicks(float seconds, int tickRate, int minTicks)
        {
            int ticks = Mathf.RoundToInt(seconds * tickRate);
            return ticks < minTicks ? minTicks : ticks;
        }
    }
}