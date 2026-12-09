using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public static class CombatLocomotionSpeed
    {
        public static float Target(CombatLocomotionControlSettings control, CombatLocomotionStateBinding state, CombatLocomotionGait legacyGait)
        {
            if (control.speedSource == CombatLocomotionSpeedSource.LegacyGait)
                return legacyGait == CombatLocomotionGait.Run ? control.runSpeed : control.walkSpeed;
            return control.speedSource == CombatLocomotionSpeedSource.StateTarget && state != null && state.overrideMovementSpeed
                ? state.movementSpeed : control.targetSpeed;
        }

        public static float Approach(float current, float target, CombatLocomotionControlSettings control, float delta)
        {
            if (delta <= 0) return current;
            if (target > current && control.acceleration == 0) return target;
            return Mathf.MoveTowards(current, target, (target > current ? control.acceleration : control.deceleration) * delta);
        }

        public static void InitializeNew(CombatLocomotionProfile profile)
        { profile.control ??= new CombatLocomotionControlSettings(); profile.control.speedSource = CombatLocomotionSpeedSource.StateTarget; }

        // Do not guess how to translate gait-history branches sharing the same trigger. Those
        // assets remain executable in compatibility mode until their conditions are made explicit.
        public static bool TryUpgrade(CombatLocomotionProfile profile, CombatLocomotionSpeedSource source, out string reason)
        {
            reason = "";
            if (!profile || profile.control == null || !System.Enum.IsDefined(typeof(CombatLocomotionSpeedSource), source))
            { reason = "移动绑定、运行控制或速度来源无效，未修改配置。"; return false; }
            var control = profile.control;
            if (source == CombatLocomotionSpeedSource.LegacyGait)
            { if (control.speedSource == source) return true; reason = "升级后的速度配置不能切回旧步态模式；可通过撤销恢复升级前资产。"; return false; }
            if (control.speedSource != CombatLocomotionSpeedSource.LegacyGait) { control.speedSource = source; return true; }
            if (source == CombatLocomotionSpeedSource.GlobalTarget)
            { reason = "请先升级为“当前状态目标速度”并核对走跑速度，再选择“统一目标速度”。统一模式会改变各状态的速度目标。"; return false; }
            var rules = profile.transitions ?? new List<CombatLocomotionTransitionRule>();
            var states = profile.states ?? new List<CombatLocomotionStateBinding>();
            // Disabled branches and unequal priorities still change meaning when gait admission disappears.
            foreach (var rule in rules)
                foreach (var other in rules)
                    if (rule != null && other != null && rule != other && rule.sourceId == other.sourceId &&
                        rule.requiredGait != other.requiredGait && ConditionsMayOverlap(rule, other))
                    { reason = "「" + rule.displayName + "」和「" + other.displayName + "」依赖旧步态区分。请先用不同触发方式或条件区分这两条规则，再升级。现有配置已保留。"; return false; }
            // Track possible legacy gait history before writing anything. A shared moving state
            // reached at both speeds cannot be represented by one state target without redesign.
            var gaitMasks = new Dictionary<string, int>();
            foreach (var state in states)
            {
                if (state == null || string.IsNullOrEmpty(state.id)) continue;
                bool hasIncoming = rules.Exists(rule => rule != null && rule.targetId == state.id);
                gaitMasks[state.id] = state.role == CombatLocomotionStateRole.Idle && control.resetModeWhenIdle ? 1 :
                    !hasIncoming ? (state.gait == CombatLocomotionGait.Run ? 2 : 1) : 0;
            }
            bool changed;
            do
            {
                changed = false;
                foreach (var rule in rules)
                {
                    if (rule == null || string.IsNullOrEmpty(rule.sourceId) || string.IsNullOrEmpty(rule.targetId) ||
                        !gaitMasks.TryGetValue(rule.sourceId, out int mask) || !gaitMasks.TryGetValue(rule.targetId, out int prior)) continue;
                    mask &= rule.requiredGait == CombatLocomotionGait.Walk ? 1 : rule.requiredGait == CombatLocomotionGait.Run ? 2 : 3;
                    if (mask == 0) continue;
                    if (rule.modeAfter != CombatLocomotionModeChange.Keep) mask = rule.modeAfter == CombatLocomotionModeChange.Run ? 2 : 1;
                    if (profile.Find(rule.targetId).role == CombatLocomotionStateRole.Idle && control.resetModeWhenIdle) mask = 1;
                    if ((prior | mask) != prior) { gaitMasks[rule.targetId] = prior | mask; changed = true; }
                }
            } while (changed);
            foreach (var state in states)
            {
                if (state == null || string.IsNullOrEmpty(state.id) || !gaitMasks.TryGetValue(state.id, out int mask) || mask != 3) continue;
                if (state.role != CombatLocomotionStateRole.Idle && state.role != CombatLocomotionStateRole.Stop &&
                    Mathf.Abs(control.walkSpeed - control.runSpeed) > .0001f)
                { reason = "「" + state.displayName + "」在旧规则中可能同时使用走路和跑步速度，无法安全转换为单一状态目标。请拆分状态或明确分支。现有配置已保留。"; return false; }
                if (rules.Exists(rule => rule != null && rule.sourceId == state.id && rule.requiredGait != CombatLocomotionGait.Any))
                { reason = "「" + state.displayName + "」的分支依赖旧步态记忆。请改用明确的输入或其他条件，再升级。现有配置已保留。"; return false; }
            }
            control.targetSpeed = control.walkSpeed;
            // Match the prior feel; acceleration can be authored after migration.
            control.acceleration = 0;
            var runStates = new HashSet<string>();
            foreach (var state in states)
                if (state != null && !string.IsNullOrEmpty(state.id) &&
                    gaitMasks.TryGetValue(state.id, out int mask) &&
                    (mask == 2 || mask == 0 && state.gait == CombatLocomotionGait.Run)) runStates.Add(state.id);
            foreach (var state in profile.states ?? new List<CombatLocomotionStateBinding>())
            {
                if (state == null) continue;
                if (!state.overrideMovementSpeed)
                { state.overrideMovementSpeed = true; state.movementSpeed = runStates.Contains(state.id) ? control.runSpeed : control.walkSpeed; }
                state.gait = CombatLocomotionGait.Any;
            }
            foreach (var rule in profile.transitions ?? new List<CombatLocomotionTransitionRule>())
                if (rule != null) { rule.requiredGait = CombatLocomotionGait.Any; rule.modeAfter = CombatLocomotionModeChange.Keep; }
            control.speedSource = source;
            return true;
        }

        static bool ConditionsMayOverlap(CombatLocomotionTransitionRule a, CombatLocomotionTransitionRule b)
        {
            if (a.trigger != b.trigger) return false;
            if (a.trigger == CombatLocomotionTrigger.Intent && a.intentId != b.intentId) return false;
            if (CombatLocomotionRules.IsActionTrigger(a.trigger) &&
                (a.completedActionIds == null || b.completedActionIds == null || !a.completedActionIds.Exists(b.completedActionIds.Contains))) return false;
            if (a.trigger != CombatLocomotionTrigger.ActionMovementInterrupted && a.inputRequirement != b.inputRequirement &&
                a.inputRequirement != CombatLocomotionInputRequirement.Any && b.inputRequirement != CombatLocomotionInputRequirement.Any) return false;
            if (a.groundedRequirement != b.groundedRequirement && a.groundedRequirement != CombatLocomotionGroundedRequirement.Any && b.groundedRequirement != CombatLocomotionGroundedRequirement.Any) return false;
            if (a.useSpeedRange && b.useSpeedRange && (a.maxSpeed < b.minSpeed || b.maxSpeed < a.minSpeed)) return false;
            if (a.useTurnAngleRange && b.useTurnAngleRange && (a.maxTurnAngle < b.minTurnAngle || b.maxTurnAngle < a.minTurnAngle)) return false;
            // Custom predicates and phase windows can change at runtime; retain compatibility if uncertain.
            return true;
        }
    }

    public sealed partial class CombatAnimationDriver
    {
        int movementRateHash;
        float movementRateSaved;
        bool movementRateOwned;

        public bool TryAdaptMovementAnimation(CombatLocomotionProfile profile, CombatLocomotionStateBinding binding, float speed, out string reason)
        {
            reason = "";
            if (!binding.adaptAnimationRate || binding.role == CombatLocomotionStateRole.Idle || binding.role == CombatLocomotionStateRole.Stop)
            { ReleaseMovementAnimationRate(); return true; }
            if (!binding.IsValidated(profile) || binding.validation?.dedicatedSpeedParameter != true || string.IsNullOrWhiteSpace(binding.speedParameter))
            { ReleaseMovementAnimationRate(); reason = binding.displayName + "：动画速度适配需要该状态专属的 float 播放倍率参数，请在 Controller 的状态 Speed Multiplier 中绑定并校验。"; return false; }
            if (IsCoordinatingLocomotion) return true;
            int hash = Hash(binding.speedParameter);
            if (movementRateOwned && movementRateHash != hash) ReleaseMovementAnimationRate();
            if (!movementRateOwned)
            {
                if (!TryGetFloat(binding.speedParameter, out movementRateSaved) || !CombatValidation.Finite(movementRateSaved) || movementRateSaved <= 0)
                { reason = binding.displayName + "：播放倍率参数必须为有限正数。"; return false; }
                movementRateHash = hash; movementRateOwned = true;
            }
            float rate = Mathf.Clamp(speed / binding.animationReferenceSpeed, binding.minimumAnimationRate, binding.maximumAnimationRate);
            controller.SetFloat(hash, movementRateSaved * rate);
            return true;
        }

        public void ReleaseMovementAnimationRate()
        {
            if (movementRateOwned && Parameter(movementRateHash, AnimatorControllerParameterType.Float))
                controller.SetFloat(movementRateHash, movementRateSaved);
            movementRateOwned = false;
        }
    }
}
