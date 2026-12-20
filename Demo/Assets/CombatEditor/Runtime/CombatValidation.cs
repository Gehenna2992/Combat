using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    // Locations belong to one validation pass. Keep object identity even while IDs are invalid.
    public readonly struct CombatValidationTarget
    {
        public readonly CombatAction Action;
        public readonly object Item;
        public readonly string Field;

        public CombatValidationTarget(CombatAction action, object item, string field)
        { Action = action; Item = item; Field = field; }
    }

    public sealed class CombatValidationLocations
    {
        readonly Dictionary<int, CombatValidationTarget> targets = new Dictionary<int, CombatValidationTarget>();
        public bool TryGet(int index, out CombatValidationTarget target) => targets.TryGetValue(index, out target);

        // Nested checks bind the most specific field first. Parent checks only fill gaps.
        internal void Bind(int first, int end, CombatAction action, object item, string field = null)
        {
            for (int i = first; i < end; i++)
                targets.TryAdd(i, new CombatValidationTarget(action, item, field));
        }
    }

    public static class CombatValidation
    {
        public static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        public static List<string> Validate(CombatActionSet set)
            => Validate(set, null);

        // Bind diagnostics at their source. Display names can repeat across actions and modules.
        public static List<string> Validate(CombatActionSet set, Action<int, CombatAction, string> onActionError)
            => Validate(set, onActionError, null);

        public static List<string> Validate(CombatActionSet set, Action<int, CombatAction, string> onActionError, CombatValidationLocations locations)
        {
            var errors = new List<string>();
            if (set == null) { errors.Add("未选择动作集"); return errors; }
            if (set.schemaVersion != 1) errors.Add("动作集版本不受支持");
            if (set.authoringFps < 1 || set.authoringFps > 240) errors.Add("制作帧率应在 1～240 之间");
            CombatTargetingValidation.Validate(set, errors);
            if (set.actions == null || set.idleTransitions == null || set.modules == null)
            { errors.Add("动作、待机入口和模组列表不能为空"); return errors; }
            var definitions = CombatConfigurationValidation.CollectActions(set, errors);
            var comboGroups = CombatComboValidation.CollectGroups(set, definitions, new List<string>());
            var ids = new HashSet<string>();
            foreach (var action in definitions)
            {
                if (action != null && !string.IsNullOrWhiteSpace(action.id) && ids.Add(action.id)) continue;
                if (action != null) locations?.Bind(errors.Count, errors.Count + 1, action, action);
                errors.Add("动作标识缺失或重复");
            }
            CombatDefenseValidation.Validate(set, ids, errors);
            foreach (var edge in set.idleTransitions)
            {
                if (edge == null || !ids.Contains(edge.targetId ?? "") || edge.sequence == null || edge.sequence.Count == 0 ||
                    edge.sequence.Exists(token => token == null || string.IsNullOrEmpty(token.key) || !Enum.IsDefined(typeof(InputGesture), token.gesture)) ||
                    !Finite(edge.minimumHold) || edge.minimumHold < 0 || !Finite(edge.bufferSeconds) || edge.bufferSeconds < 0 ||
                    !Finite(edge.sequenceGap) || edge.sequenceGap <= 0 || !Finite(edge.blendSeconds) || edge.blendSeconds < 0 ||
                    !Finite(edge.targetStart) || edge.targetStart < 0 || (definitions.Find(item => item != null && item.id == edge.targetId) is CombatAction target && edge.targetStart >= target.duration))
                    errors.Add("待机输入入口配置无效");
                CombatConfigurationValidation.ValidateTransitionExtras(edge, set, errors, "待机入口：");
            }
            foreach (var action in definitions)
            {
                if (action == null) continue;
                string name = action.displayName + "：";
                int first = errors.Count;
                CombatTargetingValidation.ValidateAction(action, errors, name);
                int motionStart = errors.Count;
                CombatAnimationValidation.ValidateAction(action, errors, name, out int motionEnd, locations);
                locations?.Bind(motionStart, motionEnd, action, action, nameof(action.rootMotion));
                CombatPresentationValidation.Validate(action, errors, name, set.abilityLibrary);
                void ReportActionErrors()
                {
                    locations?.Bind(first, errors.Count, action, action);
                    if (onActionError == null) return;
                    for (int i = first; i < errors.Count; i++)
                        onActionError(i, action, i >= motionStart && i < motionEnd ? nameof(action.rootMotion) : null);
                }
                if (action.windows == null || action.transitions == null)
                { errors.Add(name + "窗口或派生列表不能为空"); ReportActionErrors(); continue; }
                if (!Finite(action.duration) || action.duration <= 0 || !Finite(action.playbackSpeed) || action.playbackSpeed <= 0)
                    errors.Add(name + "时长和播放速度必须是有限正数");
                if (!Finite(action.clipStart) || action.clipStart < 0 || !Finite(action.turnDegrees) ||
                    !Finite(action.displacement.x) || !Finite(action.displacement.y) || !Finite(action.displacement.z))
                    errors.Add(name + "动画起点、转向或位移无效");
                if (action.movementCurve == null) errors.Add(name + "缺少位移曲线");
                else foreach (var key in action.movementCurve.keys)
                    if (!Finite(key.time) || !Finite(key.value) || !Finite(key.inTangent) || !Finite(key.outTangent))
                        errors.Add(name + "位移曲线存在非有限数值");
                if (action.clip && action.clipStart >= action.clip.length) errors.Add(name + "动画起点超出片段");
                var windowIds = new HashSet<string>();
                foreach (var window in action.windows)
                {
                    if (window == null) { errors.Add(name + "存在空窗口"); continue; }
                    int windowStart = errors.Count;
                    if (string.IsNullOrEmpty(window.id) || !windowIds.Add(window.id)) errors.Add(name + "窗口标识缺失或重复");
                    if (!Range(window.start, window.end, action.duration))
                    {
                        locations?.Bind(errors.Count, errors.Count + 1, action, window, RangeField(window.start, action.duration));
                        errors.Add(name + window.displayName + "时间越界");
                    }
                    if (!Finite(window.radius) || window.radius <= 0 || !Finite(window.damage) || window.damage < 0 ||
                        !Finite(window.center.x) || !Finite(window.center.y) || !Finite(window.center.z)) errors.Add(name + "命中范围或伤害无效");
                    if (!Enum.IsDefined(typeof(CombatWindowKind), window.kind)) errors.Add(name + "窗口类型无效");
                    ValidateFeedback(window.feedback, errors);
                    CombatDefenseValidation.ValidateWindow(window, errors, name + window.displayName + "：", ids);
                    CombatHitGeometry.Validate(window, errors, name + window.displayName + "：");
                    if (window.kind == CombatWindowKind.Hit && window.requireBuffBranch &&
                        window.buffBranches?.Exists(branch => branch?.enabled == true) != true)
                        errors.Add(name + window.displayName + "：仅匹配 Buff 分支时检测需要至少一个启用的分支");
                    if (window.buffBranches != null)
                    {
                        var branchIds = new HashSet<string>();
                        foreach (var branch in window.buffBranches)
                        {
                            string label = name + window.displayName + "／" + (branch?.displayName ?? "Buff 分支") + "：";
                            int branchStart = errors.Count;
                            if (window.kind != CombatWindowKind.Hit) errors.Add(label + "仅命中窗口支持 Buff 分支");
                            bool valid = ValidateBuffBranch(branch, branchIds, set.abilityLibrary, errors, label);
                            if (branch != null) locations?.Bind(branchStart, errors.Count, action, branch);
                            if (!valid || window.kind != CombatWindowKind.Hit) continue;
                            var effective = window.ApplyBranch(branch);
                            branchStart = errors.Count;
                            bool attackOverride = branch.Overrides(CombatHitSettingsPage.Attack);
                            if (attackOverride || branch.overrideRadius)
                            {
                                CombatHitGeometry.Validate(effective, errors, label);
                                if (!Finite(effective.radius) || effective.radius <= 0) errors.Add(label + "命中半径必须为有限正数");
                                if (!Finite(effective.center.x) || !Finite(effective.center.y) || !Finite(effective.center.z))
                                    errors.Add(label + "命中位置必须为有限数值");
                            }
                            if ((attackOverride || branch.overrideDamage) && (!Finite(effective.damage) || effective.damage < 0))
                                errors.Add(label + "伤害必须为有限非负数");
                            if (attackOverride) CombatDefenseValidation.ValidateAttack(effective.attack, errors, label);
                            locations?.Bind(branchStart, errors.Count, action, branch, nameof(CombatHitSettings.attack));

                            branchStart = errors.Count;
                            bool feedbackOverride = branch.Overrides(CombatHitSettingsPage.Feedback);
                            if (feedbackOverride || branch.overrideFeedback) ValidateFeedback(effective.feedback, errors, label);
                            if (feedbackOverride)
                            {
                                if (!Enum.IsDefined(typeof(CombatImpactDirection), effective.impactDirection) ||
                                    effective.impactDirection == CombatImpactDirection.Custom && (!Finite(effective.impactAngle) || Mathf.Abs(effective.impactAngle) > 90))
                                    errors.Add(label + "命中特效方向或角度无效");
                                CombatDefenseValidation.ValidateOutcomeFeedback(effective, errors, label);
                            }
                            locations?.Bind(branchStart, errors.Count, action, branch, nameof(CombatHitSettings.feedback));
                        }
                    }
                    locations?.Bind(windowStart, errors.Count, action, window);
                }
                ValidateInterruptWindows(action, ids, set.locomotionProfile, errors, name, locations);
                var edgeIds = new HashSet<string>();
                var comboGroup = comboGroups.Find(group => group.id == action.comboGroupId);
                // Resolve copies normalize repairable input lists; diagnose private rules from their authoring data.
                foreach (var edge in action.transitions)
                {
                    int start = errors.Count;
                    CombatConfigurationValidation.ValidateTransitionExtras(edge, set, errors, name, action);
                    if (edge != null) locations?.Bind(start, errors.Count, action, edge);
                }
                foreach (var edge in CombatComboRules.EffectiveTransitions(action, comboGroup))
                {
                    if (edge == null) { errors.Add(name + "存在空派生"); continue; }
                    int edgeStart = errors.Count;
                    if (string.IsNullOrEmpty(edge.id) || !edgeIds.Add(edge.id)) errors.Add(name + "派生标识缺失或重复");
                    if (!ids.Contains(edge.targetId ?? ""))
                    {
                        locations?.Bind(errors.Count, errors.Count + 1, action, edge, nameof(edge.targetId));
                        errors.Add(name + edge.displayName + "目标动作不存在");
                    }
                    int timing = errors.Count;
                    if (edge.IsAutomatic)
                    {
                        if (!Finite(edge.start) || edge.start < 0 || edge.start > action.duration)
                            errors.Add(name + edge.displayName + "自动跳转时间点越界");
                    }
                    else if (!Range(edge.start, edge.end, action.duration)) errors.Add(name + edge.displayName + "派生窗口越界");
                    locations?.Bind(timing, errors.Count, action, edge, edge.IsAutomatic ? nameof(edge.start) : RangeField(edge.start, action.duration));
                    if (!Finite(edge.sequenceGap) || edge.sequenceGap <= 0 ||
                        !Finite(edge.minimumHold) || edge.minimumHold < 0 || !Finite(edge.blendSeconds) || edge.blendSeconds < 0)
                        errors.Add(name + edge.displayName + "输入或混合参数无效");
                    var target = definitions.Find(item => item != null && item.id == edge.targetId);
                    if (edge.syncMode==CombatTransitionSyncMode.None&&(!Finite(edge.targetStart) || edge.targetStart < 0 || (target != null && edge.targetStart >= target.duration))) errors.Add(name + "目标起播时间越界");
                    if (edge.sequence == null || edge.sequence.Count == 0) errors.Add(name + "派生缺少输入条件");
                    else foreach (var token in edge.sequence)
                        if (token == null || string.IsNullOrEmpty(token.key) || !Enum.IsDefined(typeof(InputGesture), token.gesture)) errors.Add(name + "输入条件无效");
                    if (!string.IsNullOrEmpty(edge.inheritedComboGroupId))
                        CombatConfigurationValidation.ValidateTransitionExtras(edge, set, errors, name, action);
                    locations?.Bind(edgeStart, errors.Count, action, edge);
                }
                ReportActionErrors();
            }
            CombatConfigurationValidation.ValidateAssembly(set, definitions, errors);
            CombatComboValidation.Validate(set, definitions, errors);
            CombatSustainValidation.Validate(set, definitions, errors);
            CombatAbilityValidation.Append(set, errors, locations);
            return errors;
        }
        internal static bool ValidateBuffBranch(CombatBuffBranch branch, HashSet<string> ids, CombatAbilityLibrary library,
            List<string> errors, string label)
        {
            if (branch == null || string.IsNullOrWhiteSpace(branch.id) || !ids.Add(branch.id))
            { errors.Add(label + "分支标识缺失或重复"); return false; }
            if (!branch.enabled) return false;
            Validate(branch.condition, 1);
            if (branch.additionalConditions != null)
                for (int i = 0; i < branch.additionalConditions.Count; i++)
                    Validate(branch.additionalConditions[i], i + 2);
            return true;

            void Validate(CombatCondition condition, int index)
            {
                string conditionLabel = label + "条件 " + index + "：";
                if (!CombatConditions.IsBuffCondition(condition))
                { errors.Add(conditionLabel + "需要选择 Buff 条件"); return; }
                CombatConfigurationValidation.ValidateCondition(condition, errors, conditionLabel);
                if (!string.IsNullOrWhiteSpace(condition.key) && (!library || library.FindEffect(condition.key) == null))
                    errors.Add(conditionLabel + "引用的 Buff 不存在");
            }
        }

        public static List<string> ValidateInputProfile(CombatInputProfile profile) => profile ? profile.Validate() : new List<string> { "未选择输入配置" };
        static void ValidateInterruptWindows(CombatAction action, HashSet<string> actionIds, CombatLocomotionProfile locomotion,
            List<string> errors, string name, CombatValidationLocations locations)
        {
            if (action.interruptWindows == null) { errors.Add(name + "打断窗口列表不能为空"); return; }
            var windowIds = new HashSet<string>();
            foreach (var window in action.interruptWindows)
            {
                if (window == null) { errors.Add(name + "存在空打断窗口"); continue; }
                int first = errors.Count;
                if (string.IsNullOrWhiteSpace(window.id) || !windowIds.Add(window.id)) errors.Add(name + "打断窗口标识缺失或重复");
                if (!Range(window.start, window.end, action.duration))
                {
                    locations?.Bind(errors.Count, errors.Count + 1, action, window, RangeField(window.start, action.duration));
                    errors.Add(name + window.displayName + "打断窗口时间越界");
                }
                if (!Enum.IsDefined(typeof(CombatInterruptDefenseRequirement), window.defenseRequirement))
                    errors.Add(name + window.displayName + "打断窗口防守结果无效");
                if (!Enum.IsDefined(typeof(CombatInterruptHitRequirement), window.hitRequirement))
                    errors.Add(name + window.displayName + "打断窗口命中结果无效");
                if (!Finite(window.blendSeconds) || window.blendSeconds < 0) errors.Add(name + window.displayName + "打断混合时间无效");
                CombatPreInput.Validate(window.preInput, errors, name + window.displayName + "：");
                if (window.allowMovement && window.movementExit?.HasTarget == true)
                {
                    string prefix = name + window.displayName + "／移动打断：";
                    if (!window.movementExit.TryResolveTarget(locomotion, out var target, out _, out var reason)) errors.Add(prefix + reason);
                    else
                    {
                        var idle = locomotion.states?.Find(state => state != null && state.role == CombatLocomotionStateRole.Idle);
                        if (idle != null && target.layer != idle.layer) errors.Add(prefix + "目标状态必须与待机 Idle 位于同一控制器层");
                    }
                    if (!window.movementExit.TryResolveEntrySpeed(0, out _, out reason)) errors.Add(prefix + reason);
                }
                if (window.actionIds == null) errors.Add(name + "可打断动作列表不能为空");
                else
                {
                    var targets = new HashSet<string>();
                    foreach (var target in window.actionIds)
                    {
                        if (string.IsNullOrWhiteSpace(target) || !actionIds.Contains(target)) errors.Add(name + window.displayName + "可打断动作不存在");
                        else if (!targets.Add(target)) errors.Add(name + window.displayName + "可打断动作重复");
                    }
                }
                locations?.Bind(first, errors.Count, action, window);
                // Empty allow-lists remain valid while authoring. They grant no permission at runtime.
            }
        }
        static string RangeField(float start, float duration) => !Finite(start) || start < 0 || start >= duration ? "start" : "end";
        static bool Range(float start, float end, float duration) => Finite(start) && Finite(end) && start >= 0 && end > start && end <= duration;
        public static void ValidateFeedback(HitFeedbackProfile profile, List<string> errors, string prefix = "")
        {
            if (!profile) return;
            string label = prefix + profile.displayName + "：";
            foreach (float value in new[] { profile.attackerHitstop, profile.victimHitstop, profile.shakeDuration,
                profile.shakeAmplitude, profile.shakeFrequency, profile.effectLifetime, profile.volume })
                if (!Finite(value) || value < 0) { errors.Add(label + "反馈参数存在非法数值"); break; }
            if (profile.effectLifetime <= 0) errors.Add(label + "特效寿命必须大于零");
            if (!Finite(profile.knockbackDistance) || profile.knockbackDistance < 0 ||
                !Finite(profile.knockbackDuration) || profile.knockbackDuration < 0)
                errors.Add(label + "击退距离和击退时间必须是有限非负数");
            if (!System.Enum.IsDefined(typeof(CombatImpactAttachment), profile.impactAttachment))
                errors.Add(label + "特效挂载方式无效");
            if (profile.volume > 1 || !Finite(profile.impactOffset.x) || !Finite(profile.impactOffset.y) || !Finite(profile.impactOffset.z))
                errors.Add(label + "音量或特效偏移无效");
            if (profile.shakeEnvelope == null) errors.Add(label + "缺少镜头震动衰减曲线");
            else foreach (var key in profile.shakeEnvelope.keys)
                if (!Finite(key.time) || !Finite(key.value) || !Finite(key.inTangent) || !Finite(key.outTangent))
                    errors.Add(label + "镜头震动曲线存在非有限数值");
        }
    }
}
