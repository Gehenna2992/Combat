using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public static class CombatAbilityValidation
    {
        public const string MissingLibraryMessage = "请为动作集绑定技能与状态库";

        public static List<string> Validate(CombatAbilityLibrary library) => Validate(library, null);

        public static List<string> Validate(CombatAbilityLibrary library, CombatValidationLocations locations)
        {
            var errors = new List<string>();
            AppendLibrary(library, errors, locations);
            return errors;
        }

        static void AppendLibrary(CombatAbilityLibrary library, List<string> errors, CombatValidationLocations locations)
        {
            if (!library) { errors.Add(MissingLibraryMessage); return; }
            if (library.attributes == null || library.effects == null || library.abilities == null)
            { errors.Add("技能与状态库：属性、效果和技能列表不能为空"); return; }
            var attributes = new HashSet<string>(StringComparer.Ordinal) { CombatAttributeKeys.CurrentPoise };
            foreach (var value in library.attributes)
            {
                if (value == null) { errors.Add("技能与状态库：存在空属性"); continue; }
                string name = value.displayName + "：";
                int first = errors.Count;
                ValidateId(value.id, attributes, errors, name + "属性");
                if (!CombatValidation.Finite(value.defaultValue) || !CombatValidation.Finite(value.minimum) ||
                    !CombatValidation.Finite(value.maximum) || value.maximum < value.minimum ||
                    value.defaultValue < value.minimum || value.defaultValue > value.maximum)
                {
                    string field = !CombatValidation.Finite(value.minimum) ? nameof(value.minimum) :
                        !CombatValidation.Finite(value.maximum) || value.maximum < value.minimum ? nameof(value.maximum) : nameof(value.defaultValue);
                    locations?.Bind(errors.Count, errors.Count + 1, null, value, field);
                    errors.Add(name + "属性默认值必须位于有限的最小值与最大值之间");
                }
                if ((CombatAttributeKeys.IsPool(value.id) || value.id == CombatAttributeKeys.DamageMultiplier ||
                    value.id == CombatAttributeKeys.DamageTakenMultiplier || value.id == CombatAttributeKeys.MaximumPoise) && value.minimum < 0)
                {
                    locations?.Bind(errors.Count, errors.Count + 1, null, value, nameof(value.minimum));
                    errors.Add(name + "该属性的最小值不能小于零");
                }
                locations?.Bind(first, errors.Count, null, value);
            }
            foreach (var required in CombatAttributeKeys.Defaults())
                if (required.id != CombatAttributeKeys.MaximumPoise && !attributes.Contains(required.id))
                    errors.Add("技能与状态库缺少必需属性：" + required.displayName + "（" + required.id + "）");
            attributes.Add(CombatAttributeKeys.MaximumPoise);
            var effects = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in library.effects)
            {
                if (value == null) { errors.Add("技能与状态库：存在空状态效果"); continue; }
                string name = value.displayName + "：";
                int first = errors.Count;
                ValidateId(value.id, effects, errors, name + "状态效果");
                ValidateEffectFields(value, attributes, errors, locations);
                locations?.Bind(first, errors.Count, null, value);
            }
            ValidateStateRules(library, attributes, errors, locations);
            var abilities = new HashSet<string>(StringComparer.Ordinal);
            var actions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in library.abilities)
            {
                if (value == null) { errors.Add("技能与状态库：存在空技能"); continue; }
                string name = value.displayName + "：";
                int first = errors.Count;
                ValidateId(value.id, abilities, errors, name + "技能");
                if (string.IsNullOrWhiteSpace(value.actionId)) errors.Add(name + "技能必须绑定入口动作");
                else if (!actions.Add(value.actionId)) errors.Add(name + "同一入口动作只能绑定一个技能");
                locations?.Bind(first, errors.Count, null, value, nameof(value.actionId));
            }
        }

        public static List<string> ValidateEffectDefinition(CombatEffectDefinition definition, IEnumerable<string> recipientAttributeIds)
        {
            var errors = new List<string>();
            if (definition == null) { errors.Add("状态效果定义不能为空"); return errors; }
            if (string.IsNullOrWhiteSpace(definition.id)) errors.Add("状态效果标识不能为空");
            var attributes = new HashSet<string>(recipientAttributeIds ?? new string[0], StringComparer.Ordinal);
            ValidateEffectFields(definition, attributes, errors);
            return errors;
        }

        static void ValidateEffectFields(CombatEffectDefinition value, HashSet<string> attributes, List<string> errors, CombatValidationLocations locations = null)
        {
            string name = value.displayName + "：";
            if (!Enum.IsDefined(typeof(CombatEffectDurationMode), value.durationMode) ||
                !Enum.IsDefined(typeof(CombatEffectStackPolicy), value.stackPolicy))
                errors.Add(name + "状态效果持续方式或叠加规则无效");
            int durationStart = errors.Count;
            if (!CombatValidation.Finite(value.duration) || value.duration < 0 ||
                value.durationMode == CombatEffectDurationMode.Duration && value.duration <= 0)
                errors.Add(name + "限时状态效果的持续时间必须是有限正数");
            locations?.Bind(durationStart, errors.Count, null, value, nameof(value.duration));
            if (value.maxStacks < 1)
            {
                locations?.Bind(errors.Count, errors.Count + 1, null, value, nameof(value.maxStacks));
                errors.Add(name + "最大层数至少为一层");
            }
            var change = value.formChange;
            if (change?.enabled == true)
            {
                if (!change.switchModule && !change.locomotion && string.IsNullOrWhiteSpace(change.weaponMountPath))
                    errors.Add(name + "请选择要切换的战斗模组、移动配置或武器挂点");
                if (change.locomotion && (change.locomotion.control?.enabled != true || !change.locomotion.controller))
                    errors.Add(name + "目标移动配置需要启用自动移动并指定 Animator Controller");
            }
            ValidateModifiers(value.modifiers, attributes, errors, name, value.durationMode != CombatEffectDurationMode.Instant);
            ValidateModifiers(value.periodicModifiers, attributes, errors, name + "周期：", false);
            if (!CombatValidation.Finite(value.period) || value.period <= 0)
            {
                locations?.Bind(errors.Count, errors.Count + 1, null, value, nameof(value.period));
                errors.Add(name + "周期间隔必须是有限正数");
            }
            if (value.grantedTags == null) errors.Add(name + "持有标签列表不能为空");
            else
            {
                var tags = new HashSet<string>(StringComparer.Ordinal);
                foreach (string tag in value.grantedTags)
                    if (string.IsNullOrWhiteSpace(tag) || !tags.Add(tag)) errors.Add(name + "持有标签为空或重复");
            }
            ValidateConditions(value.removalConditions, attributes, errors, name + "移除：", true);
            if (value.durationMode != CombatEffectDurationMode.Instant) return;
            if (value.periodicModifiers != null && value.periodicModifiers.Count > 0) errors.Add(name + "瞬时效果不能配置周期执行");
            if (value.grantedTags != null && value.grantedTags.Count > 0) errors.Add(name + "瞬时效果不能持有状态标签，请改用限时或永久效果");
            if (value.removalConditions != null && value.removalConditions.Count > 0) errors.Add(name + "瞬时效果没有持续实例，不能配置移除条件");
        }

        public static List<string> Validate(CombatActionSet set) => Validate(set, null);

        public static List<string> Validate(CombatActionSet set, CombatValidationLocations locations)
        {
            var errors = new List<string>();
            Append(set, errors, locations);
            return errors;
        }

        internal static void Append(CombatActionSet set, List<string> errors, CombatValidationLocations locations)
        {
            if (!set) return;
            AppendLibrary(set.abilityLibrary, errors, locations);
            if (!set.abilityLibrary) return;
            var actions = CombatConfigurationValidation.CollectActions(set, new List<string>());
            var attributes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var attribute in set.abilityLibrary.AttributeDefinitions)
                if (!string.IsNullOrWhiteSpace(attribute.id)) attributes.Add(attribute.id);
            if (set.abilityLibrary && set.abilityLibrary.abilities != null)
                foreach (var ability in set.abilityLibrary.abilities)
                    if (ability != null && !string.IsNullOrWhiteSpace(ability.actionId) &&
                        !actions.Exists(action => action != null && action.id == ability.actionId))
                    {
                        locations?.Bind(errors.Count, errors.Count + 1, null, ability, nameof(ability.actionId));
                        errors.Add(ability.displayName + "：技能入口动作不存在于当前动作集或已装配模组");
                    }
            var standaloneSkillIds = new HashSet<string>();
            if (set.abilityLibrary && set.abilityLibrary.abilities != null)
                foreach (var identity in set.abilityLibrary.abilities)
                    if (identity != null && !string.IsNullOrEmpty(identity.id)) standaloneSkillIds.Add(identity.id);
            foreach (var action in actions)
                if (action?.skill?.enabled == true && (!set.abilityLibrary || set.abilityLibrary.abilities == null ||
                    !set.abilityLibrary.abilities.Exists(identity => identity != null && identity.actionId == action.id)))
                {
                    string skillId = string.IsNullOrEmpty(action.skill.abilityId) ? action.id : action.skill.abilityId;
                    if (!standaloneSkillIds.Add(skillId)) errors.Add(action.displayName + "：启动配置技能标识与其他技能重复");
                }
            foreach (var action in actions)
            {
                if (action == null) continue;
                string name = action.displayName + "：";
                int skillFirst = errors.Count;
                ValidateActionSkill(action, set.abilityLibrary, attributes, errors, name);
                locations?.Bind(skillFirst, errors.Count, action, action.skill);
                foreach (var window in action.windows ?? new List<CombatWindow>())
                {
                    if (window == null) continue;
                    string label = name + window.displayName + "：";
                    if (window.kind == CombatWindowKind.Parry && !string.IsNullOrEmpty(window.defense?.parrySuccessEffectId) &&
                        set.abilityLibrary.FindEffect(window.defense.parrySuccessEffectId) == null)
                    {
                        locations?.Bind(errors.Count, errors.Count + 1, action, window, nameof(CombatDefenseParameters.parrySuccessEffectId));
                        errors.Add(label + "弹反成功 Buff 不存在于当前动作集的技能与状态库");
                    }
                    if (window.kind != CombatWindowKind.Hit && (window.damageRules?.Count > 0 || window.effectRules?.Count > 0))
                    {
                        locations?.Bind(errors.Count, errors.Count + 1, action, window);
                        errors.Add(label + "只有命中窗口能够配置伤害强化和命中效果规则");
                    }
                    ValidateDamage(window, window, label);
                    ValidateEffects(window, window, label);
                    if (window.kind != CombatWindowKind.Hit || window.buffBranches == null) continue;
                    foreach (var branch in window.buffBranches)
                    {
                        if (branch?.enabled != true) continue;
                        string branchLabel = name + window.displayName + "／" + branch.displayName + "：";
                        if (branch.Overrides(CombatHitSettingsPage.Attack)) ValidateDamage(branch.settings, branch, branchLabel);
                        if (branch.Overrides(CombatHitSettingsPage.Effects)) ValidateEffects(branch.settings, branch, branchLabel);
                    }

                    void ValidateDamage(CombatHitSettings settings, object item, string prefix)
                    {
                        int first = errors.Count;
                        ValidateDamageRules(settings.damageRules, set.abilityLibrary, attributes, errors, prefix);
                        locations?.Bind(first, errors.Count, action, item, nameof(settings.damageRules));
                    }
                    void ValidateEffects(CombatHitSettings settings, object item, string prefix)
                    {
                        int first = errors.Count;
                        ValidateEffectRules(settings.effectRules, set.abilityLibrary, attributes, errors, prefix);
                        locations?.Bind(first, errors.Count, action, item, nameof(settings.effectRules));
                    }
                }
                if (action.buffCues == null) { errors.Add(name + "状态效果时间轴列表不能为空"); continue; }
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cue in action.buffCues)
                {
                    if (cue == null) { errors.Add(name + "存在空状态效果时间点或区间"); continue; }
                    int first = errors.Count;
                    string label = name + cue.displayName + "：";
                    ValidateId(cue.id, ids, errors, label + "时间轴片段");
                    bool modeValid = Enum.IsDefined(typeof(CombatBuffCueMode), cue.mode);
                    var result = cue.TriggerResult;
                    if (!modeValid || !Enum.IsDefined(typeof(CombatEffectTarget), cue.target)) errors.Add(label + "效果目标或触发方式无效");
                    if (!Enum.IsDefined(typeof(CombatBuffCueResult), result)) errors.Add(label + "触发结果无效");
                    if (!string.IsNullOrEmpty(cue.requiredAbilityId) &&
                        (!set.abilityLibrary || set.abilityLibrary.abilities == null ||
                        !set.abilityLibrary.abilities.Exists(ability => ability != null && ability.id == cue.requiredAbilityId)))
                        errors.Add(label + "限定技能不存在于当前技能库");
                    bool input = cue.mode == CombatBuffCueMode.ConditionRange;
                    ValidateConditions(cue.conditions, attributes, errors, label + "触发：", false, input);
                    ValidateEffectConditionReferences(cue.conditions, set.abilityLibrary, errors, label);
                    var effect = set.abilityLibrary ? set.abilityLibrary.FindEffect(cue.effectId) : null;
                    if (effect == null)
                    {
                        locations?.Bind(errors.Count, errors.Count + 1, action, cue, nameof(cue.effectId));
                        errors.Add(label + "状态效果不存在，请在当前动作集的技能与状态库中配置");
                    }
                    string inputKey = cue.InputPressKey;
                    if (input && cue.conditions?.FindAll(condition => condition?.kind == CombatConditionKind.InputPress).Count > 1)
                        errors.Add(label + "一个 Buff 窗口只能配置一个按键输入条件");
                    if (input && (string.IsNullOrWhiteSpace(inputKey) || set.inputProfile &&
                        set.inputProfile.bindings?.Exists(binding => binding?.key == inputKey) != true))
                        errors.Add(label + "请选择有效的触发按键");
                    if (input && result == CombatBuffCueResult.Clear && action.buffCues.Exists(other => other != null &&
                        other.mode == CombatBuffCueMode.ConditionRange && other.TriggerResult == CombatBuffCueResult.Apply && other.InputPressKey == inputKey &&
                        other.target == cue.target && other.effectId == cue.effectId && other.start < cue.end && other.end > cue.start))
                        errors.Add(label + "同一按键施加和清空同一个 Buff 的窗口不能重叠");
                    if (effect?.durationMode == CombatEffectDurationMode.Instant && result != CombatBuffCueResult.Apply)
                        errors.Add(label + "瞬时效果没有可以减少或清空的层数");
                    int timing = errors.Count;
                    if (!CombatValidation.Finite(cue.start) || cue.start < 0 || cue.start > action.duration ||
                        input && cue.start == action.duration)
                        errors.Add(label + "状态效果起点必须位于动作时长内");
                    if (cue.mode == CombatBuffCueMode.ActionStart && (cue.start != 0 || cue.end != 0))
                        errors.Add(label + "动作启动事件固定显示在动作零秒位置");
                    locations?.Bind(timing, errors.Count, action, cue, nameof(cue.start));
                    timing = errors.Count;
                    if (input && (!CombatValidation.Finite(cue.end) || cue.end <= cue.start || cue.end > action.duration))
                        errors.Add(label + "窗口的结束时间必须大于起点，且不超过动作时长");
                    locations?.Bind(timing, errors.Count, action, cue, nameof(cue.end));
                    int duration = errors.Count;
                    if (result == CombatBuffCueResult.Apply && (cue.mode == CombatBuffCueMode.PointTimed || cue.mode == CombatBuffCueMode.ActionStart))
                    {
                        if (!CombatValidation.Finite(cue.duration) || cue.duration < 0) errors.Add(label + "触发效果的持续时间必须是有限非负数，零表示沿用效果定义");
                        if (effect != null && effect.durationMode == CombatEffectDurationMode.Instant && cue.duration > 0)
                            errors.Add(label + "瞬时效果不支持覆盖持续时间");
                    }
                    locations?.Bind(duration, errors.Count, action, cue, nameof(cue.duration));
                    locations?.Bind(first, errors.Count, action, cue);
                }
            }
            CombatOpportunityValidation.Append(set, errors, locations);
        }

        static void ValidateActionSkill(CombatAction action, CombatAbilityLibrary library, HashSet<string> attributes,
            List<string> errors, string name)
        {
            if (action.skill == null || !action.skill.enabled) return;
            var skill = action.skill;
            if (!CombatValidation.Finite(skill.cooldown) || skill.cooldown < 0) errors.Add(name + "启动配置冷却必须是有限非负数");
            var identity = library ? library.abilities?.Find(ability => ability != null && ability.actionId == action.id) : null;
            if (identity != null && !string.IsNullOrEmpty(skill.abilityId) && skill.abilityId != identity.id)
                errors.Add(name + "动作启动配置的技能标识与入口绑定不一致");
            if (skill.costs == null) errors.Add(name + "启动配置消耗列表不能为空");
            else
            {
                var ids = new HashSet<string>();
                foreach (var cost in skill.costs)
                {
                    if (cost == null) { errors.Add(name + "启动配置存在空消耗"); continue; }
                    if (!attributes.Contains(cost.attributeId ?? "")) errors.Add(name + "启动配置消耗属性不存在：" + cost.attributeId);
                    else if (!ids.Add(cost.attributeId)) errors.Add(name + "启动配置同一消耗属性请合并为一项");
                    if (!CombatValidation.Finite(cost.amount) || cost.amount < 0) errors.Add(name + "启动配置消耗必须是有限非负数");
                }
            }
            ValidateConditions(skill.conditions, attributes, errors, name + "启动配置：", false);
            ValidateEffectConditionReferences(skill.conditions, library, errors, name + "启动配置：");
        }

        static void ValidateDamageRules(List<CombatAbilityDamageRule> rules, CombatAbilityLibrary library,
            HashSet<string> attributes, List<string> errors, string name)
        {
            if (rules == null) { errors.Add(name + "条件伤害强化列表不能为空"); return; }
            var damageIds = new HashSet<string>();
            foreach (var rule in rules)
            {
                if (rule == null) { errors.Add(name + "存在空伤害强化规则"); continue; }
                string label = name + rule.displayName + "：";
                ValidateId(rule.id, damageIds, errors, label);
                if (!CombatValidation.Finite(rule.multiplier) || rule.multiplier < 0) errors.Add(label + "伤害倍率必须是有限非负数");
                ValidateConditions(rule.conditions, attributes, errors, label, false);
                ValidateEffectConditionReferences(rule.conditions, library, errors, label);
                ValidateRequiredAbility(rule.requiredAbilityId, library, errors, label);
            }
        }

        static void ValidateEffectRules(List<CombatHitEffectRule> rules, CombatAbilityLibrary library,
            HashSet<string> attributes, List<string> errors, string name)
        {
            if (rules == null) { errors.Add(name + "命中效果规则列表不能为空"); return; }
            var effectIds = new HashSet<string>();
            foreach (var rule in rules)
            {
                if (rule == null) { errors.Add(name + "存在空命中效果规则"); continue; }
                string label = name + rule.displayName + "：";
                ValidateId(rule.id, effectIds, errors, label);
                if (!Enum.IsDefined(typeof(CombatHitEffectTrigger), rule.trigger) || !Enum.IsDefined(typeof(CombatHitEffectFrequency), rule.frequency))
                    errors.Add(label + "触发结果或触发次数无效");
                ValidateConditions(rule.conditions, attributes, errors, label, false);
                ValidateEffectConditionReferences(rule.conditions, library, errors, label);
                ValidateRequiredAbility(rule.requiredAbilityId, library, errors, label);
                ValidateApplications(rule.applications, library, errors, label);
                ValidateAttributeChanges(rule.attributeChanges, attributes, errors, label, false);
                foreach (var opportunity in rule.opportunities ?? new List<CombatActionOpportunity>())
                    CombatOpportunityValidation.ValidateDefinition(opportunity, errors, label);
                if (rule.trigger == CombatHitEffectTrigger.Miss && (rule.conditions?.Exists(condition => condition != null && condition.subject == CombatConditionSubject.Target) == true ||
                    rule.applications?.Exists(application => application != null && application.target == CombatEffectTarget.Target) == true ||
                    rule.attributeChanges?.Exists(change => change != null && change.target == CombatEffectTarget.Target) == true))
                    errors.Add(label + "窗口结束未命中没有实际敌人，只能配置自身条件与自身结果");
            }
        }

        static void ValidateStateRules(CombatAbilityLibrary library, HashSet<string> attributes, List<string> errors, CombatValidationLocations locations)
        {
            // A missing newly introduced list is equivalent to no rules for existing libraries.
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rule in library.stateRules ?? new List<CombatStateRule>())
            {
                if (rule == null) { errors.Add("技能与状态库：存在空状态规则"); continue; }
                int first = errors.Count;
                string name = rule.displayName + "：";
                ValidateId(rule.id, ids, errors, name + "状态规则");
                if (!CombatValidation.Finite(rule.cooldown) || rule.cooldown < 0)
                {
                    locations?.Bind(errors.Count, errors.Count + 1, null, rule, nameof(rule.cooldown));
                    errors.Add(name + "状态规则冷却必须是有限非负数");
                }
                ValidateConditions(rule.conditions, attributes, errors, name, false);
                ValidateEffectConditionReferences(rule.conditions, library, errors, name);
                if (rule.conditions == null || rule.conditions.Count == 0)
                    errors.Add(name + "状态规则至少需要一个条件");
                foreach (var condition in rule.conditions ?? new List<CombatCondition>())
                    if (condition != null && (condition.subject != CombatConditionSubject.Self ||
                        condition.kind == CombatConditionKind.HitConfirmed || condition.kind == CombatConditionKind.Registered ||
                        condition.kind == CombatConditionKind.Probability))
                        errors.Add(name + "状态规则只能检查自身属性、标签、Buff 或固定条件");
                ValidateApplications(rule.applications, library, errors, name);
                foreach (var application in rule.applications ?? new List<CombatEffectApplication>())
                    if (application != null && application.target != CombatEffectTarget.Self)
                        errors.Add(name + "状态规则只能操作自身 Buff");
                ValidateAttributeChanges(rule.attributeChanges, attributes, errors, name, true);
                foreach (var opportunity in rule.opportunities ?? new List<CombatActionOpportunity>())
                    CombatOpportunityValidation.ValidateDefinition(opportunity, errors, name);
                if ((rule.applications?.Count ?? 0) + (rule.attributeChanges?.Count ?? 0) + (rule.opportunities?.Count ?? 0) == 0)
                    errors.Add(name + "状态规则至少需要一个结果");
                locations?.Bind(first, errors.Count, null, rule);
            }
        }

        static void ValidateAttributeChanges(List<CombatAttributeChange> changes, HashSet<string> attributes,
            List<string> errors, string name, bool selfOnly)
        {
            foreach (var change in changes ?? new List<CombatAttributeChange>())
            {
                if (change == null) { errors.Add(name + "存在空属性修改结果"); continue; }
                if (string.IsNullOrWhiteSpace(change.attributeId) || !attributes.Contains(change.attributeId))
                    errors.Add(name + "修改属性不存在：" + change.attributeId);
                if (!Enum.IsDefined(typeof(CombatEffectTarget), change.target) || selfOnly && change.target != CombatEffectTarget.Self)
                    errors.Add(name + "属性修改目标无效" + (selfOnly ? "，状态规则只能修改自身" : ""));
                if (!Enum.IsDefined(typeof(CombatAttributeOperation), change.operation) || !CombatValidation.Finite(change.magnitude))
                    errors.Add(name + "属性修改方式或数值无效");
            }
        }

        static void ValidateRequiredAbility(string id, CombatAbilityLibrary library, List<string> errors, string name)
        {
            if (!string.IsNullOrEmpty(id) && (!library || library.abilities == null || !library.abilities.Exists(ability => ability != null && ability.id == id)))
                errors.Add(name + "限定技能不存在：" + id);
        }

        static void ValidateEffectConditionReferences(List<CombatCondition> conditions, CombatAbilityLibrary library, List<string> errors, string name)
        {
            foreach (var condition in conditions ?? new List<CombatCondition>())
                if ((condition?.kind == CombatConditionKind.Effect || condition?.kind == CombatConditionKind.EffectStacks) && (!library || library.FindEffect(condition.key) == null))
                    errors.Add(name + "条件 Buff 不存在：" + condition.key);
        }

        static void ValidateId(string id, HashSet<string> ids, List<string> errors, string name)
        {
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) errors.Add(name + "标识缺失或重复");
        }

        static void ValidateModifiers(List<CombatAttributeModifier> modifiers, HashSet<string> attributes,
            List<string> errors, string name, bool persistent)
        {
            if (modifiers == null) { errors.Add(name + "属性修饰列表不能为空"); return; }
            foreach (var value in modifiers)
            {
                if (value == null) { errors.Add(name + "存在空属性修饰"); continue; }
                if (string.IsNullOrWhiteSpace(value.attributeId) || !attributes.Contains(value.attributeId)) errors.Add(name + "修饰属性不存在：" + value.attributeId);
                if (!Enum.IsDefined(typeof(CombatAttributeOperation), value.operation) || !CombatValidation.Finite(value.magnitude))
                    errors.Add(name + "属性修饰方式或数值无效");
                if (persistent && CombatAttributeKeys.IsPool(value.attributeId))
                    errors.Add(name + "生命值、战斗资源和当前韧性请通过瞬时或周期属性变化修改，不能作为持续修饰");
            }
        }

        static void ValidateConditions(List<CombatCondition> conditions, HashSet<string> attributes,
            List<string> errors, string name, bool removal, bool allowInputPress = false)
        {
            CombatConfigurationValidation.ValidateConditions(conditions, errors, name, allowInputPress);
            if (conditions == null) return;
            foreach (var condition in conditions)
            {
                if (condition == null) continue;
                if (condition.kind == CombatConditionKind.Attribute && !attributes.Contains(condition.key ?? "")) errors.Add(name + "条件属性不存在：" + condition.key);
                if (removal && (condition.subject != CombatConditionSubject.Target ||
                    condition.kind != CombatConditionKind.Attribute && condition.kind != CombatConditionKind.Tag))
                    errors.Add(name + "移除条件只能检查效果接收者的属性或标签");
            }
        }

        static void ValidateApplications(List<CombatEffectApplication> applications, CombatAbilityLibrary library,
            List<string> errors, string name)
        {
            if (applications == null) { errors.Add(name + "状态效果列表不能为空"); return; }
            foreach (var application in applications)
            {
                if (application == null) { errors.Add(name + "存在空 Buff 操作"); continue; }
                var effect = library ? library.FindEffect(application.effectId) : null;
                if (effect == null) errors.Add(name + "状态效果不存在：" + application.effectId);
                if (!Enum.IsDefined(typeof(CombatEffectTarget), application.target)) errors.Add(name + "状态效果目标无效");
                if (!Enum.IsDefined(typeof(CombatBuffCueResult), application.buffOperation))
                { errors.Add(name + "Buff 操作无效"); continue; }
                if (application.buffOperation != CombatBuffCueResult.Apply)
                {
                    if (effect?.durationMode == CombatEffectDurationMode.Instant)
                        errors.Add(name + "瞬时效果没有可以减少或移除的层数");
                    if (application.buffOperation == CombatBuffCueResult.Reduce && application.stackCount < 1)
                        errors.Add(name + "减少层数至少为 1");
                    continue;
                }
                if (!CombatValidation.Finite(application.durationOverride) || application.durationOverride < 0)
                    errors.Add(name + "效果持续时间必须是有限非负数，零表示沿用效果定义");
                if (effect != null && effect.durationMode == CombatEffectDurationMode.Instant && application.durationOverride > 0)
                    errors.Add(name + "瞬时效果不支持覆盖持续时间");
            }
        }
    }
}
