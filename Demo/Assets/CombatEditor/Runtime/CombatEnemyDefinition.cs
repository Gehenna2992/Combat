using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/敌人与队伍/敌人配置", fileName = "新敌人配置")]
    public sealed class CombatEnemyDefinition : ScriptableObject
    {
        public string displayName = "新敌人";
        public string aliases = "enemy opponent";
        public CombatActionSet actionSet;
        public CombatBehaviorTree behaviorTree;
        public float initialHealth = 100;
        public float initialResource = 100;
    }
}
