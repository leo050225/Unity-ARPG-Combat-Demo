using System.Collections.Generic;
using Project.Core.Combat;
using Project.Core.Events;
using Project.Simulation.Player;
using UnityEngine;

namespace Project.Simulation.Combat
{
    /// <summary>
    /// 嚴格狀態優先級仲裁表：
    /// 透過數值大小裁決 是否可以打斷當前動作
    /// </summary>
    public static class ActionPriotityTable
    {
        public static int GetPriority(ActionStateId state)
        {
            switch(state)
            {
                case ActionStateId.Dead:
                    return 100; // 最高權重：死亡不可被任何招式或防禦動作覆蓋
                case ActionStateId.DefensiveAssist:
                case ActionStateId.EvasiveAssist:
                case ActionStateId.ChainAttack:
                case ActionStateId.QuickSwap:
                    return 90;  // 協同切人與破韌連攜 壓過閃避與重受擊 保證支援演繹不被打斷
                case ActionStateId.Dodge:
                case ActionStateId.PerfectDodge:
                    return 80;  // 閃避防禦
                case ActionStateId.HeavyKnockback:
                    return 70;  // 重受擊擊飛 可打斷角色施放中的進攻與技能
                case ActionStateId.EX_Special:
                case ActionStateId.DodgeCounter:
                case ActionStateId.SpecialSkill:
                    return 60;  // 高階進攻技能
                case ActionStateId.BasicAttack:
                case ActionStateId.DashAttack:
                    return 40;  // 常規普攻與衝刺攻擊
                case ActionStateId.LightHit:
                    return 20;  // 輕受擊硬直
                default:
                    return 10;  // 基礎移動與待機
            }
        }
    }

    /// <summary>
    /// 單一 60Hz 邏輯 Tick 結束後，由動作 HFSM 回傳給外層 PlayerLocomotionSim 的位移與轉向指令包裹（純值型別 struct，0 GC）。
    /// 透過「資料回傳」而非直接持有 ICharaterMover，讓戰鬥狀態機專注於規則演算，把實際推動碰撞體的權限集中留在移動層。
    /// </summary>
    public struct SkillTickResult
    {
        public bool TriggeredDodge;             // 是否消費閃避輸入 請求外層立即閃避
        public bool HasRotationOverride;        // 是否強制覆寫角色朝向
        public Quaternion OverrideRotation;     // 要套用的目標朝向
        public Vector3 HorizontalDisplacement;  // 水平位移量
        public bool TriggerTeleport;            // 是否觸發瞬移
        public Vector3 TeleportPosition;        // 防卡牆解算後的最終瞬移落點(世界座標)
    }

    /// <summary>
    /// 角色戰鬥核心狀態機：同時處理 第二層（角色在場權）與 第三層（角色動作 HFSM）
    /// 
    /// 1. 在場權管線：區分 OffField（休眠）、OnField_Controlled（受玩家控制）、OnField_Residual（合軸殘留自動打完收招並無敵）。
    /// 2. 招式生命週期：依 SkillTimelineTicks 驅動 Startup → Active → Branch → Recovery 四段切片。
    /// 3. 動作手感系統：整合預輸入緩衝（PlayerInputBuffer）、CancelTags 位元取消遮罩、0.45s 普攻連段記憶窗與 0ms 閃避中斷。
    /// 4. 零配置判定與位移：透過預分配的去重緩衝、暫存命中陣列與 MotionWarpingSolver 完成 0 GC 幾何掃描、位移吸附與防卡牆瞬移。
    /// </summary>
    public sealed class CharacterActionHFSM
    {
        // 全域共享的攻擊實例流水號（宣告為 static）：
        // 即使合軸殘留導致場上同時有兩名角色一起出招，或同一招進行多段判定，也能保證每次判定都擁有全場唯一的 AttackInstanceId
        private static int _globalAttackInstanceCounter = 1;

