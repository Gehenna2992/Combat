using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace CombatEditor.Authoring
{
    [InitializeOnLoad]
    public static class CombatLocomotionControllerValidation
    {
        static CombatLocomotionControllerValidation() => CombatLocomotionProfile.EditorValidate = profile => Validate(profile);
        public sealed class ExecutionWarning
        {
            public CombatLocomotionTransitionRule Rule { get; internal set; }
            public string Message { get; internal set; }
        }

        // Keep rule-specific execution risks separate from binding errors: one unavailable
        // transition must not prevent the rest of a valid movement network from running.
        public static List<ExecutionWarning> GetExecutionWarnings(CombatLocomotionProfile profile)
        {
            var warnings = new List<ExecutionWarning>();
            if (!profile) return warnings;
            foreach (var state in profile.states ?? new List<CombatLocomotionStateBinding>())
                if (state != null && state.adaptAnimationRate && state.IsValidated(profile) &&
                    (string.IsNullOrWhiteSpace(state.speedParameter) || state.validation?.dedicatedSpeedParameter != true))
                    warnings.Add(new ExecutionWarning { Message = state.displayName + "：动画速度适配需要专属 float 播放倍率参数。当前适配不会执行，基础移动仍可运行。" });
            if (profile.transitions == null) return warnings;
            foreach (var rule in profile.transitions)
            {
                if (rule == null || !rule.enabled) continue;
                var source = profile.Find(rule.sourceId); var target = profile.Find(rule.targetId);
                var settings = rule.EffectiveSettings;
                string prefix = rule.displayName + "：";
                if (source != target && settings != null && settings.mode == CombatLocomotionTransitionMode.FootstepSync &&
                    settings.blendSeconds > 0 && settings.synchronizeRate && target != null && target.IsValidated(profile) &&
                    (string.IsNullOrWhiteSpace(target.speedParameter) || !target.validation.dedicatedSpeedParameter))
                    warnings.Add(new ExecutionWarning { Rule = rule, Message = prefix +
                        "已启用混合期速度协调，但目标「" + target.displayName + "」没有专属浮点 Speed 参数，运行时会拒绝此衔接。请关闭速度协调，或绑定仅供目标状态使用的速度参数；停步返回 Idle 可使用“指定目标起点”。" });
                var feet = source?.footstepProfile;
                if (rule.departureMode != CombatLocomotionDepartureMode.NextFootstep || !feet || !feet.looping ||
                    !CombatValidation.Finite(feet.Duration) || feet.Duration <= 0 || feet.markers == null ||
                    !CombatValidation.Finite(source.baselineSpeed) || source.baselineSpeed <= 0 ||
                    !CombatValidation.Finite(rule.maxWaitSeconds) || rule.maxWaitSeconds <= 0) continue;
                var times = new List<float>();
                foreach (var marker in feet.markers)
                    if (marker != null && marker.kind == rule.departureEvent && CombatValidation.Finite(marker.time) && marker.time >= 0 && marker.time <= feet.Duration)
                        times.Add(Mathf.Repeat(marker.time, feet.Duration));
                if (times.Count == 0) continue;
                times.Sort();
                float gap = feet.Duration - times[times.Count - 1] + times[0];
                for (int i = 1; i < times.Count; i++) gap = Mathf.Max(gap, times[i] - times[i - 1]);
                float rate = source.baselineSpeed;
                if (!string.IsNullOrWhiteSpace(source.speedParameter) && profile.controller is AnimatorController controller)
                {
                    var parameter = Array.Find(controller.parameters, value => value.name == source.speedParameter && value.type == AnimatorControllerParameterType.Float);
                    if (parameter != null && CombatValidation.Finite(parameter.defaultFloat) && parameter.defaultFloat > 0) rate *= parameter.defaultFloat;
                }
                if (source.adaptAnimationRate) rate *= source.minimumAnimationRate;
                float wait = gap / rate;
                if (rule.maxWaitSeconds + .0001f < wait)
                    warnings.Add(new ExecutionWarning { Rule = rule, Message = prefix +
                        "最长等待 " + rule.maxWaitSeconds.ToString("F2") + " 秒，短于下一次脚步标记可能需要的 " + wait.ToString("F2") +
                        " 秒（按来源默认播放速度估算），部分松键时机会超时而无法停步。建议至少设为 " + (Mathf.Ceil((wait + .1f) * 100) / 100).ToString("F2") + " 秒；若运行时降低播放速度，还需相应增加。" });
            }
            return warnings;
        }

        public static List<string> Validate(CombatLocomotionProfile profile, bool compile = true)
        {
            var errors = new List<string>();
            if (!profile) { errors.Add("未选择移动状态绑定"); return errors; }
            var controller = profile.controller as AnimatorController;
            if (!controller) { errors.Add("请选择直接的 Animator Controller；当前不支持覆盖控制器"); return errors; }
            if (!CombatValidation.Finite(profile.minimumRateScale) || !CombatValidation.Finite(profile.maximumRateScale) ||
                profile.minimumRateScale <= 0 || profile.maximumRateScale < profile.minimumRateScale)
                errors.Add("速度协调倍率范围必须是有限正数，且最大值不小于最小值");
            if (profile.states == null || profile.states.Count == 0) { errors.Add("至少配置一个移动状态绑定"); return errors; }
            var ids = new HashSet<string>(); var paths = new HashSet<string>();
            var proofs = new Dictionary<CombatLocomotionStateBinding, CombatLocomotionStateValidation>();
            foreach (var binding in profile.states)
            {
                if (binding == null) { errors.Add("存在空移动状态绑定"); continue; }
                string prefix = binding.displayName + "：";
                if (!profile.footstepSet || !profile.footstepSet.Contains(binding.footstepProfile))
                    errors.Add(prefix + "请从关联脚步集选择素材");
                if (string.IsNullOrWhiteSpace(binding.id) || !ids.Add(binding.id)) errors.Add(prefix + "绑定标识缺失或重复");
                if (binding.layer < 0 || binding.layer >= controller.layers.Length) { errors.Add(prefix + "控制器层索引无效"); continue; }
                if (!paths.Add(binding.layer + ":" + binding.stateFullPath)) errors.Add(prefix + "同一控制器状态被重复绑定");
                var layer = controller.layers[binding.layer];
                if (!layer.stateMachine) { errors.Add(prefix + "控制器层缺少根状态机"); continue; }
                // A script can rename the layer without renaming its root state machine.
                // Unity's playable then resolves hashes using the root name, not the visible
                // layer name. Require the names to agree before certifying a full state path.
                if (layer.stateMachine.name != layer.name)
                    errors.Add(prefix + "控制器层名称与根状态机名称不一致，请先统一名称再配置完整状态路径");
                if (layer.syncedLayerIndex >= 0) errors.Add(prefix + "同步层由其他层控制，不能独立规划脚步");
                if (layer.blendingMode != AnimatorLayerBlendingMode.Override) errors.Add(prefix + "移动同步只支持覆盖层");
                var all = new List<StatePath>(); var machines = new List<AnimatorStateMachine>();
                Collect(layer.stateMachine, layer.name, all, machines);
                var found = all.Find(item => item.path == binding.stateFullPath);
                if (found.state == null) { errors.Add(prefix + "完整状态路径不存在，请包含层名和子状态机名称"); continue; }
                var state = found.state;
                if (state.motion is BlendTree) errors.Add(prefix + "BlendTree 的子素材相位尚未统一，当前只支持单动画片段状态");
                else if (!(state.motion is AnimationClip clip) || !binding.footstepProfile || clip != binding.footstepProfile.clip)
                    errors.Add(prefix + "控制器状态的动画片段与脚步配置不一致");
                if (state.mirror || state.mirrorParameterActive) errors.Add(prefix + "镜像会交换左右脚，当前绑定不接受镜像状态或镜像参数");
                if (!CombatValidation.Finite(state.cycleOffset) || Mathf.Abs(state.cycleOffset) > .0001f || state.cycleOffsetParameterActive || state.timeParameterActive)
                    errors.Add(prefix + "状态的周期偏移或时间参数会覆盖规划起点，请使用零周期偏移且关闭时间参数");
                if (!CombatValidation.Finite(binding.baselineSpeed) || !CombatValidation.Finite(state.speed) || binding.baselineSpeed <= 0 || Mathf.Abs(state.speed - binding.baselineSpeed) > .0001f)
                    errors.Add(prefix + "基准速度必须与状态固定 Speed 一致，且为正数");
                if (state.transitions.Length != 0 || machines.Exists(machine => machine.anyStateTransitions.Length != 0 || machine.entryTransitions.Length != 0))
                    errors.Add(prefix + "存在自动过渡或 Any State／入口过渡，与外部脚步规划冲突，请使用由规划器独立控制的状态");
                // Fixed-start rules bind an animation without pretending it has a cyclic gait.
                // Pair previews and phase-sync rules require complete contact data.
                if (RequiresFootsteps(profile, binding.id))
                {
                    var footErrors = new List<string>(); CombatFootstepPlanner.Validate(binding.footstepProfile, footErrors);
                    foreach (var error in footErrors) errors.Add(prefix + error);
                }
                else if (!binding.footstepProfile || !binding.footstepProfile.clip ||
                    !CombatValidation.Finite(binding.footstepProfile.Duration) || binding.footstepProfile.Duration <= 0)
                    errors.Add(prefix + "状态绑定的动画素材必须具有有限正时长");
                if (binding.footstepProfile && binding.footstepProfile.clip && binding.footstepProfile.looping != binding.footstepProfile.clip.isLooping)
                    errors.Add(prefix + "脚步配置的循环方式必须与控制器动画素材的循环设置一致");
                bool hasSpeed = !string.IsNullOrWhiteSpace(binding.speedParameter);
                bool dedicated = false;
                if (state.speedParameterActive != hasSpeed || hasSpeed && state.speedParameter != binding.speedParameter)
                    errors.Add(prefix + "速度参数必须与状态启用的 Speed 参数一致");
                if (hasSpeed)
                {
                    var parameter = Array.Find(controller.parameters, item => item.name == binding.speedParameter);
                    if (parameter == null || parameter.type != AnimatorControllerParameterType.Float || !CombatValidation.Finite(parameter.defaultFloat) || parameter.defaultFloat <= 0)
                        errors.Add(prefix + "状态速度参数必须是默认值大于零的浮点参数");
                    int users = 0;
                    bool otherUse = false;
                    foreach (var checkLayer in controller.layers)
                    {
                        var checks = new List<StatePath>(); var checkMachines = new List<AnimatorStateMachine>();
                        Collect(checkLayer.stateMachine, checkLayer.name, checks, checkMachines);
                        foreach (var check in checks)
                        {
                            var checkedState = check.state;
                            if (checkedState.speedParameterActive && checkedState.speedParameter == binding.speedParameter) users++;
                            if (checkedState.mirrorParameterActive && checkedState.mirrorParameter == binding.speedParameter ||
                                checkedState.timeParameterActive && checkedState.timeParameter == binding.speedParameter ||
                                checkedState.cycleOffsetParameterActive && checkedState.cycleOffsetParameter == binding.speedParameter ||
                                UsesParameter(checkedState.motion as BlendTree, binding.speedParameter)) otherUse = true;
                            foreach (var transition in checkedState.transitions)
                                foreach (var condition in transition.conditions) if (condition.parameter == binding.speedParameter) otherUse = true;
                        }
                        foreach (var machine in checkMachines)
                        {
                            foreach (var transition in machine.anyStateTransitions)
                                foreach (var condition in transition.conditions) if (condition.parameter == binding.speedParameter) otherUse = true;
                            foreach (var transition in machine.entryTransitions)
                                foreach (var condition in transition.conditions) if (condition.parameter == binding.speedParameter) otherUse = true;
                            foreach (var child in machine.stateMachines)
                                foreach (var transition in machine.GetStateMachineTransitions(child.stateMachine))
                                    foreach (var condition in transition.conditions) if (condition.parameter == binding.speedParameter) otherUse = true;
                        }
                    }
                    dedicated = users == 1 && !otherUse;
                }
                proofs[binding] = new CombatLocomotionStateValidation
                {
                    controller = profile.controller, stateFullPath = binding.stateFullPath, layer = binding.layer,
                    clip = binding.footstepProfile ? binding.footstepProfile.clip : null, speedParameter = binding.speedParameter,
                    baselineSpeed = binding.baselineSpeed, dedicatedSpeedParameter = dedicated
                };
            }
            CombatLocomotionRules.Validate(profile, errors);
            if (compile)
            {
                bool changed = false;
                foreach (var binding in profile.states)
                    if (binding != null)
                    {
                        var next = errors.Count == 0 && proofs.TryGetValue(binding, out var proof) ? proof : null;
                        if (!Equivalent(binding.validation, next)) { binding.validation = next; changed = true; }
                    }
                if (changed) EditorUtility.SetDirty(profile);
            }
            return errors;
        }
        static bool RequiresFootsteps(CombatLocomotionProfile profile, string stateId)
        {
            if (profile.transitions == null || profile.transitions.Count == 0) return true;
            foreach (var rule in profile.transitions)
                if (rule != null && rule.enabled && (rule.sourceId == stateId || rule.targetId == stateId) &&
                    rule.EffectiveSettings != null && rule.EffectiveSettings.mode == CombatLocomotionTransitionMode.FootstepSync)
                    return true;
            return false;
        }
        struct StatePath { public string path; public AnimatorState state; }
        static bool Equivalent(CombatLocomotionStateValidation a, CombatLocomotionStateValidation b) =>
            a == b || a != null && b != null && a.controller == b.controller && a.stateFullPath == b.stateFullPath &&
            a.layer == b.layer && a.clip == b.clip && a.speedParameter == b.speedParameter &&
            a.baselineSpeed == b.baselineSpeed && a.dedicatedSpeedParameter == b.dedicatedSpeedParameter;
        static bool UsesParameter(BlendTree tree, string parameter)
        {
            if (!tree) return false;
            if (tree.blendParameter == parameter || tree.blendParameterY == parameter) return true;
            foreach (var child in tree.children)
                if (child.directBlendParameter == parameter || UsesParameter(child.motion as BlendTree, parameter)) return true;
            return false;
        }
        internal static AnimationClip FindStateClip(CombatLocomotionProfile profile, CombatLocomotionStateBinding binding)
        {
            if (!(profile.controller is AnimatorController controller)) return null;
            var layers = controller.layers;
            if (binding.layer < 0 || binding.layer >= layers.Length) return null;
            var layer = layers[binding.layer];
            if (!layer.stateMachine) return null;
            var states = new List<StatePath>();
            Collect(layer.stateMachine, layer.name, states, new List<AnimatorStateMachine>());
            return states.Find(item => item.path == binding.stateFullPath).state?.motion as AnimationClip;
        }

        static void Collect(AnimatorStateMachine machine, string path, List<StatePath> states, List<AnimatorStateMachine> machines)
        {
            machines.Add(machine);
            foreach (var child in machine.states) states.Add(new StatePath { path = path + "." + child.state.name, state = child.state });
            foreach (var child in machine.stateMachines) Collect(child.stateMachine, path + "." + child.stateMachine.name, states, machines);
        }
    }
}
