using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    /// <summary>正式角色和 Play 模拟共用的输入、速度与移动规则调度器，不依赖全局输入或时间。</summary>
    public sealed class CombatLocomotionController
    {
        const float DirectionChangeGapSeconds = .10f;

        sealed class Pending
        {
            public CombatLocomotionRequest request = new CombatLocomotionRequest();
            public string sourceId;
            public bool terminal;
            public float startedAt;
            public Vector3 departureVelocity;
            public bool isQuickTurn;
            public Vector2 turnDirection;
            public float turnAngle;
        }
        readonly struct DirectionSample
        {
            public readonly float time;
            public readonly Vector2 direction;
            public DirectionSample(float time, Vector2 direction) { this.time = time; this.direction = direction; }
        }
        readonly CombatLocomotionProfile profile;
        readonly CombatAnimationDriver driver;
        readonly Func<CombatLocomotionTransitionRule, CombatActionRequestResult> requestAction;
        readonly int controlLayer;
        readonly Dictionary<string, Pending> requests = new Dictionary<string, Pending>();
        readonly HashSet<string> eligible = new HashSet<string>();
        readonly List<string> remove = new List<string>();
        readonly Queue<DirectionSample> directions = new Queue<DirectionSample>();
        float clock, lastMovingAt, turnExpires, quickTurnAngle, actionEventExpires;
        Vector2 quickTurnDirection;
        Vector3 velocity;
        float? speedBeforeAction;
        float? movementInterruptEntrySpeed;
        float movementInterruptSpeed;
        float movingInputSeconds;
        float sourceStateSeconds;
        float stationaryInputSeconds;
        string timedStateId;
        string actionEventId, turningStateId;
        CombatLocomotionStateBinding warnedMotionBinding;
        CombatLocomotionTrigger actionEventTrigger;
        float turnStartYaw, turnTargetYaw, turnStartPhase;
        public Vector3 Velocity => velocity;
        public float MovingInputSeconds => movingInputSeconds;
        public float SourceStateSeconds => sourceStateSeconds;
        public float TargetSpeed { get; private set; }
        public string LastReason { get; private set; } = "";
        public CombatLocomotionDecision LastDecision { get; private set; }
        public CombatLocomotionProfile Profile => profile;
        public event Action<string, bool> Changed;

        public string GetDiagnosticSnapshot()
        {
            var state = FindState(false, out var info);
            var next = FindState(true, out _);
            string text = "自动移动 · " + (profile ? profile.displayName : "未绑定") +
                "\n速度来源：" + (profile.control.speedSource == CombatLocomotionSpeedSource.GlobalTarget ? "统一目标速度" : "当前状态目标速度") +
                "　控制速度：" + velocity.magnitude.ToString("F3") + " 米／秒" +
                "　目标速度：" + TargetSpeed.ToString("F3") + " 米／秒" +
                "\n连续移动输入：" + movingInputSeconds.ToString("F3") + " 秒（松键或战斗动作开始后重置）" +
                "\n来源状态：" + (state == null ? "没有有效移动绑定" : state.displayName + " · 相位 " + info.normalizedTime.ToString("F3")) +
                "\n位移来源：" + (state?.motionSource != CombatLocomotionMotionSource.BakedRootMotion ? "手动速度" :
                    driver.HasLocomotionRootMotion(state) ? "动画根运动（烘焙）" : "手动速度（根运动不可用）") +
                "\n当前移动状态持续：" + sourceStateSeconds.ToString("F3") + " 秒（切换状态后重新计时）" +
                (next == null ? "" : "\n混合目标：" + next.displayName);
            if (LastDecision != null)
            {
                string status = LastDecision.Status == CombatLocomotionDecisionStatus.Waiting ? "等待" :
                    LastDecision.Status == CombatLocomotionDecisionStatus.Started ? "已开始" :
                    LastDecision.Status == CombatLocomotionDecisionStatus.Expired ? "已超时" :
                    LastDecision.Status == CombatLocomotionDecisionStatus.Ready ? "可执行" :
                    "已拒绝";
                text += "\n最近衔接：" + (LastDecision.Rule?.displayName ?? LastDecision.Plan?.Target?.displayName ?? "—") +
                    " · " + status + "\n原因：" + LastDecision.Reason;
                if (LastDecision.Status == CombatLocomotionDecisionStatus.Waiting)
                    text += "\n等待剩余：" + LastDecision.WaitSecondsRemaining.ToString("F3") + " 秒" +
                        (LastDecision.DepartureNormalizedTime < 0 ? "" : "　预约离开相位：" + LastDecision.DepartureNormalizedTime.ToString("F3"));
            }
            return text;
        }

        public CombatLocomotionController(CombatLocomotionProfile profile, CombatAnimationDriver driver,
            Func<CombatLocomotionTransitionRule, CombatActionRequestResult> requestAction = null)
        {
            this.profile = profile; this.driver = driver; this.requestAction = requestAction;
            controlLayer = profile?.states?.Find(state => state != null && state.role == CombatLocomotionStateRole.Idle)?.layer ?? 0;
        }

        public void ActionStarted()
        {
            // Replacing one action with another does not give ordinary movement a new velocity sample.
            speedBeforeAction ??= velocity.magnitude;
            movementInterruptEntrySpeed = null;
            actionEventId = null; requests.Clear(); directions.Clear(); turnExpires = 0;
            turningStateId = null; velocity = Vector3.zero;
            ResetSpeedTracking();
            LastDecision = null;
        }

        public void ActionEnded(string actionId, string reason)
        {
            if (reason == "自然结束") QueueActionEvent(actionId, CombatLocomotionTrigger.ActionCompleted);
        }

        public void ActionMovementInterrupted(string actionId)
        {
            movementInterruptSpeed = speedBeforeAction ?? velocity.magnitude;
            QueueActionEvent(actionId, CombatLocomotionTrigger.ActionMovementInterrupted);
        }

        internal bool ActionMovementInterrupted(CombatActionInstance source)
        {
            var window = source.MovementInterruptWindow;
            var exit = window?.movementExit;
            if (exit?.HasTarget == true)
            {
                if (exit.TryResolveEntrySpeed(speedBeforeAction ?? velocity.magnitude, out float entrySpeed, out string reason) &&
                    driver.TryBeginMovementInterruptExit(profile, exit, window.blendSeconds, out var target, out float targetTime, out reason))
                {
                    actionEventId = null;
                    requests.Clear();
                    turningStateId = null;
                    ResetSpeedTracking();
                    movementInterruptEntrySpeed = entrySpeed;
                    string summary = source.Definition.displayName + "／" + window.displayName + " → " + reason +
                        " · 起步控制速度 " + entrySpeed.ToString("0.###") + " 米／秒";
                    LastDecision = new CombatLocomotionDecision
                    {
                        Status = CombatLocomotionDecisionStatus.Started,
                        Plan = new CombatLocomotionTransitionPlan { Target = target, TargetTime = targetTime, BlendSeconds = window.blendSeconds },
                        Reason = summary
                    };
                    Notify("移动打断：" + summary, false);
                    return true;
                }
                Notify("移动打断衔接未执行：" + window.displayName + " · " + reason, true);
            }
            ActionMovementInterrupted(source.Definition.id);
            return false;
        }

        void QueueActionEvent(string actionId, CombatLocomotionTrigger trigger)
        {
            actionEventId = actionId;
            actionEventTrigger = trigger;
            float deadline = .35f;
            foreach (var rule in profile.transitions ?? new List<CombatLocomotionTransitionRule>())
                if (rule != null && rule.enabled && !rule.requestAction && rule.trigger == trigger &&
                    rule.completedActionIds != null && rule.completedActionIds.Contains(actionId))
                    deadline = Mathf.Max(deadline, rule.maxWaitSeconds);
            actionEventExpires = clock + deadline;
        }

        public void Suspend()
        {
            requests.Clear(); directions.Clear(); turnExpires = 0; velocity = Vector3.zero;
            speedBeforeAction = null;
            movementInterruptEntrySpeed = null;
            actionEventId = null; turningStateId = null;
            ResetSpeedTracking();
            LastDecision = null;
        }

        // A paused enemy no longer ticks stop transitions. Release the running pose as well as the velocity.
        internal void StopFollowing()
        {
            Suspend();
            if (!profile || driver == null) return;
            var idle = profile.states?.Find(binding => binding?.role == CombatLocomotionStateRole.Idle);
            if (idle == null || FindState(false, out _) == idle && FindState(true, out _) == null) return;
            driver.TryPlayLocomotionState(profile, idle.id, 0, out _);
        }

        /// <param name="input">世界 X/Z 方向；与动作输入的八方向定义一致。</param>
        /// <param name="delta">动作和卡肉消耗后，允许基础移动推进的秒数。</param>
        public void Tick(Vector2 input, float delta, float yaw, bool grounded, bool controlEnabled, bool actionActive,
            CombatConditionContext conditions, IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> predicates,
            out Vector3 displacement, out float rotation)
            => Tick(input, delta, yaw, grounded, controlEnabled, actionActive, conditions, predicates, out displacement, out rotation, true);

        internal void Tick(Vector2 input, float delta, float yaw, bool grounded, bool controlEnabled, bool actionActive,
            CombatConditionContext conditions, IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> predicates,
            out Vector3 displacement, out float rotation, bool allowActionRequests)
        {
            displacement = Vector3.zero; rotation = 0;
            if (!profile || profile.control == null || !profile.control.enabled || driver == null) return;
            delta = CombatValidation.Finite(delta) ? Mathf.Max(0, delta) : 0;
            clock += delta;
            if (!controlEnabled) { Suspend(); return; }
            if (actionActive) { requests.Clear(); directions.Clear(); turnExpires = 0; velocity = Vector3.zero; ResetSpeedTracking(); return; }
            input = Vector2.ClampMagnitude(input, 1);
            bool moving = input.sqrMagnitude > .0001f;
            bool interrupted = actionEventId != null && actionEventTrigger == CombatLocomotionTrigger.ActionMovementInterrupted;
            bool directInterrupt = movementInterruptEntrySpeed.HasValue;
            if (moving && directInterrupt)
                velocity = new Vector3(input.x, 0, input.y).normalized * movementInterruptEntrySpeed.Value;
            // The action owns its final fixed step. Prepare the inherited speed and
            // animation rate now, then consume the entry on the first movement step.
            if (delta > 0) movementInterruptEntrySpeed = null;
            if (speedBeforeAction.HasValue)
            {
                if (moving && interrupted) velocity = new Vector3(input.x, 0, input.y).normalized * movementInterruptSpeed;
                speedBeforeAction = null;
            }
            movingInputSeconds = moving ? movingInputSeconds + delta : 0;
            stationaryInputSeconds = moving ? 0 : stationaryInputSeconds + delta;
            ObserveDirection(input, moving);

            var source = FindState(false, out var state);
            bool transitioning = source != null && driver.TryGetTransitionState(source.layer, out bool activeTransition) && activeTransition;
            // An existing movement blend must settle before we can select its successor.
            if (interrupted && moving && transitioning) actionEventExpires += delta;
            else if (clock > actionEventExpires || interrupted && !moving) actionEventId = null;
            var visible = transitioning ? FindState(true, out _) ?? source : source;
            TrackStateDuration(visible, delta);
            if (source == null) { Notify("当前 Controller 状态没有移动绑定，请检查状态路径和默认 Idle。", true); velocity = Vector3.zero; return; }
            if (!transitioning && !directInterrupt && Select(source, state, input, moving, yaw, grounded, conditions, predicates, delta, allowActionRequests)) return;

            // A newly admitted rule can expose its target immediately, before the first blend tick.
            var target = FindState(true, out _) ?? FindState(false, out _);
            visible = target ?? visible;
            // A rule starts its target this tick; begin counting there, including blend time.
            if (visible?.id != timedStateId) TrackStateDuration(visible, 0);
            if (visible == null) return;
            float speed = CombatLocomotionSpeed.Target(profile.control, visible) * input.magnitude;
            bool stationaryState = visible.role == CombatLocomotionStateRole.Idle || visible.role == CombatLocomotionStateRole.Stop;
            if (stationaryState || !moving) speed = 0;
            TargetSpeed = speed;
            float acceleratedSpeed = directInterrupt ? velocity.magnitude :
                CombatLocomotionSpeed.Approach(velocity.magnitude, speed, profile.control, delta);
            bool waitingTurn = LastDecision?.Rule?.trigger == CombatLocomotionTrigger.QuickTurn &&
                LastDecision.Status == CombatLocomotionDecisionStatus.Waiting && eligible.Contains(LastDecision.Rule.id);
            bool waitingStop = !moving && LastDecision?.Rule?.departureMode == CombatLocomotionDepartureMode.NextFootstep &&
                LastDecision.Status == CombatLocomotionDecisionStatus.Waiting && requests.ContainsKey(LastDecision.Rule.id);
            bool bakedTurn = driver.HasLocomotionTurnRootYaw(visible);
            // The authored turn supplies heading even on the entry frame, when the graph
            // has only advanced the source. Do not start or retain a second scripted turn.
            if (bakedTurn) turningStateId = null;
            bool scriptedTurn = turningStateId != null;
            if (waitingStop)
            {
                // Finish the current stride at its authored speed; decelerate in the stop clip.
                velocity = requests[LastDecision.Rule.id].departureVelocity;
            }
            else if (waitingTurn || bakedTurn)
            {
                velocity = Quaternion.Euler(0, yaw, 0) * Vector3.forward * acceleratedSpeed;
            }
            else if (turningStateId == visible.id && driver.TryGetCurrentState(visible.layer, out var turnState))
            {
                if (turnState.fullPathHash != visible.StateHash) driver.TryGetNextState(visible.layer, out turnState);
                float progress = Mathf.InverseLerp(turnStartPhase, 1, turnState.normalizedTime);
                float newYaw = Mathf.LerpAngle(turnStartYaw, turnTargetYaw, progress);
                rotation = Mathf.DeltaAngle(yaw, newYaw);
                Vector3 facing = Quaternion.Euler(0, newYaw, 0) * Vector3.forward;
                velocity = facing * acceleratedSpeed;
            }
            else
            {
                if (turningStateId != null) { rotation = Mathf.DeltaAngle(yaw, turnTargetYaw); yaw += rotation; turningStateId = null; }
                Vector3 desired = new Vector3(input.x, 0, input.y).normalized * acceleratedSpeed;
                if (moving && !stationaryState)
                {
                    float desiredYaw = Mathf.Atan2(input.x, input.y) * Mathf.Rad2Deg;
                    rotation += Mathf.DeltaAngle(yaw, Mathf.MoveTowardsAngle(yaw, desiredYaw, profile.control.turnSpeed * delta));
                    velocity = desired;
                }
                else velocity = Vector3.MoveTowards(velocity, Vector3.zero, profile.control.deceleration * delta);
            }
            displacement = velocity * delta;
            driver.ApplyLocomotionRootMotion(delta, scriptedTurn, ref displacement, ref rotation);
            if (visible.motionSource == CombatLocomotionMotionSource.BakedRootMotion && !driver.HasLocomotionRootMotion(visible))
            {
                if (warnedMotionBinding != visible)
                    Notify("移动状态「" + visible.displayName + "」缺少可用的动画根运动，已按手动速度移动。请检查 Root Motion Node 或重新烘焙。", true);
                warnedMotionBinding = visible;
            }
            else warnedMotionBinding = null;
            // Freeze rate adaptation through the blend so it cannot fight footstep coordination.
            if (!driver.TryGetTransitionState(visible.layer, out bool blending) || !blending)
            {
                if (!driver.TryAdaptMovementAnimation(profile, visible, velocity.magnitude, out string rateReason)) Notify(rateReason, true);
            }
        }

        void ResetSpeedTracking()
        { movingInputSeconds = stationaryInputSeconds = TargetSpeed = sourceStateSeconds = 0; timedStateId = null; driver?.ReleaseMovementAnimationRate(); }

        void TrackStateDuration(CombatLocomotionStateBinding state, float delta)
        {
            if (state?.id != timedStateId) { timedStateId = state?.id; sourceStateSeconds = 0; }
            else if (state != null) sourceStateSeconds += delta;
        }

        void ObserveDirection(Vector2 input, bool moving)
        {
            remove.Clear();
            foreach (var pair in requests)
                if (pair.Value.isQuickTurn && (!moving || Vector2.Angle(pair.Value.turnDirection, input) >= 45))
                    remove.Add(pair.Key);
            if (remove.Count > 0)
            {
                foreach (string key in remove) requests.Remove(key);
                // A cancelled turn is a fresh direction baseline, not an opposite turn towards our existing facing.
                directions.Clear(); turnExpires = 0;
            }
            while (directions.Count > 0 && clock - directions.Peek().time > profile.control.quickTurnSeconds) directions.Dequeue();
            if (!moving) return;
            lastMovingAt = clock;
            if (clock > turnExpires)
                foreach (var sample in directions)
                {
                    float angle = Vector2.Angle(sample.direction, input);
                    if (angle + .0001f < profile.control.quickTurnMinAngle) continue;
                    quickTurnAngle = angle; quickTurnDirection = input;
                    turnExpires = clock + profile.control.quickTurnSeconds;
                    directions.Clear(); break;
                }
            directions.Enqueue(new DirectionSample(clock, input));
        }

        CombatLocomotionStateBinding FindState(bool next, out AnimatorStateInfo state)
        {
            state = default;
            foreach (var binding in profile.states ?? new List<CombatLocomotionStateBinding>())
            {
                if (binding == null || binding.layer != controlLayer || !driver.TryGetTransitionState(binding.layer, out bool transitioning)) continue;
                if (next && !transitioning) continue;
                bool found = next ? driver.TryGetNextState(binding.layer, out state) : driver.TryGetCurrentState(binding.layer, out state);
                if (found && state.fullPathHash == binding.StateHash) return binding;
            }
            return null;
        }

        bool InDirectionChangeGap(CombatLocomotionStateBinding source, bool grounded)
        {
            // Releasing one direction before pressing its opposite can produce a few neutral ticks.
            if (directions.Count == 0 || clock - lastMovingAt >= DirectionChangeGapSeconds) return false;
            return profile.transitions?.Exists(rule => rule != null && rule.enabled && !rule.requestAction && rule.sourceId == source.id &&
                rule.trigger == CombatLocomotionTrigger.QuickTurn &&
                rule.inputRequirement != CombatLocomotionInputRequirement.Stationary &&
                (rule.groundedRequirement == CombatLocomotionGroundedRequirement.Any ||
                    (rule.groundedRequirement == CombatLocomotionGroundedRequirement.Grounded) == grounded)) == true;
        }

        bool Triggered(CombatLocomotionTransitionRule rule, CombatLocomotionStateBinding source, AnimatorStateInfo state,
            bool moving, bool grounded, Pending pending)
        {
            if (rule.requestAction) return !moving && sourceStateSeconds + .000001f >= rule.minimumSourceStateSeconds;
            if (rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted)
                return moving && MatchesActionEvent(rule);
            if (rule.inputRequirement == CombatLocomotionInputRequirement.Moving && !moving ||
                rule.inputRequirement == CombatLocomotionInputRequirement.Stationary && moving) return false;
            switch (rule.trigger)
            {
                case CombatLocomotionTrigger.MovementInput: return moving;
                case CombatLocomotionTrigger.MovementStopped:
                    // Footstep stops already wait on an authored marker. Keep their timing intact.
                    return !moving && (rule.departureMode != CombatLocomotionDepartureMode.Immediate || !InDirectionChangeGap(source, grounded));
                case CombatLocomotionTrigger.StateDuration: return sourceStateSeconds + .000001f >= rule.minimumSourceStateSeconds;
                case CombatLocomotionTrigger.QuickTurn:
                    // Detection expires quickly; an admitted request lives until its own wait deadline or input cancellation.
                    return moving && (pending != null && pending.isQuickTurn && pending.sourceId == source.id
                        ? Vector2.Angle(pending.turnDirection, currentInput) < 45
                        : turnExpires > clock && Vector2.Angle(quickTurnDirection, currentInput) < 45);
                case CombatLocomotionTrigger.ActionCompleted: return MatchesActionEvent(rule);
                case CombatLocomotionTrigger.StateEnding:
                    return source.footstepProfile && !source.footstepProfile.looping && state.normalizedTime >= rule.windowStart;
                default: return false;
            }
        }
        bool MatchesActionEvent(CombatLocomotionTransitionRule rule) => actionEventId != null && rule.trigger == actionEventTrigger &&
            rule.completedActionIds?.Contains(actionEventId) == true;

        static int CompareRulePrecedence(CombatLocomotionTransitionRule rule, CombatLocomotionTransitionRule selected)
        {
            bool interrupted = !rule.requestAction && rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted;
            bool selectedInterrupted = !selected.requestAction && selected.trigger == CombatLocomotionTrigger.ActionMovementInterrupted;
            return interrupted == selectedInterrupted ? rule.priority.CompareTo(selected.priority) : interrupted.CompareTo(selectedInterrupted);
        }
        Vector2 currentInput;

        bool Select(CombatLocomotionStateBinding source, AnimatorStateInfo state, Vector2 input, bool moving, float yaw,
            bool grounded, CombatConditionContext conditions, IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> predicates,
            float delta, bool allowActionRequests)
        {
            currentInput = input; eligible.Clear();
            Pending selected = null; CombatLocomotionTransitionRule selectedRule = null; CombatLocomotionDecision selectedDecision = null;
            bool ambiguous = false;
            foreach (var rule in profile.transitions ?? new List<CombatLocomotionTransitionRule>())
            {
                if (rule == null || !rule.enabled || rule.sourceId != source.id) continue;
                if (rule.requestAction && (!allowActionRequests || requestAction == null || delta <= 0 || moving ||
                    stationaryInputSeconds + .000001f < rule.minimumSourceStateSeconds)) continue;
                requests.TryGetValue(rule.id, out var pending);
                if (!Triggered(rule, source, state, moving, grounded, pending)) continue;
                eligible.Add(rule.id);
                if (pending == null || pending.sourceId != source.id)
                {
                    pending = new Pending { sourceId = source.id, startedAt = clock, departureVelocity = velocity,
                        isQuickTurn = rule.trigger == CombatLocomotionTrigger.QuickTurn,
                        turnDirection = quickTurnDirection, turnAngle = quickTurnAngle };
                    requests[rule.id] = pending;
                    pending.request.ruleId = rule.id;
                }
                var request = pending.request;
                request.conditionContext = conditions; request.registeredConditions = predicates;
                request.elapsedSeconds = clock - pending.startedAt;
                request.grounded = grounded;
                request.speed = !rule.requestAction && rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted ? movementInterruptSpeed : velocity.magnitude;
                request.movingInputSeconds = movingInputSeconds;
                request.sourceStateSeconds = sourceStateSeconds;
                request.turnAngle = rule.trigger == CombatLocomotionTrigger.QuickTurn ? pending.turnAngle :
                    moving ? Mathf.DeltaAngle(yaw, Mathf.Atan2(input.x, input.y) * Mathf.Rad2Deg) : 0;
                if (pending.terminal) continue;
                CombatLocomotionRules.TrySelect(profile, source.id, state.normalizedTime, request, out var decision);
                if (decision.DepartureNormalizedTime >= 0) request.departureNormalizedTime = decision.DepartureNormalizedTime;
                request.previousNormalizedTime = state.normalizedTime;
                // Releasing after the last contact of a one-shot start is normal. An authored
                // end-to-loop rule can carry the stop request to the loop's next real contact.
                if (decision.Status == CombatLocomotionDecisionStatus.Rejected && CanFinishStartIntoLoop(rule, source, state, request))
                {
                    pending.terminal = true;
                    decision.Status = CombatLocomotionDecisionStatus.Waiting;
                    decision.Reason = "起步已越过最后一个停步标记；播完起步进入循环后，继续等待下一次" + CombatLocomotionDeparture.EventName(rule.departureEvent) + "。";
                    LastDecision = decision; Notify(decision.Reason, false); continue;
                }
                if (decision.Status == CombatLocomotionDecisionStatus.Expired)
                { LastDecision = decision; pending.terminal = true; Notify(rule.displayName + "：" + decision.Reason, true); continue; }
                if (decision.Rule == null) { requests.Remove(rule.id); continue; }
                int precedence = selectedRule == null ? 1 : CompareRulePrecedence(rule, selectedRule);
                if (precedence > 0)
                { selected = pending; selectedRule = rule; selectedDecision = decision; ambiguous = false; }
                else if (precedence == 0) ambiguous = true;
            }
            remove.Clear(); foreach (var pair in requests) if (!eligible.Contains(pair.Key)) remove.Add(pair.Key);
            foreach (string key in remove) requests.Remove(key);
            if (LastDecision?.Status == CombatLocomotionDecisionStatus.Waiting &&
                !requests.ContainsKey(LastDecision.Rule.id))
            { LastDecision = null; Notify("移动等待已取消，继续响应当前输入。", false); }
            if (selected == null) return false;
            if (ambiguous) { Notify("多个自动移动规则同时满足且优先级相同，请调整优先级或触发条件。", true); return false; }
            if (selectedDecision.Status != CombatLocomotionDecisionStatus.Ready)
            {
                LastDecision = selectedDecision;
                if (selectedDecision.Status == CombatLocomotionDecisionStatus.Rejected)
                { selected.terminal = true; Notify(selectedRule.displayName + "：" + selectedDecision.Reason, true); }
                return false;
            }
            if (selectedRule.requestAction)
            {
                selected.terminal = true;
                var action = requestAction(selectedRule);
                selectedDecision.Status = action.Accepted ? CombatLocomotionDecisionStatus.Started : CombatLocomotionDecisionStatus.Rejected;
                selectedDecision.Reason = action.Reason;
                LastDecision = selectedDecision;
                Notify(selectedRule.displayName + "：" + action.Reason, !action.Accepted);
                return action.Accepted;
            }
            if (!driver.TryRequestLocomotion(profile, selected.request, out var result))
            {
                LastDecision = result;
                if (result.Status != CombatLocomotionDecisionStatus.Waiting)
                { selected.terminal = true; Notify(selectedRule.displayName + "：" + result.Reason, true); }
                return false;
            }
            LastDecision = result;
            if (selectedRule.trigger == CombatLocomotionTrigger.QuickTurn)
            {
                turningStateId = selectedRule.targetId; turnStartYaw = yaw;
                turnTargetYaw = Mathf.Atan2(selected.turnDirection.x, selected.turnDirection.y) * Mathf.Rad2Deg;
                var target = profile.Find(turningStateId);
                turnStartPhase = target?.footstepProfile ? result.Plan.TargetTime / target.footstepProfile.Duration : 0;
                turnExpires = 0; directions.Clear();
            }
            if (selectedRule.trigger == CombatLocomotionTrigger.ActionCompleted ||
                actionEventTrigger == CombatLocomotionTrigger.ActionMovementInterrupted) actionEventId = null;
            requests.Clear();
            Notify("移动衔接：" + source.displayName + " → " + result.Plan.Target.displayName + "（" + selectedRule.displayName + "）", false);
            return false;
        }

        bool CanFinishStartIntoLoop(CombatLocomotionTransitionRule stop, CombatLocomotionStateBinding source,
            AnimatorStateInfo state, CombatLocomotionRequest request)
        {
            var material = source.footstepProfile;
            if (stop.trigger != CombatLocomotionTrigger.MovementStopped || stop.departureMode != CombatLocomotionDepartureMode.NextFootstep ||
                source.role != CombatLocomotionStateRole.Start || !material || material.looping ||
                !CombatLocomotionDeparture.TryGetNextEvent(material, stop.departureEvent, 0, out _, out _) ||
                CombatLocomotionDeparture.TryGetNextEvent(material, stop.departureEvent, state.normalizedTime, out _, out _)) return false;
            foreach (var rule in profile.transitions)
            {
                var target = rule == null ? null : profile.Find(rule.targetId);
                if (rule == null || !rule.enabled || rule.requestAction || rule.sourceId != source.id || rule.trigger != CombatLocomotionTrigger.StateEnding ||
                    rule.inputRequirement == CombatLocomotionInputRequirement.Moving ||
                    target?.role != CombatLocomotionStateRole.Loop || !target.footstepProfile || !target.footstepProfile.looping) continue;
                var continuation = new CombatLocomotionRequest { ruleId = rule.id, speed = request.speed,
                    movingInputSeconds = movingInputSeconds,
                    turnAngle = request.turnAngle, grounded = request.grounded, conditionContext = request.conditionContext,
                    registeredConditions = request.registeredConditions };
                if (CombatLocomotionRules.TrySelect(profile, source.id, 1, continuation, out var decision) &&
                    decision.Status == CombatLocomotionDecisionStatus.Ready) return true;
            }
            return false;
        }

        void Notify(string reason, bool warning)
        {
            if (LastReason == reason) return;
            LastReason = reason; Changed?.Invoke(reason, warning);
        }
    }
}