        // 外部快取
        public int CharacterEntityId {get;}
        public CharacterPresenceState Presensce {get; private set;} = CharacterPresenceState.OnField_Controlled;
        public ActionStateId CurrentAction {get; private set;} = ActionStateId.Idle;
        public CharacterLoadoutConfig CurrentLoadout {get; private set;}
        public SkillConfig CurrentSkill {get; private set;}
        public SkillPhase CurrentPhase {get; private set;} = SkillPhase.None;
        public int SkillElapsedTicks {get; private set;}
        public SkillTimelineTicks CurrentTimeline {get; private set;}

        // 是否處於招式釋放中 招式中會鎖定移動 改用招式自帶的位移
        public bool IsInSkillAction => CurrentSkill != null;

        // 無敵狀態判定 合軸殘留全程無敵 或處於招式配置的無敵幀區間
        public bool IsInvincible => Presensce == CharacterPresenceState.OnField_Residual || 
                (CurrentSkill != null && CurrentTimeline.IsInvincibleAt(SkillElapsedTicks));

        // 當前招式正規化進度 [0, 1]
        public float NormalizedSkillTime =>
            CurrentSkill != null && CurrentTimeline.TotalTicks > 0
                ? Mathf.Clamp01((float)SkillElapsedTicks / CurrentTimeline.TotalTicks)
                : 0f;

        // 子系統 復用緩衝區
        private readonly PlayerInputBuffer _inputBuffer;
        private readonly HitDedupBuffer _dedupBuffer = new HitDedupBuffer(32);          // 單次攻擊防重複命中名單
        private readonly ICombatTarget[] _hitScratch = new ICombatTarget[32];           // 幾何掃描結果的複用暫存陣列
        private readonly MotionWarpingSolver _warpSolver = new MotionWarpingSolver();   // 曲線位移、動態索敵吸附與防卡牆瞬移解算器

        // 角色職業配置
        private SkillConfig _defaultBasicStart;
        private SkillConfig _defaultSkill1;
        private SkillConfig _defaultSkill2;
        private SkillConfig _defaultExSkill;
        private float _baseAttackPower = 100f;

        // 單次招式內的執行期暫存旗標
        private int _multiHitTickCounter;           // 多段攻擊重置去重表的累加
        private bool _debugDrawnThisActiveWindow;   // 確保每個判定窗（或每段多段判定）只向 F2 緩衝推送一次線框，避免每 Tick 疊畫 60 層
        private bool _hasTeleportedThisSkill;       // 確保瞬移型技能在 Active 階段只觸發一次空間躍遷
        private Vector3 _lockedSkillForwardXZ = Vector3.forward; // 起手時鎖定的招式實際正面（不受中途推方向鍵影響）

        // 普攻連段記憶窗
        // 可以在上一段普攻完的一定時間內進行連招輸入
        private SkillConfig _rememberedNextCombatSkill; // 連段下一段動作
        private int _comboMemoryExpireTick = -1;        // 連段失效 Tick 點
        private readonly int _comboMemoryTicks;         // 連段記憶窗的固定長度

        public CharacterActionHFSM(
            int chraracterEntity, 
            float inputBufferSconds = 0.20f,
            float comboMemorySeconds = 0.45f
        )
        {
            CharacterEntityId = chraracterEntity;
            _inputBuffer = new PlayerInputBuffer(inputBufferSconds);
            _comboMemoryTicks = Mathf.Max(1, Mathf.RoundToInt(comboMemorySeconds * GameSimulation.TickRate));
        }

        /// <summary>
        /// 轉發障礙物與地面圖層遮罩給內部 MotionWarpingSolver（供瞬移防卡牆與突進防穿柱使用）。
        /// </summary>
        public void ConfigureCollisionMasks(LayerMask obstacleMask, LayerMask groundMask)
        {
            _warpSolver.SetCollisionMasks(obstacleMask, groundMask);
        }

