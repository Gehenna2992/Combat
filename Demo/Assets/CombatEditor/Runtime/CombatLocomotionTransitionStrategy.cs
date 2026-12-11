using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/移动与脚步/移动衔接策略", fileName = "新移动衔接策略")]
    public sealed class CombatLocomotionTransitionStrategy : ScriptableObject
    {
        public string displayName = "移动衔接策略";
        public string aliases = "locomotion transition strategy";
        public CombatLocomotionTransitionSettings settings = new CombatLocomotionTransitionSettings();
    }
}
