using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/战斗配置/技能与状态库", fileName = "新技能与状态库")]
    public sealed class CombatAbilityLibrary : ScriptableObject
    {
        public string displayName = "新技能与状态库";
        public string aliases = "ability buff effect library gas";
        public List<CombatAttributeDefinition> attributes = CombatAttributeKeys.Defaults();
        public List<CombatEffectDefinition> effects = new List<CombatEffectDefinition>();
        public List<CombatAbilityDefinition> abilities = new List<CombatAbilityDefinition>();
        public List<CombatStateRule> stateRules = new List<CombatStateRule>();
        public IEnumerable<CombatAttributeDefinition> AttributeDefinitions
        {
            get
            {
                bool hasMaximumPoise = false;
                foreach (var attribute in attributes ?? new List<CombatAttributeDefinition>())
                {
                    if (attribute == null || attribute.id == CombatAttributeKeys.CurrentPoise) continue;
                    hasMaximumPoise |= attribute.id == CombatAttributeKeys.MaximumPoise;
                    yield return attribute;
                }
                if (!hasMaximumPoise) yield return CombatAttributeKeys.MaximumPoiseDefinition();
                yield return CombatAttributeKeys.CurrentPoiseDefinition();
            }
        }
        public CombatAttributeDefinition FindAttribute(string id)
        {
            if (id == CombatAttributeKeys.CurrentPoise) return CombatAttributeKeys.CurrentPoiseDefinition();
            return attributes?.Find(item => item != null && item.id == id) ??
                (id == CombatAttributeKeys.MaximumPoise ? CombatAttributeKeys.MaximumPoiseDefinition() : null);
        }
        public CombatEffectDefinition FindEffect(string id) => effects?.Find(item => item != null && item.id == id);
        public CombatAbilityDefinition FindAbility(string id) => abilities?.Find(item => item != null && item.id == id);
    }
}
