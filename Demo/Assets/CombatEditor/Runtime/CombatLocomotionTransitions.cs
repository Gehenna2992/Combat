using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatLocomotionTransitionMode { FootstepSync = 0, FixedStart = 1 }
    public enum CombatLocomotionGroundedRequirement { Any, Grounded, Airborne }
    public enum CombatLocomotionUnavailableMode { Reject, Wait }
    public enum CombatLocomotionDecisionStatus { Rejected, Ready, Waiting, Started, Expired }
    public enum CombatLocomotionTrigger { MovementInput = 1, MovementStopped, QuickTurn, StateEnding, ActionCompleted, StateDuration, ActionMovementInterrupted }
    public enum CombatLocomotionInputRequirement { Any, Moving, Stationary }
    public enum CombatLocomotionStateRole { Unspecified, Idle, Start, Loop, Turn, Stop }
    public enum CombatLocomotionDepartureMode { Immediate = 0, NextFootstep }

    [Serializable]
    public sealed class CombatLocomotionTransitionSettings
    {
        public CombatLocomotionTransitionMode mode;
        public float blendSeconds = .12f;
        public bool synchronizeRate;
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
        public bool requestAction;
        public string requestedActionId;
        public float actionBlendSeconds = .12f;
        public CombatLocomotionTrigger trigger = CombatLocomotionTrigger.MovementInput;
        public CombatLocomotionInputRequirement inputRequirement;
        public List<string> completedActionIds = new List<string>();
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
        public bool HasSourceWindow => trigger == CombatLocomotionTrigger.StateEnding || useSourceWindow;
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
        // Set after matching the source state and trigger.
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
        // first attempt. A new request starts at zero. No background playback.
        public float elapsedSeconds;
    }

    public sealed class CombatLocomotionDecision
    {
        public CombatLocomotionDecisionStatus Status { get; internal set; }
        public CombatLocomotionTransitionRule Rule { get; internal set; }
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
            ReportValidationErrors(profile, (message, _, __) => errors.Add(message));
            return errors.Count == before;
        }

        public static void ReportValidationErrors(CombatLocomotionProfile profile, Action<string, object, string> report)
        {
            if (!profile) { report("移动网络不存在", null, null); return; }
            ValidateControl(profile.control, (message, field) => report(message, null, field));
            bool automatic = profile.control != null && profile.control.enabled;
            CombatLocomotionStateBinding idle = null;
            int idleCount = 0;
            foreach (var binding in profile.states ?? new List<CombatLocomotionStateBinding>())
            {
                if (binding == null) continue;
                if (!Enum.IsDefined(typeof(CombatLocomotionStateRole), binding.role))
                    report(binding.displayName + "：状态用途无效", binding, nameof(binding.role));
                if (!Enum.IsDefined(typeof(CombatLocomotionMotionSource), binding.motionSource))
                    report(binding.displayName + "：位移来源无效", binding, nameof(binding.motionSource));
                if (binding.overrideMovementSpeed && (!CombatValidation.Finite(binding.movementSpeed) || binding.movementSpeed < 0))
                    report(binding.displayName + "：目标移动速度必须为有限非负数", binding, nameof(binding.movementSpeed));
                if (binding.adaptAnimationRate && (!CombatValidation.Finite(binding.animationReferenceSpeed) || binding.animationReferenceSpeed <= 0 ||
                    !CombatValidation.Finite(binding.minimumAnimationRate) || binding.minimumAnimationRate <= 0 ||
                    !CombatValidation.Finite(binding.maximumAnimationRate) || binding.maximumAnimationRate < binding.minimumAnimationRate))
                    report(binding.displayName + "：动画速度适配的参考速度和倍率范围无效", binding, nameof(binding.animationReferenceSpeed));
                if (automatic && binding.role == CombatLocomotionStateRole.Idle) { idle = binding; idleCount++; }
            }
            if (automatic && idleCount != 1)
            {
                report("自动移动需要指定唯一的待机 Idle 状态（当前 " + idleCount + " 个）。", null, nameof(CombatLocomotionControlSettings.enabled));
                idle = null;
            }
            if (profile.transitions == null) return;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in profile.transitions)
            {
                if (rule == null) { report("存在空移动衔接规则", null, null); continue; }
                string prefix = (string.IsNullOrWhiteSpace(rule.displayName) ? "移动衔接" : rule.displayName) + "：";
                void RuleError(string message, string field) => report(prefix + message, rule, field);
                if (string.IsNullOrWhiteSpace(rule.id) || !ids.Add(rule.id)) RuleError("规则标识缺失或重复", null);
                var source = profile.Find(rule.sourceId); var target = profile.Find(rule.targetId);
                if (rule.requestAction)
                {
                    if (source == null || idle != null && source.layer != idle.layer)
                        RuleError("自动动作需要与 Idle 同层的来源状态", nameof(rule.sourceId));
                    if (string.IsNullOrWhiteSpace(rule.requestedActionId))
                        RuleError("请选择要执行的战斗动作", nameof(rule.requestedActionId));
                    else if (profile.actionSet && !CombatConfigurationValidation.CollectActions(profile.actionSet, new List<string>())
                        .Exists(action => action?.id == rule.requestedActionId))
                        RuleError("执行动作不在关联动作集及其已挂载模组中", nameof(rule.requestedActionId));
                    if (!CombatValidation.Finite(rule.minimumSourceStateSeconds) || rule.minimumSourceStateSeconds <= 0)
                        RuleError("连续静止时长必须为有限正数", nameof(rule.minimumSourceStateSeconds));
                    if (!CombatValidation.Finite(rule.actionBlendSeconds) || rule.actionBlendSeconds < 0)
                        RuleError("动作混合时长必须为有限非负数", nameof(rule.actionBlendSeconds));
                    if (rule.useSpeedRange && !ValidRange(rule.minSpeed, rule.maxSpeed, 0, float.MaxValue))
                        RuleError("速度范围必须是有限非负数，且最大值不小于最小值", nameof(rule.minSpeed));
                    if (!Enum.IsDefined(typeof(CombatLocomotionGroundedRequirement), rule.groundedRequirement))
                        RuleError("落地要求无效", nameof(rule.groundedRequirement));
                    if (rule.conditions?.Count > 0) ValidateRuleConditions(rule, prefix, report);
                    continue;
                }
                else if (source == null || target == null) RuleError("来源或目标状态绑定不存在", source == null ? nameof(rule.sourceId) : nameof(rule.targetId));
                else
                {
                    if (source == target && rule.trigger != CombatLocomotionTrigger.ActionMovementInterrupted)
                        RuleError("只有普通移动打断规则可以回到同一个移动状态", nameof(rule.targetId));
                    if (source.layer != target.layer) RuleError("来源和目标必须处于同一控制器层", nameof(rule.targetId));
                    if (idle != null && rule.enabled && source.layer != idle.layer)
                        RuleError("自动移动规则必须与待机 Idle「" + idle.displayName + "」处于同一控制器层。", nameof(rule.sourceId));
                }
                if (!Enum.IsDefined(typeof(CombatLocomotionTrigger), rule.trigger) ||
                    !Enum.IsDefined(typeof(CombatLocomotionInputRequirement), rule.inputRequirement))
                    RuleError("自动触发方式或输入要求无效", nameof(rule.trigger));
                if (IsActionTrigger(rule.trigger) && (rule.completedActionIds == null || rule.completedActionIds.Count == 0 || rule.completedActionIds.Exists(string.IsNullOrWhiteSpace)))
                    RuleError((rule.trigger == CombatLocomotionTrigger.ActionCompleted ? "动作完成触发" : "普通移动打断触发") + "需要选择至少一个战斗动作", nameof(rule.completedActionIds));
                if (!Enum.IsDefined(typeof(CombatLocomotionDepartureMode), rule.departureMode)) RuleError("离开来源的时机无效", nameof(rule.departureMode));
                else if (rule.departureMode == CombatLocomotionDepartureMode.NextFootstep &&
                    !CombatLocomotionDeparture.TryGetNextEvent(source?.footstepProfile, rule.departureEvent, 0, out _, out var departureReason))
                    RuleError(departureReason, nameof(rule.departureEvent));
                if (rule.useSpeedRange && !ValidRange(rule.minSpeed, rule.maxSpeed, 0, float.MaxValue)) RuleError("速度范围必须是有限非负数，且最大值不小于最小值", nameof(rule.minSpeed));
                if (rule.useMovingInputDuration && (!CombatValidation.Finite(rule.minimumMovingInputSeconds) || rule.minimumMovingInputSeconds < 0))
                    RuleError("连续移动输入时长必须为有限非负数", nameof(rule.minimumMovingInputSeconds));
                if (rule.trigger == CombatLocomotionTrigger.StateDuration && (!CombatValidation.Finite(rule.minimumSourceStateSeconds) || rule.minimumSourceStateSeconds < 0))
                    RuleError("来源状态持续时长必须为有限非负数", nameof(rule.minimumSourceStateSeconds));
                if (rule.useTurnAngleRange && !ValidRange(rule.minTurnAngle, rule.maxTurnAngle, 0, 180)) RuleError("转向角范围必须位于零至一百八十度，且最大值不小于最小值", nameof(rule.minTurnAngle));
                if (!Enum.IsDefined(typeof(CombatLocomotionGroundedRequirement), rule.groundedRequirement)) RuleError("落地要求无效", nameof(rule.groundedRequirement));
                if (!Enum.IsDefined(typeof(CombatLocomotionUnavailableMode), rule.unavailableMode)) RuleError("不可用时的处理方式无效", nameof(rule.unavailableMode));
                if ((rule.unavailableMode == CombatLocomotionUnavailableMode.Wait || rule.departureMode == CombatLocomotionDepartureMode.NextFootstep) &&
                    (!CombatValidation.Finite(rule.maxWaitSeconds) || rule.maxWaitSeconds <= 0)) RuleError("最长等待秒数必须是有限正数", nameof(rule.maxWaitSeconds));
                if (rule.HasSourceWindow)
                {
                    if (!Unit(rule.windowStart) || !Unit(rule.windowEnd)) RuleError("来源窗口必须位于零至一的归一化相位范围内",
                        !Unit(rule.windowStart) ? nameof(rule.windowStart) : nameof(rule.windowEnd));
                    else if (rule.windowStart > rule.windowEnd && source != null && (!source.footstepProfile || !source.footstepProfile.looping)) RuleError("跨周期来源窗口只支持循环素材", nameof(rule.windowStart));
                }
                ValidateSettings(rule.EffectiveSettings, target, RuleError);
                if (rule.conditions?.Count > 0) ValidateRuleConditions(rule, prefix, report);
            }
        }

        static void ValidateRuleConditions(CombatLocomotionTransitionRule rule, string prefix, Action<string, object, string> report)
        {
            var errors = new List<string>();
            CombatConfigurationValidation.ValidateConditions(rule.conditions, errors, prefix);
            foreach (string message in errors) report(message, rule, nameof(rule.conditions));
        }

        static void ValidateControl(CombatLocomotionControlSettings control, Action<string, string> report)
        {
            if (control == null || !control.enabled) return;
            if (!Enum.IsDefined(typeof(CombatLocomotionSpeedSource), control.speedSource)) report("移动控制：速度来源无效", nameof(control.speedSource));
            if (!CombatValidation.Finite(control.targetSpeed) || control.targetSpeed < 0 || !CombatValidation.Finite(control.acceleration) || control.acceleration < 0)
                report("移动控制：目标速度与加速度必须为有限非负数（加速度为零表示立即达到目标）", nameof(control.targetSpeed));
            if (!CombatValidation.Finite(control.turnSpeed) || control.turnSpeed < 0 || !CombatValidation.Finite(control.deceleration) || control.deceleration <= 0)
                report("移动控制：转向速度必须非负，减速速度必须为有限正数", nameof(control.deceleration));
            if (!CombatValidation.Finite(control.quickTurnSeconds) || control.quickTurnSeconds <= 0 || !CombatValidation.Finite(control.quickTurnMinAngle) || control.quickTurnMinAngle < 0 || control.quickTurnMinAngle > 180)
                report("移动控制：快速转向检测时间必须为有限正数，最小角度必须位于零至一百八十度", nameof(control.quickTurnSeconds));
        }

        static void ValidateSettings(CombatLocomotionTransitionSettings settings, CombatLocomotionStateBinding target, Action<string, string> report)
        {
            if (settings == null) { report("衔接策略配置不存在", nameof(settings.mode)); return; }
            if (!Enum.IsDefined(typeof(CombatLocomotionTransitionMode), settings.mode)) report("衔接方式无效", nameof(settings.mode));
            if (!CombatValidation.Finite(settings.blendSeconds) || settings.blendSeconds < 0) report("混合秒数必须是有限非负数", nameof(settings.blendSeconds));
            if (settings.mode == CombatLocomotionTransitionMode.FixedStart)
            {
                if (!ValidClipTime(target, settings.targetStartTime)) report("固定起点必须位于目标素材范围内（使用素材秒数）", nameof(settings.targetStartTime));
            }
            else if (settings.mode == CombatLocomotionTransitionMode.FootstepSync && settings.useTargetAnchor && (!Enum.IsDefined(typeof(CombatFoot), settings.anchorFoot) || !ValidClipTime(target, settings.targetAnchorTime))) report("目标脚步锚点的脚或素材时间无效", nameof(settings.targetAnchorTime));
        }

        static bool ValidClipTime(CombatLocomotionStateBinding binding, float time) => CombatValidation.Finite(time) && time >= 0 &&
            (binding == null || binding.footstepProfile && time <= binding.footstepProfile.Duration);
        static bool Unit(float value) => CombatValidation.Finite(value) && value >= 0 && value <= 1;
        static bool ValidRange(float min, float max, float lower, float upper) => CombatValidation.Finite(min) && CombatValidation.Finite(max) && min >= lower && max >= min && max <= upper;

        public static bool IsSourceWindowOpen(CombatLocomotionTransitionRule rule, float normalizedTime, bool looping)
        {
            if (rule == null || !CombatValidation.Finite(normalizedTime) || normalizedTime < 0) return false;
            if (!rule.HasSourceWindow) return true;
            float phase = looping ? Mathf.Repeat(normalizedTime, 1) : Mathf.Clamp01(normalizedTime);
            const float epsilon = .000001f;
            return rule.windowStart <= rule.windowEnd ? phase >= rule.windowStart - epsilon && phase <= rule.windowEnd + epsilon :
                looping && (phase >= rule.windowStart - epsilon || phase <= rule.windowEnd + epsilon);
        }

        // Evaluates conditions and the departure window for one selected rule. It never seeks, starts a transition, or
        // changes a speed parameter; the driver performs actual Controller/contact checks.
        public static bool TrySelect(CombatLocomotionProfile profile, string sourceId, float normalizedTime,
            CombatLocomotionRequest request, out CombatLocomotionDecision decision)
        {
            decision = new CombatLocomotionDecision { Status = CombatLocomotionDecisionStatus.Rejected };
            var errors = new List<string>();
            if (!Validate(profile, errors)) { decision.Reason = string.Join("；", errors); return false; }
            var source = profile.Find(sourceId);
            if (source == null) { decision.Reason = "当前控制器状态没有对应的移动绑定"; return false; }
            if (request == null || string.IsNullOrWhiteSpace(request.ruleId) || !CombatValidation.Finite(request.speed) || request.speed < 0 ||
                !CombatValidation.Finite(request.movingInputSeconds) || request.movingInputSeconds < 0 ||
                !CombatValidation.Finite(request.sourceStateSeconds) || request.sourceStateSeconds < 0 ||
                !CombatValidation.Finite(request.turnAngle) || Mathf.Abs(request.turnAngle) > 180 || !CombatValidation.Finite(request.elapsedSeconds) || request.elapsedSeconds < 0 ||
                !CombatValidation.Finite(normalizedTime) || normalizedTime < 0 || !CombatValidation.Finite(request.previousNormalizedTime) || request.previousNormalizedTime < -1 ||
                !CombatValidation.Finite(request.departureNormalizedTime) || request.departureNormalizedTime < -1)
            { decision.Reason = "移动请求的规则标识、数值或相位无效"; return false; }
            var rule = profile.FindTransition(request.ruleId);
            if (rule == null || !rule.enabled || rule.sourceId != sourceId)
            { decision.Reason = "当前来源没有对应的已启用移动规则"; return false; }
            if (rule.useSpeedRange && (request.speed < rule.minSpeed || request.speed > rule.maxSpeed))
            { decision.Reason = "移动速度不在规则要求范围内"; return false; }
            if (!rule.requestAction && rule.useMovingInputDuration && request.movingInputSeconds + .000001f < rule.minimumMovingInputSeconds)
            { decision.Reason = "连续移动输入尚未达到规则要求时长"; return false; }
            if ((rule.requestAction || rule.trigger == CombatLocomotionTrigger.StateDuration) && request.sourceStateSeconds + .000001f < rule.minimumSourceStateSeconds)
            { decision.Reason = "来源状态尚未达到规则要求持续时长"; return false; }
            float angle = Mathf.Abs(request.turnAngle);
            if (!rule.requestAction && rule.useTurnAngleRange && (angle < rule.minTurnAngle || angle > rule.maxTurnAngle))
            { decision.Reason = "转向角不在规则要求范围内"; return false; }
            if (rule.groundedRequirement == CombatLocomotionGroundedRequirement.Grounded && !request.grounded ||
                rule.groundedRequirement == CombatLocomotionGroundedRequirement.Airborne && request.grounded)
            { decision.Reason = "角色落地状态不符合规则要求"; return false; }
            if (!CombatConditions.Evaluate(rule.conditions, request.conditionContext, request.registeredConditions, out var reason))
            { decision.Reason = reason; return false; }
            decision.Rule = rule;
            if (decision.Rule.requestAction)
            {
                decision.Status = CombatLocomotionDecisionStatus.Ready;
                decision.Reason = "已选出待机动作";
                return true;
            }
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
            decision.Reason = "规则条件已满足，实际播放仍需控制器与脚步检查";
            return true;
        }

        internal static bool Expired(CombatLocomotionTransitionRule rule, float elapsed, CombatLocomotionDecision decision)
        {
            if ((rule.unavailableMode != CombatLocomotionUnavailableMode.Wait && rule.departureMode != CombatLocomotionDepartureMode.NextFootstep) || elapsed < rule.maxWaitSeconds) return false;
            decision.Status = CombatLocomotionDecisionStatus.Expired;
            decision.Reason = "移动请求已超过最长等待时间，请重新发起请求";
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