        /// <summary>
        /// 綁定完整職業招式組
        /// 並徹底清空前一個職業殘留的招式、預輸入與連段記憶
        /// </summary>
        public void BindLoadout(CharacterLoadoutConfig loadout)
        {
            CurrentLoadout = loadout;
            if(loadout == null)
            {
                _defaultBasicStart = null;
                _defaultSkill1 = null;
                _defaultSkill2 = null;
                _defaultExSkill = null;
                return;
            }

            _baseAttackPower = loadout.baseAttackPower;
            _defaultBasicStart = loadout.basicAttackStart;
            _defaultSkill1 = loadout.skill1;
            _defaultSkill2 = loadout.skill2;
            _defaultExSkill = loadout.exSpecialSkill;

            // 防止跨職業殘留半截招式或錯誤指向舊職業的 nextComboSkill
            CancelCurrentSkillTo(ActionStateId.Idle);
            _inputBuffer.Clear();
            ClearComboMemory();
        }

        /// <summary>
        /// 切換第二層「角色在場權」並廣播 CharacterPresenceChangedEvent 通知表現層顯隱與切鏡。
        /// 含關鍵合軸收合邏輯：若要求轉為殘留（OnField_Residual）當下角色根本沒有在出招，直接一步收合為 OffField 離場。
        /// </summary>
        public void SetPresence(CharacterPresenceState nextPresence)
        {
            if(Presensce == nextPresence) return;

            CharacterPresenceState prev = Presensce;
            Presensce = nextPresence;

            // 交出主控權 直接清空緩衝和連段
            if(nextPresence != CharacterPresenceState.OnField_Controlled)
            {
                _inputBuffer.Clear();
                ClearComboMemory();
            }

            // 切人時無攻擊操作 直接進入離場
            if(nextPresence == CharacterPresenceState.OnField_Residual && CurrentSkill == null)
            {
                Presensce = CharacterPresenceState.OffField;   
            }

            EventBus.Publish(new CharacterPresenceChangedEvent(CharacterEntityId, prev, Presensce));
        }


        /// <summary>
        /// 接收外層送來的按鍵並寫入預輸入緩衝。
        /// 安全區、非主控狀態，以及「在某技能施放途中連點同一顆技能鍵」都會被過濾，防止單次技能被連點重複排程。
        /// </summary>
        public void PushInput(BufferedActionType action, int currentTick, WorldZoneType zone)
        {
            // 在安全區 非主控 防重複輸入
            if(zone == WorldZoneType.Lobby 
                || Presensce != CharacterPresenceState.OnField_Controlled
                || IsSameActiveSkill(action))
            {
                return;
            }

            _inputBuffer.Push(action, currentTick);
        }

        /// <summary>清空預輸入緩衝槽</summary>
        public void ClearInputBuffer() => _inputBuffer.Clear();

        /// <summary>
        /// 強制中止當前招式並切換狀態標籤（供閃避打斷、進安全區、後搖移動取消或受擊中斷呼叫）
        /// 唯獨「切進 Walk（後搖走位取消）」時刻意保留連段記憶，讓玩家能微調站位後繼續打出下一段普攻
        /// </summary>
        public void CancelCurrentSkillTo(ActionStateId externalState)
        {
            if(externalState != ActionStateId.Walk)
            {
                ClearComboMemory();
            }

            CurrentSkill = null;
            CurrentPhase = SkillPhase.None;
            SkillElapsedTicks = 0;
            CurrentAction = externalState;
        }

        /// <summary>
        /// 60Hz 固定步長主更新入口
        /// 協調起手消費、閃避強斷、位移／瞬移解算、Active 幾何掃描、取消窗派生與自動收招退場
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

            // 離場狀態
            if(Presensce == CharacterPresenceState.OffField) return result;

            // 在安全區 強制中斷任何殘留招式並清掉輸入與連段記憶
            if(zone == WorldZoneType.Lobby)
            {
                if(CurrentSkill != null) CancelCurrentSkillTo(ActionStateId.Idle);
                ClearComboMemory();
                _inputBuffer.Clear();
                return result;
            }

