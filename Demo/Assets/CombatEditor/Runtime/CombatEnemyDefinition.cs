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
        [Tooltip("敌人 AI 启动后自动接近当前目标，未指定目标时寻找最近的玩家。")]
        public bool autoFollowPlayer = true;
        [Min(0)] public float autoFollowStopDistance = 1.5f;
        [Min(.01f)] public float autoFollowFallbackSpeed = 3.5f;
        public float initialHealth = 100;
        public float initialResource = 100;
        public CombatSimulationBodySettings simulationBody = new CombatSimulationBodySettings();
    }
}
