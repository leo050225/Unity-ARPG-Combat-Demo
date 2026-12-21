using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Project.Core.Combat;
using Project.Core.Events;
using Project.Simulation.Player;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using UnityEngine.TextCore.Text;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 嚴格狀態優先級仲裁表：
    /// Dead > AssistEntry/ChainAttack > Dodge/PerfectDodge > HeavyKnockback > EX_Special/Counter > Basic > Locomotion
    /// </summary>
    public static class ActionPriotityTable
    {
        public static int GetPriority(ActionStateId state)
        {
            switch(state)
            {
                case ActionStateId.Dead:
                    return 100;
                case ActionStateId.DefensiveAssist:
                case ActionStateId.EvasiveAssist:
                case ActionStateId.ChainAttack:
                case ActionStateId.QuickSwap:
                    return 90;
                case ActionStateId.Dodge:
                case ActionStateId.PerfectDodge:
                    return 80;
                case ActionStateId.HeavyKnockback:
                    return 70;
                case ActionStateId.EX_Special:
                case ActionStateId.DodgeCounter:
                case ActionStateId.SpecialSkill:
                    return 60;
                case ActionStateId.BasicAttack:
                case ActionStateId.DashAttack:
                    return 40;
                case ActionStateId.LightHit:
                    return 20;
                default:
                    return 10;
            }
        }
    }

    /// <summary>
    /// 單次 60Hz 戰鬥 Tick 回傳給移動層的 0 GC 指令包裹
    /// </summary>
    public struct SkillTickResult
    {
        public bool TriggeredDodge;
        public bool HasRotationOverride;
        public Quaternion OverrideRotation;
        public Vector3 HorizontalDisplacement;
        public bool TriggerTeleport;
        public Vector3 TeleportPosition;
    }

    /// <summary>
    /// 第二層（在場權）與第三層（動作 HFSM）核心實作。
    /// 驅動招式四段時間軸切片（Startup -> Active -> Branch -> Recovery）、CancelTags 消費 150ms 輸入緩衝、
    /// 0 GC 幾何判定掃描，以及 OnField_Residual 合軸殘留收招。
    /// </summary>
    public sealed class CharacterActionHFSM
    {
        private static int _globalAttackInstanceCounter = 1;

        public int CharacterEntityId {get;}
        public CharacterPresenceState Presensce {get; private set;} = CharacterPresenceState.OnField_Controlled;
        public ActionStateId CurrentAction {get; private set;} = ActionStateId.Idle;
        public CharacterLoaddoutConfig CurrentLoadout {get; private set;}
        public SkillConfig CurrentSkill {get; private set;}
        public SkillPhase CurrentPhase {get; private set;} = SkillPhase.None;
        public int SkillElapsedTicks {get; private set;}
        public SkillTimelineTicks CurrentTimeline {get; private set;}

        public bool IsInSkillAction => CurrentSkill != null;

        public bool IsInvincible => Presensce == CharacterPresenceState.OnField_Residual || 
                (CurrentSkill != null && CurrentTimeline.IsInvincibleAt(SkillElapsedTicks));

        public float NormalizedSkillTime =>
            CurrentSkill != null && CurrentTimeline.TotalTicks > 0
                ? Mathf.Clamp01((float)SkillElapsedTicks / CurrentTimeline.TotalTicks)
                : 0f;

        private readonly PlayerInputBuffer _inputBuffer;
        private readonly HitDedupBuffer _dedupBuffer = new HitDedupBuffer(32);
        private readonly ICombatTarget[] _hitScratch = new ICombatTarget[32];
        private readonly MotionWarpingSolver _warpSolver = new MotionWarpingSolver();

        private SkillConfig _defaultBasicStart;
        private SkillConfig _defaultSkill1;
        private SkillConfig _defaultSkill2;
        private SkillConfig _defaultExSpecial;
        private float _baseAttackPower = 100f;

        private int _multiHitTickCounter;
        private bool _debugDrawnThisActiveWindow;
        private bool _hasTeleportedThisSkill;

        public CharacterActionHFSM(int chraracterEntity, float inputBufferSconds = 0.15f)
        {
            CharacterEntityId = chraracterEntity;
            _inputBuffer = new PlayerInputBuffer(inputBufferSconds);
        }

        public void ConfigureCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            _warpSolver.SetCollisionMasks(obstacleMask, groundMask);
        }

        public void BindLoadout(CharacterLoaddoutConfig loadout)
        {
            CurrentLoadout = loadout;
            if(loadout == null)
            {
                _defaultBasicStart = null;
                _defaultSkill1 = null;
                _defaultSkill2 = null;
                _defaultExSpecial = null;
                return;
            }

            _baseAttackPower = loadout.baseAttackPower;
            _defaultBasicStart = loadout.basicAttackStart;
            _defaultSkill1 = loadout.skill1;
            _defaultSkill2 = loadout.skill2;
            _defaultExSpecial = loadout.exSpecialSkill;

            // 切換職業配置時清空當前招式與緩衝，避免跨職連段錯亂
            CancelCurrentSkillTo(ActionStateId.Idle);
            _inputBuffer.Clear();
        }

        /// <summary>
        /// 設定當前角色的普攻起手與特殊技配置（切換拳／腿雙職時呼叫）
        /// </summary>
        public void BindDefaultSkills(SkillConfig basicStart, SkillConfig speciaSkill)
        {
            _defaultBasicStart = basicStart;
            _defaultExSpecial = speciaSkill;
        }

        /// <summary>
        /// 切換第二層在場權狀態（合軸切人時將舊角切為 OnField_Residual）
        /// </summary>
        public void SetPresence(CharacterPresenceState nextPresence)
        {
            if(Presensce == nextPresence) return;

            CharacterPresenceState prev = Presensce;
            Presensce = nextPresence;

            if(nextPresence != CharacterPresenceState.OnField_Controlled)
            {
                _inputBuffer.Clear();
            }

            if(nextPresence == CharacterPresenceState.OnField_Residual && CurrentSkill == null)
            {
                Presensce = CharacterPresenceState.offField;   
            }

            EventBus.Publish(new CharacterPresenceChangedEvent(CharacterEntityId, prev, Presensce));
        }


        public void PushInput(BufferedActionType action, int currentTick, WorldZoneType zone)
        {
            if(zone == WorldZoneType.Lobby || Presensce != CharacterPresenceState.OnField_Controlled)
            {
                return;
            }

            _inputBuffer.Push(action, currentTick);
        }

        public void ClearInputBuffer() => _inputBuffer.Clear();

        public void CancelCurrentSkillTo(ActionStateId externalState)
        {
            CurrentSkill = null;
            CurrentPhase = SkillPhase.None;
            SkillElapsedTicks = 0;
            CurrentAction = externalState;
        }

        /// <summary>
        /// 每個 60Hz 邏輯 Tick 推進招式時間軸、採樣位移曲線／執行安全瞬移、執行 Active 幾何掃描與取消消費。
        /// </summary>
        public SkillTickResult Tick(
            int currentTick,
            WorldZoneType zone,
            bool hasMoveInput,
            bool canDodgeNow,
            Vector3 casterGroundPos,
            Vector3 desiredForwardXZ,
            ILockableTarget lockedTarget,
            IReadOnlyList<ICombatTarget> combatTargets)
        {
            var result = default(SkillTickResult);

            if(Presensce == CharacterPresenceState.offField) return result;

            if(zone == WorldZoneType.Lobby)
            {
                if(CurrentSkill != null)
                {
                    CancelCurrentSkillTo(ActionStateId.Idle);
                    _inputBuffer.Clear();
                    return result;
                }
            }

            // 1. 非招式狀態：嘗試消費緩衝起手
            if(CurrentSkill == null)
            {
                if(Presensce != CharacterPresenceState.OnField_Controlled) return result;

                TryConsumeStartFromLocomotion(
                    currentTick, canDodgeNow, casterGroundPos, desiredForwardXZ, lockedTarget, combatTargets, ref result
                );
                return result;
            }

            // 2. 推進當前招式時間軸階段
            CurrentPhase = CurrentTimeline.EvaluatePhase(SkillElapsedTicks);

            // 3. 高優先級 0ms 閃避中斷（前搖／判定期允許閃避取消普攻與一般技能）
            if(Presensce == CharacterPresenceState.OnField_Controlled &&
                canDodgeNow &&
                (CurrentPhase == SkillPhase.Startup || CurrentPhase == SkillPhase.Active) &&
                ActionPriotityTable.GetPriority(ActionStateId.Dodge) > ActionPriotityTable.GetPriority(CurrentAction) &&
                _inputBuffer.TryConsume(BufferedActionType.Dodge, currentTick))
            {
                CancelCurrentSkillTo(ActionStateId.Dodge);
                result.TriggeredDodge = true;
                return result;
            }

            // 4. 處理三步驟防卡牆瞬移（於進入 Active 首 Tick 觸發瞬移並廣播 EvadeSuccessEvent）
            if(CurrentSkill.movementType == SkillMovementType.SafeTeleport &&
                CurrentPhase == SkillPhase.Active &&
                !_hasTeleportedThisSkill)
            {
                _hasTeleportedThisSkill = true;
                Vector3 safePos = _warpSolver.SolveSafeTeleport(casterGroundPos, CurrentSkill.teleportDistance);
                result.TriggerTeleport = true;
                result.TeleportPosition = safePos;

                EventBus.Publish(new EvadeSuccessEvent(CharacterEntityId, safePos));

                // 瞬移落地點即時執行一次判定（若該招設有震盪波等判定區）
                casterGroundPos = safePos;
            }
            else if(CurrentSkill.movementType != SkillMovementType.SafeTeleport)
            {
                // 位移曲線與 EX 飛踢防穿柱步進
                float nextNorm = CurrentTimeline.TotalTicks > 0
                    ? (float)(SkillElapsedTicks + 1) / CurrentTimeline.TotalTicks
                    : 1f;
                result.HorizontalDisplacement = _warpSolver.EvaluateStep(CurrentSkill, casterGroundPos, nextNorm);
            }

            // 5. Active 判定期：執行 0 GC 幾何掃描
            if(CurrentPhase == SkillPhase.Active && CurrentSkill.hitShape != HitShapeType.None)
            {
                Vector3 scanForward = result.HasRotationOverride
                    ? (result.OverrideRotation * Vector3.forward)
                    : desiredForwardXZ;
                ExecuteActiveHitScan(casterGroundPos, scanForward, _baseAttackPower,combatTargets);
            }

            // 6. Branch / Recovery 階段：消費 CancelTags 派生與後搖移動取消
            if(Presensce == CharacterPresenceState.OnField_Controlled)
            {
                if(CurrentPhase == SkillPhase.Branch)
                {
                    if(TryConsumeCancel(
                            currentTick, CurrentSkill.branchCancelTags, hasMoveInput, canDodgeNow,
                            casterGroundPos, desiredForwardXZ, lockedTarget, combatTargets, ref result
                    ))
                    {
                        return result;
                    }
                }
                else if(CurrentPhase == SkillPhase.Recovery)
                {
                    if(TryConsumeCancel(
                        currentTick, CurrentSkill.recoveryCancelTags, hasMoveInput, canDodgeNow,
                        casterGroundPos, desiredForwardXZ, lockedTarget, combatTargets, ref result
                    ))
                    {
                        return result;
                    }
                }
            }

            // 7. 推進 Tick，檢查收招
            SkillElapsedTicks++;
            if(SkillElapsedTicks >= CurrentTimeline.TotalTicks)
            {
                FinishCurrentSkill();
            }

            return result;
        }

        private void TryConsumeStartFromLocomotion(
            int currentTick,
            bool canDodgeNow,
            Vector3 casterPos,
            Vector3 desiredFwdXZ,
            ILockableTarget lockedTarget,
            IReadOnlyList<ICombatTarget> combatTargets,
            ref SkillTickResult result
        )
        {
            if(canDodgeNow && _inputBuffer.TryConsume(BufferedActionType.Dodge, currentTick))
            {
                result.TriggeredDodge = true;
                return;
            }

            if(_defaultExSpecial != null && _inputBuffer.TryConsume(BufferedActionType.ExSpecial, currentTick))
            {
                EnterSkillInternal(_defaultExSpecial, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return;
            }

            if(_defaultSkill2 != null && _inputBuffer.TryConsume(BufferedActionType.Skill2, currentTick))
            {
                EnterSkillInternal(_defaultSkill2, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return;
            }

            if(_defaultSkill1 != null && _inputBuffer.TryConsume(BufferedActionType.SpeciaSkill, currentTick))
            {
                EnterSkillInternal(_defaultSkill1, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return;
            }

            if(_defaultBasicStart != null && _inputBuffer.TryConsume(BufferedActionType.BasicAttack, currentTick))
            {
                EnterSkillInternal(_defaultBasicStart, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
            }
        }

        private bool TryConsumeCancel(
            int currentTick,
            CancelTags allowedTags,
            bool hasMoveInput,
            bool canDodgeNow,
            Vector3 casterPos,
            Vector3 desiredFwdXZ,
            ILockableTarget lockedTarget,
            IReadOnlyList<ICombatTarget> combatTargets,
            ref SkillTickResult result
        )
        {

            if(canDodgeNow &&
                (allowedTags & CancelTags.Dodge) != 0 &&
                _inputBuffer.TryConsume(BufferedActionType.Dodge, currentTick))
            {
                CancelCurrentSkillTo(ActionStateId.Dodge);
                result.TriggeredDodge = true;
                return true;
            }

            if((allowedTags & CancelTags.EX_Special) != 0 &&
                _defaultExSpecial != null &&
                _inputBuffer.TryConsume(BufferedActionType.ExSpecial, currentTick)   
            )
            {
                EnterSkillInternal(_defaultExSpecial, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return true;    
            }

            if((allowedTags & CancelTags.Special) != 0)
            {
                if(_defaultSkill2 != null && _inputBuffer.TryConsume(BufferedActionType.Skill2, currentTick))
                {
                    EnterSkillInternal(_defaultSkill2, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                    return true;
                }

                if(_defaultSkill1 != null && _inputBuffer.TryConsume(BufferedActionType.SpeciaSkill, currentTick))
                {
                    EnterSkillInternal(_defaultExSpecial, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                    return  true;
                }
            }

            if((allowedTags & CancelTags.BasicCombo) != 0 &&
                _inputBuffer.TryConsume(BufferedActionType.BasicAttack, currentTick))
            {
                SkillConfig nextSkill = CurrentSkill.nextComboSkill != null
                    ? CurrentSkill.nextComboSkill
                    : _defaultBasicStart;

                if(nextSkill != null)
                {
                    EnterSkillInternal(nextSkill, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                    return true;
                }
            }

            if((allowedTags & CancelTags.Move) != 0 && hasMoveInput)
            {
                CancelCurrentSkillTo(ActionStateId.Walk);
                return true;
            }
            return false;
        }
        
        private void EnterSkillInternal(
            SkillConfig skill,
            Vector3 casterPos,
            Vector3 desiredFwdXZ,
            ILockableTarget lockedTarget,
            IReadOnlyList<ICombatTarget> combatTargets,
            ref SkillTickResult result
        )
        {
            CurrentSkill = skill;
            CurrentAction = skill.actionStateId;
            CurrentTimeline = skill.BuildTimeline(GameSimulation.TickRate);
            SkillElapsedTicks = 0;
            CurrentPhase = CurrentTimeline.EvaluatePhase(0);

            _multiHitTickCounter = 0;
            _debugDrawnThisActiveWindow = false;
            _hasTeleportedThisSkill = false;
            _dedupBuffer.Reset(++_globalAttackInstanceCounter);

            // 起手執行 Motion Warping 動態索敵與朝向對齊
            _warpSolver.BeginSkill(
                skill, casterPos, desiredFwdXZ, lockedTarget, combatTargets, out Quaternion snappedRot
            );
            result.HasRotationOverride = true;
            result.OverrideRotation=  snappedRot;

            EventBus.Publish(new SkillStartedEvent(
                CharacterEntityId,
                skill.skillId,
                skill.AnimatorStateHash,
                skill.actionStateId,
                skill.isHeavyAttack
            ));
        }

        private void ExecuteActiveHitScan(
            Vector3 casterPos,
            Vector3 casterForwardXZ,
            float casterBaseAtk,
            IReadOnlyList<ICombatTarget> targets
        )
        {
            if(CurrentTimeline.HitIntervalTicks > 0)
            {
                _multiHitTickCounter++;
                if(_multiHitTickCounter >= CurrentTimeline.HitIntervalTicks)
                {
                    _multiHitTickCounter = 0;
                    _debugDrawnThisActiveWindow = false;
                    _dedupBuffer.Reset(++_globalAttackInstanceCounter);
                }
            }

            casterForwardXZ.y = 0f;
            Vector3 fwdXZ = casterForwardXZ.sqrMagnitude > 0.0001f ? casterForwardXZ : Vector3.forward;
            Vector3 origin = casterPos + fwdXZ * CurrentSkill.hitForwardOffset;

            bool emitDebug = !_debugDrawnThisActiveWindow;
            _debugDrawnThisActiveWindow = true;

            float debugDur = CurrentTimeline.HitIntervalTicks > 0
                ? CurrentSkill.hitIntervalSeconds
                : CurrentSkill.activeSeconds;

            int hitCount = 0;
            if(CurrentSkill.hitShape == HitShapeType.SectorXZ)
            {
                hitCount = CombatGeometry.OverLapSectorXZ(
                    origin,
                    casterForwardXZ,
                    CurrentSkill.hitRadius,
                    CurrentSkill.hitHalfAngleDeg,
                    CurrentSkill.hitHeight,
                    targets,
                    _dedupBuffer,
                    _hitScratch,
                    emitDebug,
                    debugDur);
            }
            else if(CurrentSkill.hitShape == HitShapeType.CylinderXZ)
            {
                hitCount = CombatGeometry.OverlapCylinderXZ(
                    origin,
                    CurrentSkill.hitRadius,
                    CurrentSkill.hitHeight,
                    targets,
                    _dedupBuffer,
                    _hitScratch,
                    emitDebug,
                    debugDur);
            }

            if(hitCount == 0) return;

            float finelDamge = casterBaseAtk * CurrentSkill.damgeMultiplier;
            for(int i = 0; i<hitCount; i++)
            {
                ICombatTarget target = targets[i];
                _hitScratch[i] = null;

                Vector3 knockDir = target.GroundPosition - casterPos;
                knockDir.y = 0f;
                knockDir = knockDir.sqrMagnitude > 0.0001f ? knockDir.normalized : casterForwardXZ;

                Vector3 hitPoint = target.LockPointPosition;

                var payload = new HitPayload(
                    _dedupBuffer.AttackInstanceId,
                    CharacterEntityId,
                    finelDamge,
                    CurrentSkill.dazeValue,
                    knockDir,
                    CurrentSkill.knockbackDistance,
                    CurrentSkill.isHeavyAttack,
                    CurrentSkill.hitstopTicks,
                    hitPoint);

                target.ApplyHit(in payload);

                EventBus.Publish(new CombatHitConfirmedEvent(
                    payload.AttackInstanceId,
                    CharacterEntityId,
                    target.EntityId,
                    finelDamge,
                    payload.DazeValue,
                    payload.IsHeavyAttack,
                    payload.HitstopTicks,
                    hitPoint));

                if(!string.IsNullOrEmpty(CurrentSkill.hitVfxAssetKey))
                {
                    EventBus.Publish(new PlayVfxEvent(
                        CurrentSkill.hitVfxAssetKey,
                        hitPoint,
                        Quaternion.LookRotation(-knockDir, Vector3.up),
                        CurrentSkill.hitVfxDuration));
                }
            }
        }

        private void FinishCurrentSkill()
        {
            CurrentSkill = null;
            CurrentPhase = SkillPhase.None;
            SkillElapsedTicks = 0;
            CurrentAction = ActionStateId.Idle;

            // 若處於合軸殘留，招式收完即自動切換至 OffField 通知表現層淡出隱藏
            if(Presensce == CharacterPresenceState.OnField_Residual)
            {
                SetPresence(CharacterPresenceState.offField);
            }
        }
    }
}