            // 1. 目前沒有正在施放的招式 -> 僅主控角色可從待機／移動中消費預輸入起手
            if(CurrentSkill == null)
            {
                if(Presensce != CharacterPresenceState.OnField_Controlled) return result;

                // 依順序判斷輸入
                TryConsumeStartFromLocomotion(
                    currentTick, canDodgeNow, casterGroundPos, desiredForwardXZ, lockedTarget, combatTargets, ref result
                );
                return result;
            }

            // 2. 推進當前招式時間軸階段
            CurrentPhase = CurrentTimeline.EvaluatePhase(SkillElapsedTicks);

            // 3. 高優先級 0ms 閃避強制中斷（專處理尚未進入取消窗的 Startup 與 Active 階段）
            // 只要閃避優先級嚴格高於當前招式 且緩衝有閃避輸入 立刻打斷進行閃避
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

            // 4. 依招式配置的位移策略計算本 Tick 移動結果
            if(CurrentSkill.movementType == SkillMovementType.SafeTeleport &&
                CurrentPhase == SkillPhase.Active &&
                !_hasTeleportedThisSkill)
            {
                // A 安全瞬移 執行一次三步驟防卡牆解算，並廣播閃避成功事件
                _hasTeleportedThisSkill = true;
                Vector3 safePos = _warpSolver.SolveSafeTeleport(casterGroundPos, CurrentSkill.teleportDistance);
                result.TriggerTeleport = true;
                result.TeleportPosition = safePos;

                EventBus.Publish(new EvadeSuccessEvent(CharacterEntityId, safePos));

                // 同步更新本函式區域座標，讓緊接著的階段 5 判定直接以「瞬移落地點」為中心掃描
                casterGroundPos = safePos;
            }
            else if(CurrentSkill.movementType != SkillMovementType.SafeTeleport)
            {
                //  B（位移曲線／防穿柱突進）將下一個 Tick 的歸一化進度交給解算器採樣增量位移
                float nextNorm = CurrentTimeline.TotalTicks > 0
                    ? (float)(SkillElapsedTicks + 1) / CurrentTimeline.TotalTicks
                    : 1f;
                result.HorizontalDisplacement = _warpSolver.EvaluateStep(CurrentSkill, casterGroundPos, nextNorm);
            }

            // 5. Active 判定期 -> 若該招有定義幾何形狀，執行 0 GC 扇形或圓柱掃描並觸發傷害與回饋事件
            if(CurrentPhase == SkillPhase.Active && CurrentSkill.hitShape != HitShapeType.None)
            {
                ExecuteActiveHitScan(casterGroundPos, _lockedSkillForwardXZ, _baseAttackPower, combatTargets);
            }

            // 6. Branch / Recovery 取消窗 -> 僅主控角色可依該招的 CancelTags 位元遮罩消費預輸入進行連段派生或取消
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

            // 7. 推進招式時間軸 1 Tick；若已跑完總長度則執行正常收招（殘留角色同時於此觸發自動離場）
            SkillElapsedTicks++;
            if(SkillElapsedTicks >= CurrentTimeline.TotalTicks)
            {
                FinishCurrentSkill(currentTick);
            }

            return result;
        }

        /// <summary>
        /// 從非招式狀態（Idle / Walk / Run）依固定優先級消費預輸入緩衝。
        /// 消費順序：Dodge ＞ EX 強化技 ＞ 技能 2 ＞ 技能 1 ＞ 普攻（優先檢查連段記憶窗再回退至 N1 起手）。
        /// </summary>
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
            // 1.閃避
            if(canDodgeNow && _inputBuffer.TryConsume(BufferedActionType.Dodge, currentTick))
            {
                ClearComboMemory();
                result.TriggeredDodge = true;
                return;
            }

