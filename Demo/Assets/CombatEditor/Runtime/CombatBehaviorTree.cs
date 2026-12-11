using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatBehaviorNodeKind { Selector, Sequence, Condition, Action, Wait, SetBlackboard }
    public enum CombatEnemyConditionKind { Always, Distance, Angle, HealthRatio, Resource, ActionAvailable, Tag, Blackboard, LastOutcome }
    public enum CombatBlackboardValueKind { Number, Boolean }
    public enum CombatBehaviorNodeStatus { Inactive, Running, Success, Failure, Paused }

    [Serializable]
    public sealed class CombatBlackboardEntry
    {
        public string key = "newValue";
        public string displayName = "新黑板变量";
        public string aliases = "blackboard value";
        public CombatBlackboardValueKind kind;
        public float initialValue;
        public CombatBlackboardEntry Copy() => (CombatBlackboardEntry)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatEnemyCondition
    {
        public CombatEnemyConditionKind kind = CombatEnemyConditionKind.Distance;
        public CombatConditionSubject subject;
        public CombatAttributeComparison comparison = CombatAttributeComparison.LessOrEqual;
        public float value = 2;
        public bool expected = true;
        public string key;
        public string actionId;
        public string targetModuleId;
        public HitOutcome outcome;
        public float maxAge = 1;
        public CombatEnemyCondition Copy() => (CombatEnemyCondition)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatBehaviorNode
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新行为节点";
        public string aliases = "behavior node";
        public Vector2 position;
        public CombatBehaviorNodeKind kind;
        public List<string> children = new List<string>();
        public List<CombatEnemyCondition> conditions = new List<CombatEnemyCondition>();
        public string actionId;
        public string targetModuleId;
        public float blendSeconds = .12f;
        public bool waitForCompletion = true;
        public float waitSeconds = .5f;
        public string blackboardKey;
        public float blackboardValue;
        public CombatBehaviorNode Copy()
        {
            var copy = (CombatBehaviorNode)MemberwiseClone();
            copy.children = children == null ? null : new List<string>(children);
            copy.conditions = conditions?.ConvertAll(condition => condition?.Copy());
            return copy;
        }
    }

    [CreateAssetMenu(menuName = "战斗编辑器/敌人与队伍/敌人行为树", fileName = "新敌人行为树")]
    public sealed class CombatBehaviorTree : ScriptableObject
    {
        public string displayName = "新敌人行为树";
        public string aliases = "behavior tree ai";
        public string rootId;
        public List<CombatBehaviorNode> nodes = new List<CombatBehaviorNode>();
        public List<CombatBlackboardEntry> blackboard = new List<CombatBlackboardEntry>();
    }

    public readonly struct CombatBehaviorNodeState
    {
        public readonly CombatBehaviorNodeStatus Status;
        public readonly string Reason;
        public CombatBehaviorNodeState(CombatBehaviorNodeStatus status, string reason)
        { Status = status; Reason = reason ?? ""; }
    }
}
