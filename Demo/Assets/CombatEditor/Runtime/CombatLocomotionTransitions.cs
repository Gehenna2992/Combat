using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatLocomotionTransitionMode { FootstepSync = 0, FixedStart = 1 }
    public enum CombatLocomotionGroundedRequirement { Any, Grounded, Airborne }
    public enum CombatLocomotionUnavailableMode { Reject, Wait }
    public enum CombatLocomotionDecisionStatus { Rejected, Ready, Waiting, Started, Ambiguous, Expired }
    public enum CombatLocomotionTrigger { Intent = 0, MovementInput, MovementStopped, QuickTurn, StateEnding, ActionCompleted, StateDuration, ActionMovementInterrupted }
    public enum CombatLocomotionGait { Any, Walk, Run }
    public enum CombatLocomotionInputRequirement { Any, Moving, Stationary }
    public enum CombatLocomotionModeChange { Keep, Walk, Run }
    public enum CombatLocomotionStateRole { Unspecified, Idle, Start, Loop, Turn, Stop }
    public enum CombatLocomotionDepartureMode { Immediate = 0, NextFootstep }

    [Serializable]
    public sealed class CombatLocomotionTransitionSettings
    {
        public CombatLocomotionTransitionMode mode;
        public float blendSeconds = .12f;
        public bool synchronizeRate = true;
        public bool useTargetAnchor;
        public CombatFoot anchorFoot;
        // Clip-local seconds, not the Controller's playback-clock seconds.
        public float targetAnchorTime;
        public float targetStartTime;
        public CombatLocomotionTransitionSettings Copy() => (CombatLocomotionTransitionSettings)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatLocomotionTransitionRule
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "移动衔接";
        public string aliases = "locomotion transition";
        public bool enabled = true;
        public string sourceId;
        public string targetId;
        public string intentId = "walk";
        public CombatLocomotionTrigger trigger;
        [HideInInspector] public CombatLocomotionGait requiredGait;
        public CombatLocomotionInputRequirement inputRequirement;
        public List<string> completedActionIds = new List<string>();
        [HideInInspector] public CombatLocomotionModeChange modeAfter;
        public CombatLocomotionDepartureMode departureMode;
        public CombatFootstepEvent departureEvent = CombatFootstepEvent.RightDown;
        public int priority;
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public bool useSpeedRange;
        public float minSpeed;
        public float maxSpeed = 10;
        public bool useMovingInputDuration;
        public float minimumMovingInputSeconds = 2;
        public float minimumSourceStateSeconds = 2;
        public bool useTurnAngleRange;
        public float minTurnAngle;
        public float maxTurnAngle = 180;
        public CombatLocomotionGroundedRequirement groundedRequirement;
        public bool useSourceWindow;
        public float windowStart;
        public float windowEnd = 1;
        public CombatLocomotionUnavailableMode unavailableMode;
        public float maxWaitSeconds = .35f;
        public CombatLocomotionTransitionStrategy strategy;
        public bool overrideStrategy;
        public CombatLocomotionTransitionSettings settings = new CombatLocomotionTransitionSettings();
        public CombatLocomotionTransitionSettings EffectiveSettings => !overrideStrategy && strategy ? strategy.settings : settings;
        public CombatLocomotionTransitionRule Copy()
        {
            var copy = (CombatLocomotionTransitionRule)MemberwiseClone();
            copy.settings = settings?.Copy();
            copy.completedActionIds = completedActionIds == null ? null : new List<string>(completedActionIds);
            if (conditions != null)
            {
                copy.conditions = new List<CombatCondition>();
                foreach (var condition in conditions) copy.conditions.Add(condition?.Copy());
            }
            return copy;
        }
    }

    public sealed class CombatLocomotionRequest
    {
        public string intentId;
        // Optional exact selector used by the automatic input driver after trigger matching.
        public string ruleId;
        public float previousNormalizedTime = -1;
        public float departureNormalizedTime = -1;
        public float speed;
        public float movingInputSeconds;
        // Time since entering this source state; independent of clip cycles and input duration.
        public float sourceStateSeconds;
        public float turnAngle;
        public bool grounded = true;
        public CombatConditionContext conditionContext = new CombatConditionContext();
        public IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> registeredConditions;
        // The caller retries with fresh state/conditions and preserves elapsed time from the
        // first attempt. A new intention starts a new request at zero. No background playback.
        public float elapsedSeconds;
    }

    public sealed class CombatLocomotionDecision
    {
        public CombatLocomotionDecisionStatus Status { get; internal set; }
        public CombatLocomotionTransitionRule Rule { get; internal set; }
        // Also available for an ambiguous same-layer group, which has no single Rule.
        public int Priority { get; internal set; }
        public string Reason { get; internal set; } = "";
        public CombatLocomotionTransitionPlan Plan { get; internal set; }
        public float WaitSecondsRemaining { get; internal set; }
        public float DepartureNormalizedTime { get; internal set; } = -1;
    }

    public static class CombatLocomotionRules
    {
        public static bool IsActionTrigger(CombatLocomotionTrigger trigger)
            => trigger == CombatLocomotionTrigger.ActionCompleted || trigger == CombatLocomotionTrigger.ActionMovementInterrupted;

        public static bool Validate(CombatLocomotionProfile profile, List<string> errors)
        {
            if (errors == null) throw new ArgumentNullException(nameof(errors));
            int before = errors.Count;
            if (!profile) { errors.Add("移动网络不存在"); return false; }
            ValidateControl(profile.control, errors);
            bool automatic = profile.control != null && profile.control.enabled;
            CombatLocomotionStateBinding idle = null;
            int idleCount = 0;
            foreach (var binding in profile.states ?? new List<CombatLocomotionStateBinding>())
            {
                if (binding == null) continue;
                if (!Enum.IsDefined(typeof(CombatLocomotionStateRole), binding.role) || !Enum.IsDefined(typeof(CombatLocomotionGait), binding.gait))
                    errors.Add(binding.displayName + "：状态用途或步态无效");
                if (!Enum.IsDefined(typeof(CombatLocomotionMotionSource), binding.motionSource))
                    errors.Add(binding.displayName + "：位移来源无效");
                if (binding.overrideMovementSpeed && (!CombatValidation.Finite(binding.movementSpeed) || binding.movementSpeed < 0))
                    errors.Add(binding.displayName + "：目标移动速度必须为有限非负数");
                if (binding.adaptAnimationRate && (!CombatValidation.Finite(binding.animationReferenceSpeed) || binding.animationReferenceSpeed <= 0 ||
                    !CombatValidation.Finite(binding.minimumAnimationRate) || binding.minimumAnimationRate <= 0 ||
                    !CombatValidation.Finite(binding.maximumAnimationRate) || binding.maximumAnimationRate < binding.minimumAnimationRate))
                    errors.Add(binding.displayName + "：动画速度适配的参考速度和倍率范围无效");
                if (automatic && binding.role == CombatLocomotionStateRole.Idle) { idle = binding; idleCount++; }
            }
            if (automatic && idleCount != 1)
            {
                errors.Add("自动移动需要指定唯一的待机 Idle 状态（当前 " + idleCount + " 个）。");
                idle = null;
            }
            // Old serialized assets can have a null or empty network; pair previews remain valid.
            if (profile.transitions == null) return errors.Count == before;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in profile.transitions)
            {
                if (rule == null) { errors.Add("存在空移动衔接规则"); continue; }
                string prefix = (string.IsNullOrWhiteSpace(rule.displayName) ? "移动衔接" : rule.displayName) + "：";
                if (string.IsNullOrWhiteSpace(rule.id) || !ids.Add(rule.id)) errors.Add(prefix + "规则标识缺失或重复");
                var source = profile.Find(rule.sourceId); var target = profile.Find(rule.targetId);
                if (source == null || target == null) errors.Add(prefix + "来源或目标状态绑定不存在");
                else
                {
                    if (source == target && rule.trigger != CombatLocomotionTrigger.ActionMovementInterrupted)
                        errors.Add(prefix + "只有普通移动打断规则可以回到同一个移动状态");
                    if (source.layer != target.layer) errors.Add(prefix + "来源和目标必须处于同一控制器层");
                    if (idle != null && rule.enabled && rule.trigger != CombatLocomotionTrigger.Intent &&
                        Enum.IsDefined(typeof(CombatLocomotionTrigger), rule.trigger) && (source.layer != idle.layer || target.layer != idle.layer))
                        errors.Add(prefix + "自动移动规则必须与待机 Idle「" + idle.displayName + "」处于同一控制器层；其他层请使用自定义移动意图。");
                }
                if (rule.trigger == CombatLocomotionTrigger.Intent && string.IsNullOrWhiteSpace(rule.intentId)) errors.Add(prefix + "移动意图标识不能为空");
                if (!Enum.IsDefined(typeof(CombatLocomotionTrigger), rule.trigger) || !Enum.IsDefined(typeof(CombatLocomotionGait), rule.requiredGait) ||
                    !Enum.IsDefined(typeof(CombatLocomotionInputRequirement), rule.inputRequirement) || !Enum.IsDefined(typeof(CombatLocomotionModeChange), rule.modeAfter))
                    errors.Add(prefix + "自动触发条件或切换后步态无效");
                if (IsActionTrigger(rule.trigger) && (rule.completedActionIds == null || rule.completedActionIds.Count == 0 || rule.completedActionIds.Exists(string.IsNullOrWhiteSpace)))
                    errors.Add(prefix + (rule.trigger == CombatLocomotionTrigger.ActionCompleted ? "动作完成触发" : "普通移动打断触发") + "需要选择至少一个战斗动作");
                if (!Enum.IsDefined(typeof(CombatLocomotionDepartureMode), rule.departureMode)) errors.Add(prefix + "离开来源的时机无效");
                else if (rule.departureMode == CombatLocomotionDepartureMode.NextFootstep &&
                    !CombatLocomotionDeparture.TryGetNextEvent(source?.footstepProfile, rule.departureEvent, 0, out _, out var departureReason))
                    errors.Add(prefix + departureReason);
                if (rule.useSpeedRange && !ValidRange(rule.minSpeed, rule.maxSpeed, 0, float.MaxValue)) errors.Add(prefix + "速度范围必须是有限非负数，且最大值不小于最小值");
                if (rule.useMovingInputDuration && (!CombatValidation.Finite(rule.minimumMovingInputSeconds) || rule.minimumMovingInputSeconds < 0))
                    errors.Add(prefix + "连续移动输入时长必须为有限非负数");
                if (rule.trigger == CombatLocomotionTrigger.StateDuration && (!CombatValidation.Finite(rule.minimumSourceStateSeconds) || rule.minimumSourceStateSeconds < 0))
                    errors.Add(prefix + "来源状态持续时长必须为有限非负数");
                if (rule.useTurnAngleRange && !ValidRange(rule.minTurnAngle, rule.maxTurnAngle, 0, 180)) errors.Add(prefix + "转向角范围必须位于零至一百八十度，且最大值不小于最小值");
                if (!Enum.IsDefined(typeof(CombatLocomotionGroundedRequirement), rule.groundedRequirement)) errors.Add(prefix + "落地要求无效");
                if (!Enum.IsDefined(typeof(CombatLocomotionUnavailableMode), rule.unavailableMode)) errors.Add(prefix + "不可用时的处理方式无效");
                if ((rule.unavailableMode == CombatLocomotionUnavailableMode.Wait || rule.departureMode == CombatLocomotionDepartureMode.NextFootstep) &&
                    (!CombatValidation.Finite(rule.maxWaitSeconds) || rule.maxWaitSeconds <= 0)) errors.Add(prefix + "最长等待秒数必须是有限正数");
                if (rule.useSourceWindow)
                {
                    if (!Unit(rule.windowStart) || !Unit(rule.windowEnd)) errors.Add(prefix + "来源窗口必须位于零至一的归一化相位范围内");
                    else if (rule.windowStart > rule.windowEnd && source != null && (!source.footstepProfile || !source.footstepProfile.looping)) errors.Add(prefix + "跨周期来源窗口只支持循环素材");
                }
                ValidateSettings(rule.EffectiveSettings, target, prefix, errors);
                if (rule.conditions == null) continue;
                foreach (var condition in rule.conditions)
                {
                    if (condition == null) { errors.Add(prefix + "存在空条件"); continue; }
                    if (!Enum.IsDefined(typeof(CombatConditionKind), condition.kind) || !Enum.IsDefined(typeof(CombatConditionSubject), condition.subject)) errors.Add(prefix + "条件类型或对象无效");
                    if ((condition.kind == CombatConditionKind.Attribute || condition.kind == CombatConditionKind.Tag || condition.kind == CombatConditionKind.Registered) && string.IsNullOrWhiteSpace(condition.key)) errors.Add(prefix + "条件标识不能为空");
                    if (condition.kind == CombatConditionKind.Attribute && (!CombatValidation.Finite(condition.value) || !Enum.IsDefined(typeof(CombatAttributeComparison), condition.comparison))) errors.Add(prefix + "属性条件的数值或比较方式无效");
                }
            }
            return errors.Count == before;
        }

        static void ValidateControl(CombatLocomotionControlSettings control, List<string> errors)
        {
            if (control == null || !control.enabled) return;
            if (!Enum.IsDefined(typeof(CombatLocomotionSpeedSource), control.speedSource)) errors.Add("移动控制：速度来源无效");
            if (control.speedSource == CombatLocomotionSpeedSource.LegacyGait &&
                (!CombatValidation.Finite(control.walkSpeed) || control.walkSpeed < 0 || !CombatValidation.Finite(control.runSpeed) || control.runSpeed < control.walkSpeed))
                errors.Add("移动控制：走路速度必须非负，跑步速度不能小于走路速度");
            if (control.speedSource != CombatLocomotionSpeedSource.LegacyGait &&
                (!CombatValidation.Finite(control.targetSpeed) || control.targetSpeed < 0 || !CombatValidation.Finite(control.acceleration) || control.acceleration < 0))
                errors.Add("移动控制：目标速度与加速度必须为有限非负数（加速度为零表示立即达到目标）");
            if (!CombatValidation.Finite(control.turnSpeed) || control.turnSpeed < 0 || !CombatValidation.Finite(control.deceleration) || control.deceleration <= 0)
                errors.Add("移动控制：转向速度必须非负，减速速度必须为有限正数");
            if (!CombatValidation.Finite(control.quickTurnSeconds) || control.quickTurnSeconds <= 0 || !CombatValidation.Finite(control.quickTurnMinAngle) || control.quickTurnMinAngle < 0 || control.quickTurnMinAngle > 180)
                errors.Add("移动控制：快速转向检测时间必须为有限正数，最小角度必须位于零至一百八十度");
        }

        static void ValidateSettings(CombatLocomotionTransitionSettings settings, CombatLocomotionStateBinding target, string prefix, List<string> errors)
        {
            if (settings == null) { errors.Add(prefix + "衔接策略配置不存在"); return; }
            if (!Enum.IsDefined(typeof(CombatLocomotionTransitionMode), settings.mode)) errors.Add(prefix + "衔接方式无效");
            if (!CombatValidation.Finite(settings.blendSeconds) || settings.blendSeconds < 0) errors.Add(prefix + "混合秒数必须是有限非负数");
            if (settings.mode == CombatLocomotionTransitionMode.FixedStart)
            {
                if (!ValidClipTime(target, settings.targetStartTime)) errors.Add(prefix + "固定起点必须位于目标素材范围内（使用素材秒数）");
            }
            else if (settings.mode == CombatLocomotionTransitionMode.FootstepSync && settings.useTargetAnchor && (!Enum.IsDefined(typeof(CombatFoot), settings.anchorFoot) || !ValidClipTime(target, settings.targetAnchorTime))) errors.Add(prefix + "目标脚步锚点的脚或素材时间无效");
        }

        static bool ValidClipTime(CombatLocomotionStateBinding binding, float time) => CombatValidation.Finite(time) && time >= 0 &&
            (binding == null || binding.footstepProfile && time <= binding.footstepProfile.Duration);
        static bool Unit(float value) => CombatValidation.Finite(value) && value >= 0 && value <= 1;
        static bool ValidRange(float min, float max, float lower, float upper) => CombatValidation.Finite(min) && CombatValidation.Finite(max) && min >= lower && max >= min && max <= upper;

        public static bool IsSourceWindowOpen(CombatLocomotionTransitionRule rule, float normalizedTime, bool looping)
        {
            if (rule == null || !CombatValidation.Finite(normalizedTime) || normalizedTime < 0) return false;
            if (!rule.useSourceWindow) return true;
            float phase = looping ? Mathf.Repeat(normalizedTime, 1) : Mathf.Clamp01(normalizedTime);
            const float epsilon = .000001f;
            return rule.windowStart <= rule.windowEnd ? phase >= rule.windowStart - epsilon && phase <= rule.windowEnd + epsilon :
                looping && (phase >= rule.windowStart - epsilon || phase <= rule.windowEnd + epsilon);
        }

        // Pure admission/priority/window evaluation. It never seeks, starts a transition, or
        // changes a speed parameter; the driver performs actual Controller/contact checks.
        public static bool TrySelect(CombatLocomotionProfile profile, string sourceId, float normalizedTime,
            CombatLocomotionRequest request, out CombatLocomotionDecision decision)
        {
            decision = new CombatLocomotionDecision { Status = CombatLocomotionDecisionStatus.Rejected };
            var errors = new List<string>();
            if (!Validate(profile, errors)) { decision.Reason = string.Join("；", errors); return false; }
            var source = profile.Find(sourceId);
            if (source == null) { decision.Reason = "当前控制器状态没有对应的移动绑定"; return false; }
            if (request == null || string.IsNullOrWhiteSpace(request.intentId) && string.IsNullOrWhiteSpace(request.ruleId) || !CombatValidation.Finite(request.speed) || request.speed < 0 ||
                !CombatValidation.Finite(request.movingInputSeconds) || request.movingInputSeconds < 0 ||
                !CombatValidation.Finite(request.sourceStateSeconds) || request.sourceStateSeconds < 0 ||
                !CombatValidation.Finite(request.turnAngle) || Mathf.Abs(request.turnAngle) > 180 || !CombatValidation.Finite(request.elapsedSeconds) || request.elapsedSeconds < 0 ||
                !CombatValidation.Finite(normalizedTime) || normalizedTime < 0 || !CombatValidation.Finite(request.previousNormalizedTime) || request.previousNormalizedTime < -1 ||
                !CombatValidation.Finite(request.departureNormalizedTime) || request.departureNormalizedTime < -1)
            { decision.Reason = "移动请求的意图、速度、转向角、相位或累计等待时间无效"; return false; }
            var matches = new List<CombatLocomotionTransitionRule>();
            string denied = "当前来源没有符合该意图的已启用移动衔接";
            foreach (var rule in profile.transitions ?? new List<CombatLocomotionTransitionRule>())
            {
                bool exact = !string.IsNullOrWhiteSpace(request.ruleId);
                if (!rule.enabled || rule.sourceId != sourceId ||
                    (exact ? rule.id != request.ruleId : rule.trigger != CombatLocomotionTrigger.Intent || !string.Equals(rule.intentId, request.intentId, StringComparison.Ordinal))) continue;
                if (rule.useSpeedRange && (request.speed < rule.minSpeed || request.speed > rule.maxSpeed)) { denied = "移动速度不在规则要求范围内"; continue; }
                if (rule.useMovingInputDuration && request.movingInputSeconds + .000001f < rule.minimumMovingInputSeconds)
                { denied = "连续移动输入尚未达到规则要求时长"; continue; }
                if (rule.trigger == CombatLocomotionTrigger.StateDuration && request.sourceStateSeconds + .000001f < rule.minimumSourceStateSeconds)
                { denied = "来源状态尚未达到规则要求持续时长"; continue; }
                float angle = Mathf.Abs(request.turnAngle);
                if (rule.useTurnAngleRange && (angle < rule.minTurnAngle || angle > rule.maxTurnAngle)) { denied = "转向角不在规则要求范围内"; continue; }
                if (rule.groundedRequirement == CombatLocomotionGroundedRequirement.Grounded && !request.grounded || rule.groundedRequirement == CombatLocomotionGroundedRequirement.Airborne && request.grounded) { denied = "角色落地状态不符合规则要求"; continue; }
                if (!CombatConditions.Evaluate(rule.conditions, request.conditionContext, request.registeredConditions, out var reason)) { denied = reason; continue; }
                if (matches.Count == 0 || rule.priority > matches[0].priority) { matches.Clear(); matches.Add(rule); }
                else if (rule.priority == matches[0].priority) matches.Add(rule);
            }
            if (matches.Count == 0) { decision.Reason = denied; return false; }
            decision.Priority = matches[0].priority;
            if (matches.Count > 1)
            {
                decision.Status = CombatLocomotionDecisionStatus.Ambiguous;
                var names = new List<string>(); foreach (var rule in matches) names.Add(rule.displayName);
                decision.Reason = "同优先级移动规则同时满足，无法唯一选择：" + string.Join("、", names) + "；请调整优先级或条件";
                return false;
            }
            decision.Rule = matches[0];
            if (Expired(decision.Rule, request.elapsedSeconds, decision)) return false;
            float admissionPhase = normalizedTime;
            if (decision.Rule.departureMode == CombatLocomotionDepartureMode.NextFootstep)
            {
                float departure = request.departureNormalizedTime;
                if (departure < 0 && !CombatLocomotionDeparture.TryGetNextEvent(source.footstepProfile, decision.Rule.departureEvent, normalizedTime, out departure, out var eventReason))
                { decision.Reason = eventReason; return false; }
                decision.DepartureNormalizedTime = departure;
                if (!CombatLocomotionDeparture.HasReached(request.previousNormalizedTime, normalizedTime, departure))
                { Unavailable(decision.Rule, request.elapsedSeconds, "等待下一次" + CombatLocomotionDeparture.EventName(decision.Rule.departureEvent), decision); return false; }
                admissionPhase = departure;
            }
            if (!IsSourceWindowOpen(decision.Rule, admissionPhase, source.footstepProfile && source.footstepProfile.looping))
            { Unavailable(decision.Rule, request.elapsedSeconds, "当前来源相位不在允许的衔接窗口内", decision); return false; }
            decision.Status = CombatLocomotionDecisionStatus.Ready;
            decision.Reason = "已唯一选出移动衔接规则；实际播放仍需控制器与脚步检查";
            return true;
        }

        internal static bool Expired(CombatLocomotionTransitionRule rule, float elapsed, CombatLocomotionDecision decision)
        {
            if ((rule.unavailableMode != CombatLocomotionUnavailableMode.Wait && rule.departureMode != CombatLocomotionDepartureMode.NextFootstep) || elapsed < rule.maxWaitSeconds) return false;
            decision.Status = CombatLocomotionDecisionStatus.Expired;
            decision.Reason = "移动请求已超过最长等待时间，请重新发起意图";
            decision.WaitSecondsRemaining = 0;
            return true;
        }

        internal static void Unavailable(CombatLocomotionTransitionRule rule, float elapsed, string reason, CombatLocomotionDecision decision)
        {
            if (Expired(rule, elapsed, decision)) return;
            bool wait = rule.unavailableMode == CombatLocomotionUnavailableMode.Wait || rule.departureMode == CombatLocomotionDepartureMode.NextFootstep;
            decision.Status = wait ? CombatLocomotionDecisionStatus.Waiting : CombatLocomotionDecisionStatus.Rejected;
            decision.WaitSecondsRemaining = wait ? Mathf.Max(0, rule.maxWaitSeconds - elapsed) : 0;
            decision.Reason = wait ? reason + "；请保留累计等待时间，在角色状态或条件变化后重试" : reason;
        }
    }
}