            // EX技
            if(_defaultExSkill != null && _inputBuffer.TryConsume(BufferedActionType.ExSpecial, currentTick))
            {
                EnterSkillInternal(_defaultExSkill, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return;
            }

            // 技能2
            if(_defaultSkill2 != null && _inputBuffer.TryConsume(BufferedActionType.Skill2, currentTick))
            {
                EnterSkillInternal(_defaultSkill2, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return;
            }

            // 技能1
            if(_defaultSkill1 != null && _inputBuffer.TryConsume(BufferedActionType.SpeciaSkill, currentTick))
            {
                EnterSkillInternal(_defaultSkill1, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return;
            }

            // 普攻
            if(_defaultBasicStart != null && _inputBuffer.TryConsume(BufferedActionType.BasicAttack, currentTick))
            {
                // 是否有下一招 且 在連段時間內
                SkillConfig skillToCast = (_rememberedNextCombatSkill != null && currentTick <= _comboMemoryExpireTick)
                    ? _rememberedNextCombatSkill
                    : _defaultBasicStart;

                ClearComboMemory();
                EnterSkillInternal(skillToCast, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
            }
        }

        /// <summary>
        /// 在 Branch 或 Recovery 階段，依傳入的 CancelTags 位元遮罩逐級檢查是否允許派生或取消當前招式。
        /// 優先級：閃避 ＞ EX 強化技 ＞ 技能 2 ＞ 技能 1 ＞ 普攻連段派生 ＞ 移動取消後搖。
        /// </summary>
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
            // 閃避
            if(canDodgeNow &&
                (allowedTags & CancelTags.Dodge) != 0 &&
                _inputBuffer.TryConsume(BufferedActionType.Dodge, currentTick))
            {
                CancelCurrentSkillTo(ActionStateId.Dodge);
                result.TriggeredDodge = true;
                return true;
            }

            // EX技
            if((allowedTags & CancelTags.EX_Special) != 0 &&
                _defaultExSkill != null &&
                CurrentSkill != _defaultExSkill &&
                _inputBuffer.TryConsume(BufferedActionType.ExSpecial, currentTick)
            )
            {
                EnterSkillInternal(_defaultExSkill, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                return true;
            }

            // 技能1 2
            if((allowedTags & CancelTags.Special) != 0)
            {
                if(_defaultSkill2 != null &&
                    CurrentSkill != _defaultSkill2 &&
                    _inputBuffer.TryConsume(BufferedActionType.Skill2, currentTick))
                {
                    EnterSkillInternal(_defaultSkill2, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                    return true;
                }

                if(_defaultSkill1 != null &&
                    CurrentSkill != _defaultSkill1 &&
                    _inputBuffer.TryConsume(BufferedActionType.SpeciaSkill, currentTick))
                {
                    EnterSkillInternal(_defaultSkill1, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                    return  true;
                }
            }

            // 普攻
            if((allowedTags & CancelTags.BasicCombo) != 0 &&
                _inputBuffer.TryConsume(BufferedActionType.BasicAttack, currentTick))
            {
                SkillConfig nextSkill = CurrentSkill.nextComboSkill != null
                    ? CurrentSkill.nextComboSkill
                    : _defaultBasicStart;

                if(nextSkill != null && nextSkill != CurrentSkill)
                {
                    EnterSkillInternal(nextSkill, casterPos, desiredFwdXZ, lockedTarget, combatTargets, ref result);
                    return true;
                }
            }

            // 移動
            if((allowedTags & CancelTags.Move) != 0 && hasMoveInput)
            {
                RememberNextCombotIfValid(currentTick);
                CancelCurrentSkillTo(ActionStateId.Walk);
                return true;
            }
            return false;
        }
        
        /// <summary>
        /// 正式切入指定招式：換算整數時間軸、重置判定去重表與多段計數、啟動 Motion Warping 鎖定朝向，
        /// 並透過 EventBus 廣播 SkillStartedEvent 驅動表現層切換動畫與音效。
        /// </summary>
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

            // 先將全域靜態流水號 +1 再重置去重表：
            // 1) 確保本招（如 N2）拿到全新 AttackInstanceId，剛吃過 N1 的敵人才能再次受擊
            // 2) static 流水號保證雙人合軸同時出招時，彼此的攻擊實例 ID 絕對不撞號
            _dedupBuffer.Reset(++_globalAttackInstanceCounter);

            // 起手執行 Motion Warping 動態索敵與朝向對齊
            _warpSolver.BeginSkill(
                skill, casterPos, desiredFwdXZ, lockedTarget, combatTargets, out Quaternion snappedRot
            );
            result.HasRotationOverride = true;
            result.OverrideRotation=  snappedRot;

            // 記錄本次招式實際面向的水平單位向量，供後續整個 Active 判定期使用
            // 防止使用到鍵盤輸入方向
            Vector3 lockedFwd = snappedRot * Vector3.forward;
            lockedFwd.y = 0f;
            _lockedSkillForwardXZ = lockedFwd.sqrMagnitude > 0.0001f ? lockedFwd.normalized : Vector3.forward;

            EventBus.Publish(new SkillStartedEvent(
                CharacterEntityId,
                skill.skillId,
                skill.AnimatorStateHash,
                skill.actionStateId,
                skill.isHeavyAttack
            ));

            // 清空連段記憶
            ClearComboMemory();
        }

        /// <summary>
        /// 執行 Active 階段的 0 GC 幾何範圍掃描、多段去重重置、傷害結算與打擊回饋事件派發
        /// </summary>
        private void ExecuteActiveHitScan(
            Vector3 casterPos,
            Vector3 casterForwardXZ,
            float casterBaseAtk,
            IReadOnlyList<ICombatTarget> targets
        )
        {
            // 1. 多段攻擊間隔計時與重新刷新
            if(CurrentTimeline.HitIntervalTicks > 0)
            {
                if(_multiHitTickCounter >= CurrentTimeline.HitIntervalTicks)
                {
                    _multiHitTickCounter = 0;                           // 重置計數器
                    _debugDrawnThisActiveWindow = false;                // 重置繪畫幾何框推送
                    _dedupBuffer.Reset(++_globalAttackInstanceCounter); //遞增全域實例流水號並清空已命中名單 讓範圍內的同一敵人能合法吃下新一波傷害
                }
                _multiHitTickCounter++;
            }

            // 2. 壓平 正規化 掃描朝向
            casterForwardXZ.y = 0f;
            Vector3 fwdXZ = casterForwardXZ.sqrMagnitude > 0.0001f ? casterForwardXZ.normalized : Vector3.forward;
            // 判定幾何圓心
            Vector3 origin = casterPos + fwdXZ * CurrentSkill.hitForwardOffset;

            // 3. 控制繪畫幾何框頻率
            bool emitDebug = !_debugDrawnThisActiveWindow;
            _debugDrawnThisActiveWindow = true;

            // 招式幾何框維持秒數 多段攻擊使用多段攻擊時間
            float debugDur = CurrentTimeline.HitIntervalTicks > 0
                ? CurrentSkill.hitIntervalSeconds
                : CurrentSkill.activeSeconds;

            // 4. 依招式形狀進行數學掃描
            int hitCount = 0;
            
            // 扇形
            if(CurrentSkill.hitShape == HitShapeType.SectorXZ)
            {
                hitCount = CombatGeometry.OverLapSectorXZ(
                    origin,
                    fwdXZ,
                    CurrentSkill.hitRadius,
                    CurrentSkill.hitHalfAngleDeg,
                    CurrentSkill.hitHeight,
                    targets,
                    _dedupBuffer,
                    _hitScratch,
                    emitDebug,
                    debugDur);
            }
            // 360圓柱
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

            // 沒有命中
            if(hitCount == 0) return;

            // 5.結算本Tick所有命中目標
            // 算傷害 -> 結算血量 -> 廣播 打擊感和特效
            float finelDamge = casterBaseAtk * CurrentSkill.damgeMultiplier;
            for(int i = 0; i<hitCount; i++)
            {
                // 取出後設null 避免記憶體洩漏
                ICombatTarget target = _hitScratch[i];
                _hitScratch[i] = null;

                //　被攻擊對象的擊退方向
                Vector3 knockDir = target.GroundPosition - casterPos;
                knockDir.y = 0f;
                knockDir = knockDir.sqrMagnitude > 0.0001f ? knockDir.normalized : casterForwardXZ;

                // 特效的位置 用鏡頭鎖定敵人的位置
                Vector3 hitPoint = target.LockPointPosition;

                // 5A 封裝 struct 的傷害負載
                var payload = new HitPayload(
                    _dedupBuffer.AttackInstanceId,
                    CharacterEntityId,
                    finelDamge,
                    CurrentSkill.dazeValue,
                    knockDir,
                    CurrentSkill.knockbackDistance,
                    CurrentSkill.isHeavyAttack,
                    CurrentSkill.hitstopTicks,
                    hitPoint
                );
                // in 唯讀傳遞
                target.ApplyHit(in payload);

                // 5B 廣播命中特效（解耦表現層：由 PlayerViewController 觸發局部卡肉、其他模組處理震屏／音效／閃白）
                EventBus.Publish(new CombatHitConfirmedEvent(
                    payload.AttackInstanceId,
                    CharacterEntityId,
                    target.EntityId,
                    finelDamge,
                    payload.DazeValue,
                    payload.IsHeavyAttack,
                    payload.HitstopTicks,
                    hitPoint
                ));

                // 5C 如果有配置特效 廣播 從物件池取出特效播放
                if(!string.IsNullOrEmpty(CurrentSkill.hitVfxAssetKey))
                {
                    EventBus.Publish(new PlayVfxEvent(
                        CurrentSkill.hitVfxAssetKey,
                        hitPoint,
                        Quaternion.LookRotation(-knockDir, Vector3.up), // -knockDir 特效會往攻擊者方向施放
                        CurrentSkill.hitVfxDuration));
                }
            }
        }

        /// <summary>
        /// 招式跑完所有 Tick 後的正常收尾：寫入普攻連段記憶、清空招式欄位回 Idle；
        /// 若角色此刻為合軸殘留狀態（OnField_Residual），在此自動切回 OffField 完成退場閉環。
        /// </summary>
        private void FinishCurrentSkill(int currentTick)
        {

            RememberNextCombotIfValid(currentTick);

            CurrentSkill = null;
            CurrentPhase = SkillPhase.None;
            SkillElapsedTicks = 0;
            CurrentAction = ActionStateId.Idle;

            // 若處於合軸殘留，招式收完即自動切換至 OffField 通知表現層淡出隱藏
            if(Presensce == CharacterPresenceState.OnField_Residual)
            {
                SetPresence(CharacterPresenceState.OffField);
            }
        }

        /// <summary>清空收招後的普攻連段記憶</summary>
        private void ClearComboMemory()
        {
            _rememberedNextCombatSkill = null;
            _comboMemoryExpireTick = -1;
        }
        
        /// <summary>
        /// 若剛結束或剛被移動取消的是普攻且後面還有下一段連段（如 N1→N2），則將下一段寫入 0.45s 短期記憶窗；
        /// 若為技能或普攻末段，則清空記憶。
        /// </summary>
        private void RememberNextCombotIfValid(int currentTick)
        {
            if(CurrentSkill != null &&
                CurrentSkill.actionStateId == ActionStateId.BasicAttack &&
                CurrentSkill.nextComboSkill != null
            )
            {
                _rememberedNextCombatSkill = CurrentSkill.nextComboSkill;
                _comboMemoryExpireTick = currentTick + _comboMemoryTicks;
            }
            else
            {
                ClearComboMemory();
            }
        }

        /// <summary>
        /// 檢查玩家剛按下的技能鍵是否與「正在施放中的招式」為同一招
        /// 僅針對技能
        /// </summary>
        private bool IsSameActiveSkill(BufferedActionType action)
        {
            if(CurrentSkill == null) return false;

            switch(action)
            {
                case BufferedActionType.SpeciaSkill:
                    return _defaultSkill1 != null && CurrentSkill == _defaultSkill1;
                case BufferedActionType.Skill2:
                    return _defaultSkill2 != null && CurrentSkill == _defaultSkill2;
                case BufferedActionType.ExSpecial:
                    return _defaultExSkill != null && CurrentSkill == _defaultExSkill;
                default:
                    return false;
            }
        }
    }
}