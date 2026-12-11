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
        public CombatAttributeDefinition FindAttribute(string id) => attributes?.Find(item => item != null && item.id == id);
        public CombatEffectDefinition FindEffect(string id) => effects?.Find(item => item != null && item.id == id);
        public CombatAbilityDefinition FindAbility(string id) => abilities?.Find(item => item != null && item.id == id);
    }
}
