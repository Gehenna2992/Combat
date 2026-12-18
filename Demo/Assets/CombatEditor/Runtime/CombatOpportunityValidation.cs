using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public static class CombatOpportunityValidation
    {
        public static void ValidateDefinition(CombatActionOpportunity opportunity, List<string> errors, string name)
        {
            if (opportunity == null) { errors.Add(name + "动作机会不能为空"); return; }
            string label = name + opportunity.displayName + "：";
            if (string.IsNullOrWhiteSpace(opportunity.id)) errors.Add(label + "机会标识不能为空");
            if (!Enum.IsDefined(typeof(CombatOpportunityRecipient), opportunity.recipient)) errors.Add(label + "机会接收者无效");
            if (opportunity.recipient == CombatOpportunityRecipient.Instigator && !opportunity.recipientActionSet)
                errors.Add(label + "开放给本次行为来源时，请指定来源角色的动作集模板");
            if (!CombatValidation.Finite(opportunity.duration) || opportunity.duration <= 0)
                errors.Add(label + "机会有效期必须是有限正数");
            if (opportunity.executions < 1) errors.Add(label + "可执行次数至少为一次");
            if (opportunity.choices == null || opportunity.choices.Count == 0)
            { errors.Add(label + "至少需要一个可执行动作"); return; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var choice in opportunity.choices)
            {
                if (choice == null) { errors.Add(label + "存在空候选动作"); continue; }
                if (string.IsNullOrWhiteSpace(choice.id) || !ids.Add(choice.id)) errors.Add(label + "候选标识为空或重复");
                if (string.IsNullOrWhiteSpace(choice.actionId)) errors.Add(label + "候选动作未指定");
                if (!Enum.IsDefined(typeof(InputGesture), choice.inputGesture) || choice.inputGesture == InputGesture.Automatic)
                    errors.Add(label + "机会输入必须使用按下、短按、长按或松开");
                CombatConfigurationValidation.ValidateConditions(choice.conditions, errors, label + choice.displayName + "：");
            }
            if (opportunity.eachChoiceOnce && opportunity.executions > opportunity.choices.Count)
                errors.Add(label + "每个候选仅执行一次时，总次数不能大于候选数量");
        }

        public static List<string> Validate(CombatActionSet set)
        {
            var errors = new List<string>();
            Append(set, errors, null);
            return errors;
        }

        internal static void Append(CombatActionSet set, List<string> errors, CombatValidationLocations locations)
        {
            if (!set) return;
            foreach (var action in CombatConfigurationValidation.CollectActions(set, new List<string>()))
                foreach (var window in action?.windows ?? new List<CombatWindow>())
                {
                    if (window == null) continue;
                    string label = action.displayName + "／" + window.displayName;
                    CheckRules(window.effectRules, action, window, label + "：");
                    if (window.kind != CombatWindowKind.Hit || window.buffBranches == null) continue;
                    foreach (var branch in window.buffBranches)
                        if (branch?.enabled == true && branch.Overrides(CombatHitSettingsPage.Effects))
                            CheckRules(branch.settings.effectRules, action, branch, label + "／" + branch.displayName + "：");
                }
            if (set.abilityLibrary)
                foreach (var rule in set.abilityLibrary.stateRules ?? new List<CombatStateRule>())
                    ValidateReferences(rule?.opportunities, set, errors, rule?.displayName + "：");

            void CheckRules(List<CombatHitEffectRule> rules, CombatAction action, object item, string label)
            {
                if (rules == null) return;
                int first = errors.Count;
                foreach (var rule in rules) ValidateReferences(rule?.opportunities, set, errors, label);
                locations?.Bind(first, errors.Count, action, item, nameof(CombatHitSettings.effectRules));
            }
        }

        static void ValidateReferences(List<CombatActionOpportunity> opportunities, CombatActionSet set, List<string> errors, string name)
        {
            if (opportunities == null) { errors.Add(name + "动作机会列表不能为空"); return; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var opportunity in opportunities)
            {
                ValidateDefinition(opportunity, errors, name);
                if (opportunity == null) continue;
                if (!ids.Add(opportunity.id ?? "")) errors.Add(name + "同一规则的机会标识不能重复");
                foreach (var choice in opportunity.choices ?? new List<CombatOpportunityChoice>())
                {
                    if (choice == null) continue;
                    CombatActionSet recipient = opportunity.recipient == CombatOpportunityRecipient.Instigator
                        ? opportunity.recipientActionSet : set;
                    if (!recipient) continue;
                    CombatActionSet source = recipient;
                    if (!string.IsNullOrEmpty(choice.memberId))
                    {
                        var member = recipient.teamDefinition ? recipient.teamDefinition.members?.Find(item => item != null && item.id == choice.memberId) : null;
                        source = member?.actionSet;
                        if (!source) { errors.Add(name + choice.displayName + "：队伍成员不存在，请关联队伍配置"); continue; }
                    }
                    if (!CombatConfigurationValidation.CollectActions(source, new List<string>()).Exists(action => action != null && action.id == choice.actionId))
                        errors.Add(name + choice.displayName + "：候选动作不属于指定角色的动作集或已装配模组");
                    ValidateCandidateConditions(choice.conditions, source.abilityLibrary, errors, name + choice.displayName + "：");
                }
            }
        }

        static void ValidateCandidateConditions(List<CombatCondition> conditions, CombatAbilityLibrary library,
            List<string> errors, string name)
        {
            var attributes = new HashSet<string>(StringComparer.Ordinal);
            if (library)
                foreach (var attribute in library.attributes ?? new List<CombatAttributeDefinition>())
                    if (attribute != null && !string.IsNullOrWhiteSpace(attribute.id)) attributes.Add(attribute.id);
            foreach (var condition in conditions ?? new List<CombatCondition>())
            {
                // Self belongs to the selected team member. The bound target's library is
                // unknown in an action asset; its references are checked when requested.
                if (condition == null || condition.subject != CombatConditionSubject.Self) continue;
                if (condition.kind == CombatConditionKind.Attribute && !attributes.Contains(condition.key ?? ""))
                    errors.Add(name + "候选角色的条件属性不存在：" + condition.key);
                if ((condition.kind == CombatConditionKind.Effect || condition.kind == CombatConditionKind.EffectStacks) && (!library || library.FindEffect(condition.key) == null))
                    errors.Add(name + "候选角色的条件 Buff 不存在：" + condition.key);
            }
        }
    }
}
