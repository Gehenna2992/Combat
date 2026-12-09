using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CombatEditor
{
    /// <summary>One resolution path for runtime, timeline and graph. Returned edges are detached copies in seconds.</summary>
    public static class CombatComboRules
    {
        public static CombatComboGroup FindGroup(CombatActionSet set, string id)
        {
            if (!set || string.IsNullOrEmpty(id)) return null;
            var actions = CombatConfigurationValidation.CollectActions(set, new List<string>());
            return CombatComboValidation.CollectGroups(set, actions, new List<string>()).Find(group => group.id == id);
        }

        public static List<ActionTransition> EffectiveTransitions(CombatAction action, CombatComboGroup group)
        {
            var result = new List<ActionTransition>();
            if (action == null) return result;
            var localIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in action.transitions ?? new List<ActionTransition>())
            {
                if (edge == null) { result.Add(null); continue; }
                localIds.Add(edge.id ?? "");
                var copy = edge.Copy(); copy.inheritedComboGroupId = null; result.Add(copy);
            }
            if (group != null && action.comboGroupId == group.id && action.inheritSharedTransitions)
            {
                var disabled = new HashSet<string>(action.disabledSharedTransitionIds ?? new List<string>(), StringComparer.Ordinal);
                foreach (var edge in group.sharedTransitions ?? new List<ActionTransition>())
                {
                    if (edge == null || localIds.Contains(edge.id ?? "") || disabled.Contains(edge.id ?? "")) continue;
                    var copy = edge.Copy();
                    copy.start *= action.duration; copy.end *= action.duration;
                    copy.inheritedComboGroupId = group.id;
                    result.Add(copy);
                }
            }
            // At equal priority local rules precede inherited rules, and either precedes generated resume rules.
            return result.OrderByDescending(edge => edge?.priority ?? int.MinValue).ToList();
        }

        public static CombatComboMemoryPolicy ResolveMemoryPolicy(CombatAction action, CombatComboGroup rememberedGroup)
        {
            if (action == null) return CombatComboMemoryPolicy.Clear;
            if (action.comboMemoryPolicy != CombatComboMemoryPolicy.Inherit) return action.comboMemoryPolicy;
            return rememberedGroup?.useSharedSettings == true ? rememberedGroup.defaultMemoryPolicy : CombatComboMemoryPolicy.Clear;
        }

        public static bool TryGetResumeWindow(CombatAction action, CombatComboGroup rememberedGroup, out Vector2 range)
        {
            range = Vector2.zero;
            if (action == null || action.comboResumePolicy == CombatComboResumePolicy.Disabled) return false;
            // An existing explicit window remains explicit when its group opts into shared settings.
            if (action.comboResumePolicy == CombatComboResumePolicy.Window || action.allowComboResume)
            {
                range = new Vector2(action.comboResumeStart, action.comboResumeEnd); return true;
            }
            if (rememberedGroup?.useSharedSettings != true || !rememberedGroup.defaultAllowResume) return false;
            range = new Vector2(0, action.duration); return true;
        }
    }
}
