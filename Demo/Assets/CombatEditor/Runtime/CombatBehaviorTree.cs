using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatBehaviorNodeKind { Selector, Sequence, Condition, Action, Wait, SetBlackboard, Buff, Follow,
        RandomSelector, WeightedSelector, ProbabilitySelector, RandomSequence, SimpleParallel, Parallel, RoundRobin,
        RandomWait, FaceTarget, StopMovement, MoveAway, Strafe, MaintainDistance, RemoveBuff, SelectTarget, ModifyBlackboard, RunSubtree }
    public enum CombatFollowTarget { Current, NearestPlayer, LowestHealthPlayer }
    public enum CombatEnemyConditionKind { Always, Distance, Angle, HealthRatio, Resource, ActionAvailable, Tag, Blackboard, LastOutcome,
        Attribute, HasBuff, CurrentAction, TargetValid, CombatTime,
        Interval, Probability, Once, TimeLimit, Loop, RepeatUntil, ForceSuccess, ForceFailure, Inverter,
        UpdateTarget, UpdateDistance, UpdateAngle, UpdateAttribute, UpdatePhase, UpdateBlackboard, MaintainFacing }
    public enum CombatObserverAbort { None, Self, LowerPriority, Both }
    public enum CombatCooldownStart { Enter, Success, Exit }
    public enum CombatProbabilityMode { Decision, Entry, Periodic }
    public enum CombatOnceReset { Combat, Phase, Parent }
    public enum CombatParallelPolicy { All, Any, Count }
    public enum CombatBlackboardOperation { Add, Subtract, Multiply, Divide }
    public enum CombatAbortPolicy { KeepAction, WaitForEnd, RequestInterrupt }
    public enum CombatBreakpoint { None, Enter, Success, Failure, ConditionChange }
    public enum CombatBlackboardValueKind { Number, Boolean, Integer }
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
        public bool disabled;
        public CombatObserverAbort observer;
        public CombatAbortPolicy abortPolicy;
        public float seconds = 4, deviation, probability = .5f, retrySeconds = 1;
        public bool initialCooldown, immediate = true, restartTimer = true;
        public string group, attributeId;
        public CombatCooldownStart cooldownStart;
        public CombatProbabilityMode probabilityMode;
        public CombatOnceReset onceReset;
        public int count = 3;
        public CombatFollowTarget target;
        public CombatEnemyConditionKind untilKind = CombatEnemyConditionKind.Distance;
        public bool IsService => kind >= CombatEnemyConditionKind.UpdateTarget;
        public bool IsPredicate => kind <= CombatEnemyConditionKind.CombatTime;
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
        public string effectId;
        public int buffStacks = 1;
        public float buffDuration;
        public CombatFollowTarget followTarget;
        public float stopDistance = 1.5f;
        public float fallbackSpeed = 3.5f;
        public float followTimeout;
        public bool disabled, lockOrder, waitForBackground, retryOther = true;
        public float weight = 1, chance = .5f, maximumWait = 1.5f, maxDistance = 3;
        public int avoidRecent, successCount = 1, failureCount = 1;
        public CombatParallelPolicy successPolicy, failurePolicy = CombatParallelPolicy.Any;
        public CombatBlackboardOperation operation;
        public bool strafeLeft;
        public CombatBehaviorTree subtree;
        public bool IsComposite => Composite(kind);
        public static bool Composite(CombatBehaviorNodeKind k) =>
            k == CombatBehaviorNodeKind.Selector || k == CombatBehaviorNodeKind.Sequence ||
            k >= CombatBehaviorNodeKind.RandomSelector && k <= CombatBehaviorNodeKind.RoundRobin;
        public bool OwnsMovement => kind == CombatBehaviorNodeKind.Follow ||
            kind >= CombatBehaviorNodeKind.FaceTarget && kind <= CombatBehaviorNodeKind.MaintainDistance;
        public CombatBehaviorNode Copy()
        {
            var copy = (CombatBehaviorNode)MemberwiseClone();
            copy.children = children == null ? null : new List<string>(children);
            copy.conditions = conditions?.ConvertAll(condition => condition?.Copy());
            return copy;
        }
    }

    [Serializable]
    public sealed class CombatBehaviorComment
    {
        public string id = Guid.NewGuid().ToString("N");
        public string title = "新注释";
        public string description;
        public Color color = new Color(.24f, .64f, .83f);
        public Rect bounds;
    }

    public sealed class CombatBehaviorTree : ScriptableObject
    {
        public string displayName = "新敌人行为树";
        public string aliases = "behavior tree ai";
        public string rootId;
        public List<CombatBehaviorNode> nodes = new List<CombatBehaviorNode>();
        public List<CombatBehaviorComment> comments = new List<CombatBehaviorComment>();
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
