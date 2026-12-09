using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatAnimationDriver
    {
        // The combat layer supplies the outgoing pose. The underlying Controller switches
        // directly to the authored entry point, including when it is already in that state.
        public bool TryBeginMovementInterruptExit(CombatLocomotionProfile profile, CombatMovementInterruptExit exit,
            float blendSeconds, out CombatLocomotionStateBinding target, out float targetTime, out string reason)
        {
            target = null; targetTime = 0;
            if (exit == null) { reason = "打断窗口没有配置目标移动状态"; return LocomotionFailure(reason); }
            if (!CombatValidation.Finite(blendSeconds) || blendSeconds < 0)
            { reason = "打断混合时间无效"; return LocomotionFailure(reason); }
            if (!exit.TryResolveTarget(profile, out target, out targetTime, out reason)) return LocomotionFailure(reason);
            if (!TryPlayLocomotionState(profile, target.id, targetTime / target.footstepProfile.Duration, out reason)) return false;
            BeginFade(blendSeconds);
            if (blendSeconds == 0) Evaluate(0);
            LastLocomotionReason = reason = "「" + target.displayName + "」从素材 " + Number(targetTime) + " 秒起播";
            if (RuntimeDiagnostics.Enabled) RecordAnimation("移动打断衔接：" + reason, "战斗层淡出 " + Number(blendSeconds) + " 秒",
                CombatRuntimeDiagnosticCategory.Movement);
            return true;
        }

        // Authoring preview chooses a particular edge. Runtime admission conditions are
        // intentionally evaluated by TryRequestLocomotion, not by this explicit-edge API.
        public bool TryTransitionLocomotionRule(CombatLocomotionProfile profile, string ruleId,
            out CombatLocomotionTransitionPlan plan, out string reason)
            => TryExecuteLocomotionRule(profile, ruleId, out plan, out reason, out _);

        public bool TryRequestLocomotion(CombatLocomotionProfile profile, CombatLocomotionRequest request,
            out CombatLocomotionDecision decision)
        {
            decision = new CombatLocomotionDecision { Status = CombatLocomotionDecisionStatus.Rejected };
            if (!ValidateLocomotionProfile(profile, out var reason))
            { decision.Reason = reason; return LocomotionFailure(reason); }
            var errors = new List<string>();
            if (!CombatLocomotionRules.Validate(profile, errors))
            { decision.Reason = string.Join("；", errors); return LocomotionFailure(decision.Reason); }
            var selected = new List<CombatLocomotionDecision>();
            foreach (var binding in profile.states)
            {
                if (binding == null || binding.layer < 0 || binding.layer >= ControllerLayerCount) continue;
                if (binding.layer > 0 && controller.GetLayerWeight(binding.layer) <= 0) continue;
                var currentState = controller.GetCurrentAnimatorStateInfo(binding.layer);
                if (currentState.fullPathHash != binding.StateHash) continue;
                CombatLocomotionRules.TrySelect(profile, binding.id, currentState.normalizedTime, request, out var candidate);
                if (candidate.Rule == null && candidate.Status != CombatLocomotionDecisionStatus.Ambiguous)
                {
                    if (selected.Count == 0) decision = candidate;
                    continue;
                }
                if (selected.Count == 0 || candidate.Priority > selected[0].Priority)
                {
                    selected.Clear(); selected.Add(candidate);
                }
                else if (candidate.Priority == selected[0].Priority) selected.Add(candidate);
            }
            if (selected.Count == 0)
            {
                if (string.IsNullOrEmpty(decision.Reason)) decision.Reason = "当前控制器状态没有可用的移动意图规则";
                return LocomotionFailure(decision.Reason);
            }
            if (selected.Count > 1)
            {
                decision.Priority = selected[0].Priority;
                decision.Status = CombatLocomotionDecisionStatus.Ambiguous;
                decision.Reason = "多个可见控制器层存在同优先级移动规则，请调整优先级以明确意图目标";
                return LocomotionFailure(decision.Reason);
            }
            decision = selected[0];
            if (request != null && decision.DepartureNormalizedTime >= 0)
                request.departureNormalizedTime = decision.DepartureNormalizedTime;
            if (decision.Status != CombatLocomotionDecisionStatus.Ready) return LocomotionFailure(decision.Reason);
            if (!TryExecuteLocomotionRule(profile, decision.Rule.id, out var plan, out reason, out bool temporary, request))
            {
                if (temporary) CombatLocomotionRules.Unavailable(decision.Rule, request.elapsedSeconds, reason, decision);
                else { decision.Status = CombatLocomotionDecisionStatus.Rejected; decision.Reason = reason; }
                return LocomotionFailure(decision.Reason);
            }
            decision.Status = CombatLocomotionDecisionStatus.Started;
            decision.Plan = plan;
            decision.Reason = reason;
            decision.WaitSecondsRemaining = 0;
            return true;
        }

        bool TryExecuteLocomotionRule(CombatLocomotionProfile profile, string ruleId,
            out CombatLocomotionTransitionPlan plan, out string reason, out bool temporary, CombatLocomotionRequest request = null)
        {
            plan = null; temporary = false;
            if (!ValidateLocomotionProfile(profile, out reason)) return LocomotionFailure(reason);
            var errors = new List<string>();
            if (!CombatLocomotionRules.Validate(profile, errors))
            { reason = string.Join("；", errors); return LocomotionFailure(reason); }
            var rule = profile.FindTransition(ruleId);
            if (rule == null || !rule.enabled) { reason = "移动衔接规则不存在或已禁用"; return LocomotionFailure(reason); }
            var settings = rule.EffectiveSettings;
            bool requireFootsteps = settings.mode == CombatLocomotionTransitionMode.FootstepSync;
            var source = profile.Find(rule.sourceId); var target = profile.Find(rule.targetId);
            if (!ValidateLocomotionBinding(profile, source, out reason, requireFootsteps) ||
                !ValidateLocomotionBinding(profile, target, out reason, requireFootsteps)) return LocomotionFailure(reason);
            if (controller.IsInTransition(source.layer) || locomotionCoordinating)
            { temporary = true; reason = "控制器已有过渡，请等待结束或显式取消"; return LocomotionFailure(reason); }
            if (!ActualLocomotionState(source, false, out var currentState, out reason)) return LocomotionFailure(reason);
            float admissionPhase = currentState.normalizedTime;
            float lateSeconds = 0;
            if (request != null && rule.departureMode == CombatLocomotionDepartureMode.NextFootstep)
            {
                if (!CombatLocomotionDeparture.HasReached(request.previousNormalizedTime, currentState.normalizedTime, request.departureNormalizedTime))
                { temporary = true; reason = "等待下一次" + CombatLocomotionDeparture.EventName(rule.departureEvent); return LocomotionFailure(reason); }
                admissionPhase = request.departureNormalizedTime;
                float sourceSpeed = currentState.speed * currentState.speedMultiplier;
                if (!CombatValidation.Finite(sourceSpeed) || sourceSpeed <= 0)
                { reason = "来源实际播放速度必须是有限正数"; return LocomotionFailure(reason); }
                // The graph may have stepped over the event. Retain the scheduled absolute
                // phase and advance the target by the elapsed real seconds after that point.
                lateSeconds = Mathf.Max(0, currentState.normalizedTime - request.departureNormalizedTime) * source.footstepProfile.Duration / sourceSpeed;
            }
            if (!CombatLocomotionRules.IsSourceWindowOpen(rule, admissionPhase, source.footstepProfile.looping))
            { temporary = true; reason = "当前实际来源相位不在允许的衔接窗口内"; return LocomotionFailure(reason); }
            if (source == target)
                return TryResumeLocomotionRule(rule, source, currentState, lateSeconds, out plan, out reason, out temporary);
            if (requireFootsteps)
            {
                if (!RuleContactAvailable(profile, source, target, currentState, settings, out reason, out temporary)) return LocomotionFailure(reason);
                if (!TryTransitionLocomotion(profile, target.id, settings.blendSeconds, settings.synchronizeRate,
                    out plan, out reason, settings.useTargetAnchor ? settings.targetAnchorTime : -1, settings.anchorFoot)) return false;
                plan.Rule = rule; plan.Mode = settings.mode;
                return true;
            }
            float multiplier = 1;
            float startTime = settings.targetStartTime;
            if (!string.IsNullOrWhiteSpace(target.speedParameter) &&
                (!TryGetFloat(target.speedParameter, out multiplier) || !CombatValidation.Finite(multiplier) || multiplier <= 0))
            { reason = "目标状态速度参数必须具有有限正值"; return LocomotionFailure(reason); }
            float targetSpeed = target.baselineSpeed * multiplier;
            float targetTime = startTime + lateSeconds * targetSpeed;
            targetTime = target.footstepProfile.looping ? Mathf.Repeat(targetTime, target.footstepProfile.Duration) : Mathf.Min(targetTime, target.footstepProfile.Duration);
            float offset = targetTime / targetSpeed;
            if (!CombatValidation.Finite(targetSpeed) || targetSpeed <= 0 || !CombatValidation.Finite(offset))
            { reason = "目标实际播放速度或起播时间无效"; return LocomotionFailure(reason); }
            plan = new CombatLocomotionTransitionPlan
            {
                Source = source, Target = target, Rule = rule, Mode = settings.mode,
                TargetTime = targetTime, TargetSpeedMultiplier = multiplier,
                SynchronizesRate = false, BlendSeconds = settings.blendSeconds
            };
            locomotionPlan = plan; locomotionLayer = target.layer; locomotionTargetHash = target.StateHash;
            locomotionSpeedHash = Hash(target.speedParameter); locomotionSavedMultiplier = multiplier; locomotionElapsed = 0;
            locomotionCoordinating = false;
            // Fixed start is a real Controller transition, without a footstep match. Convert
            // clip seconds to target playback-clock seconds just as the phase matcher does.
            controller.CrossFadeInFixedTime(target.StateHash, settings.blendSeconds, target.layer, offset);
            EvaluateControllerGraph(0);
            if (!ActualLocomotionState(target, controller.IsInTransition(target.layer), out _, out reason))
            {
                controller.Play(source.StateHash, source.layer, currentState.normalizedTime); EvaluateControllerGraph(0);
                plan = null; locomotionPlan = null; return LocomotionFailure(reason);
            }
            LastLocomotionReason = reason = "已按规则在目标素材固定时间切入，保留目标原有播放速度";
            if (RuntimeDiagnostics.Enabled) RecordAnimation("开始固定起点移动动画衔接", LocomotionDescription(), CombatRuntimeDiagnosticCategory.Movement);
            ObserveAnimationState();
            return true;
        }

        bool TryResumeLocomotionRule(CombatLocomotionTransitionRule rule, CombatLocomotionStateBinding state,
            AnimatorStateInfo current, float lateSeconds, out CombatLocomotionTransitionPlan plan,
            out string reason, out bool temporary)
        {
            plan = null;
            reason = "";
            temporary = false;
            var settings = rule.EffectiveSettings;
            var footsteps = state.footstepProfile;
            float duration = footsteps.Duration;
            bool fixedStart = settings.mode == CombatLocomotionTransitionMode.FixedStart;
            float speed = current.speed * current.speedMultiplier;
            if (!CombatValidation.Finite(speed) || speed <= 0)
            { reason = "当前移动状态的播放速度必须是有限正数"; return LocomotionFailure(reason); }

            float targetTime;
            CombatFootstepMatch match = default;
            if (fixedStart)
            {
                targetTime = settings.targetStartTime + lateSeconds * speed;
                targetTime = footsteps.looping ? Mathf.Repeat(targetTime, duration) : Mathf.Min(targetTime, duration);
            }
            else
            {
                float sourceTime = current.normalizedTime * duration;
                if (!footsteps.looping) sourceTime = Mathf.Min(sourceTime, duration);
                if (settings.useTargetAnchor)
                {
                    if (!CombatFootstepPlanner.TryMatch(footsteps, sourceTime, footsteps,
                        settings.anchorFoot, settings.targetAnchorTime, out match, out reason))
                    { temporary = true; return LocomotionFailure(reason); }
                }
                else
                {
                    // Continuing the same clip uses its exact phase, even when several strides look alike.
                    if (!CombatFootstepPlanner.TryGetPhase(footsteps, CombatFoot.Left, sourceTime, out var left) ||
                        !CombatFootstepPlanner.TryGetPhase(footsteps, CombatFoot.Right, sourceTime, out var right))
                    { reason = "当前切点缺少完整的左右脚阶段，请检查脚步配置"; return LocomotionFailure(reason); }
                    var phase = left.contact || !right.contact ? left : right;
                    match = new CombatFootstepMatch
                    {
                        sourcePhase = phase, targetPhase = phase,
                        targetTime = footsteps.looping ? Mathf.Repeat(sourceTime, duration) : sourceTime,
                        targetRateRatio = 1, sourceLeftContact = left.contact, sourceRightContact = right.contact,
                        targetLeftContact = left.contact, targetRightContact = right.contact
                    };
                }
                targetTime = match.targetTime;
            }

            // The combat layer already fades out onto this state. A self-transition would mix the
            // same clip twice and make the controller's root-motion sampler track an ambiguous phase.
            if (fixedStart || settings.useTargetAnchor)
            {
                controller.Play(state.StateHash, state.layer, targetTime / duration);
                EvaluateControllerGraph(0);
                if (!ActualLocomotionState(state, false, out _, out reason)) return LocomotionFailure(reason);
            }
            plan = new CombatLocomotionTransitionPlan
            {
                Source = state, Target = state, Rule = rule, Mode = settings.mode, Match = match,
                TargetTime = targetTime, TargetSpeedMultiplier = current.speedMultiplier
            };
            LastLocomotionReason = reason = fixedStart || settings.useTargetAnchor
                ? "已按规则指定的位置恢复同一个移动状态" : "已在原脚步相位继续同一个移动状态";
            if (RuntimeDiagnostics.Enabled) RecordAnimation(reason, state.displayName + " · 目标素材 " + Number(targetTime) + " 秒",
                CombatRuntimeDiagnosticCategory.Movement);
            ObserveAnimationState();
            return true;
        }

        bool RuleContactAvailable(CombatLocomotionProfile profile, CombatLocomotionStateBinding source,
            CombatLocomotionStateBinding target, AnimatorStateInfo currentState, CombatLocomotionTransitionSettings settings,
            out string reason, out bool temporary)
        {
            temporary = false;
            float sourceTime = currentState.normalizedTime * source.footstepProfile.Duration;
            if (!CombatValidation.Finite(sourceTime) || sourceTime < 0 || !source.footstepProfile.looping && sourceTime > source.footstepProfile.Duration)
            { reason = "实际来源已超出非循环素材的可衔接范围"; return false; }
            CombatFootstepMatch match;
            bool matched = settings.useTargetAnchor
                ? CombatFootstepPlanner.TryMatch(source.footstepProfile, sourceTime, target.footstepProfile, settings.anchorFoot, settings.targetAnchorTime, out match, out reason)
                : CombatFootstepPlanner.TryMatch(source.footstepProfile, sourceTime, target.footstepProfile, out match, out reason);
            if (!matched) { temporary = true; return false; }
            float sourceSpeed = currentState.speed * currentState.speedMultiplier;
            if (!CombatValidation.Finite(sourceSpeed) || sourceSpeed <= 0) { reason = "来源实际播放速度必须是有限正数"; return false; }
            if (!settings.synchronizeRate || settings.blendSeconds <= 0) return true;
            if (string.IsNullOrWhiteSpace(target.speedParameter) || !target.validation.dedicatedSpeedParameter)
            { reason = "速度协调需要只用于目标状态的专属浮点 Speed 参数"; return false; }
            if (!TryGetFloat(target.speedParameter, out float saved) || !CombatValidation.Finite(saved) || saved <= 0)
            { reason = "目标状态速度参数必须具有有限正值"; return false; }
            float multiplier = sourceSpeed * match.targetRateRatio / target.baselineSpeed;
            float scale = multiplier / saved;
            if (!CombatValidation.Finite(scale) || scale < profile.minimumRateScale || scale > profile.maximumRateScale)
            { reason = "所需目标状态速度倍率超出配置的协调范围"; return false; }
            if (!RemainingContactSeconds(source.footstepProfile, sourceTime, sourceSpeed, out float sourceRemaining) ||
                !RemainingContactSeconds(target.footstepProfile, match.targetTime, target.baselineSpeed * multiplier, out float targetRemaining))
            { reason = "左右脚阶段剩余时间无效"; return false; }
            if (settings.blendSeconds > Mathf.Min(sourceRemaining, targetRemaining) + .00001f)
            { temporary = true; reason = "当前混合跨越左右脚接触事件，请等待可保持双脚相位的时机或缩短混合"; return false; }
            return true;
        }
    }
}
