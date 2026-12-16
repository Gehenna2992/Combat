using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace CombatEditor
{
    public sealed class CombatBlackboard
    {
        readonly Dictionary<string, CombatBlackboardEntry> definitions;
        readonly Dictionary<string, float> values = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly CombatEnemyBrain diagnosticOwner;
        public IReadOnlyDictionary<string, float> Values { get; }
        internal CombatBlackboard(IEnumerable<CombatBlackboardEntry> entries, CombatEnemyBrain diagnosticOwner = null)
        {
            this.diagnosticOwner = diagnosticOwner;
            definitions = entries.ToDictionary(entry => entry.key, entry => entry.Copy(), StringComparer.Ordinal);
            Values = new ReadOnlyDictionary<string, float>(values); Reset();
        }
        public bool Set(string key, float value)
        {
            if (key == null || !definitions.TryGetValue(key, out var entry) || !CombatValidation.Finite(value) ||
                entry.kind == CombatBlackboardValueKind.Integer && value != Mathf.Round(value) ||
                entry.kind == CombatBlackboardValueKind.Boolean && value != 0 && value != 1)
            {
                diagnosticOwner?.RecordBlackboardFailure(key, value);
                return false;
            }
            bool changed = !values.TryGetValue(key, out float previous) || previous != value;
            values[key] = value;
            if (changed) diagnosticOwner?.RecordBlackboardChange(entry.displayName, key, previous, value);
            return true;
        }
        public bool TryGet(string key, out float value)
        { value = 0; return key != null && values.TryGetValue(key, out value); }
        internal void Reset()
        {
            var previous = diagnosticOwner?.RuntimeDiagnostics.Enabled == true
                ? new Dictionary<string, float>(values, StringComparer.Ordinal) : null;
            values.Clear(); foreach (var entry in definitions.Values) values.Add(entry.key, entry.initialValue);
            if (previous != null)
                foreach (var entry in definitions.Values)
                    if (!previous.TryGetValue(entry.key, out float old) || old != entry.initialValue)
                        diagnosticOwner.RecordBlackboardChange(entry.displayName, entry.key, old, entry.initialValue);
        }
        internal string DescribeValues(int maximum)
        {
            if (values.Count == 0) return "无";
            var lines = definitions.Values.OrderBy(entry => entry.key, StringComparer.Ordinal).Take(maximum).Select(entry =>
                "  " + entry.displayName + "（" + entry.key + "）＝" +
                (entry.kind == CombatBlackboardValueKind.Boolean ? values[entry.key] == 1 ? "是" : "否" :
                    values[entry.key].ToString("G6", CultureInfo.InvariantCulture)));
            return string.Join("\n", lines) + (values.Count > maximum ? "\n  其余 " + (values.Count - maximum) + " 项未展开" : "");
        }
    }

    // Decisions never advance an action executor: the caller owns both clocks and the actor poses.
    // Selectors revisit higher priority branches with observers. Sequences remember completed steps.
    // Switching a branch never forcibly stops a combat action.
    public sealed partial class CombatEnemyBrain : IDisposable
    {
        public const int MaximumLogs = 128;
        readonly CombatActionRunner self;
        CombatActionRunner target;
        readonly Func<Vector3> selfPosition, targetPosition;
        readonly Func<Quaternion> selfRotation, targetRotation;
        readonly Dictionary<string, CombatBehaviorNode> nodes;
        readonly Dictionary<string, string> buffMessages = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, string> parents = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Dictionary<string, NodeMemory> memory = new Dictionary<string, NodeMemory>(StringComparer.Ordinal);
        readonly Dictionary<string, CombatBehaviorNodeState> states = new Dictionary<string, CombatBehaviorNodeState>(StringComparer.Ordinal);
        readonly Dictionary<long, CombatActionRequestResult> endings = new Dictionary<long, CombatActionRequestResult>();
        readonly Queue<long> endingOrder = new Queue<long>();
        readonly Queue<string> logs = new Queue<string>();
        readonly HashSet<string> visited = new HashSet<string>();
        readonly HashSet<string> runningPath = new HashSet<string>();
        readonly string root;
        readonly string treeName;
        readonly CombatEnemyBrain previousDiagnosticBrain;
        bool ticking, disposed, resetNextTick, requestedThisTick;
        long protectedAction;
        int generation, tickGeneration, remainingVisits;
        double remainingWaitTime;
        const float ArrivalTolerance = .001f;
        readonly (float stopDistance, float fallbackSpeed)? automaticFollow;
        (float stopDistance, float fallbackSpeed)? following;
        bool evaluatedFollow;
        internal Func<CombatFollowTarget, CombatActionRunner> SelectFollowTarget;
        public bool IsFollowing => following.HasValue;
        internal bool ControlsFacing => keepFacing || movementKind == CombatBehaviorNodeKind.FaceTarget ||
            movementKind == CombatBehaviorNodeKind.Strafe || movementKind == CombatBehaviorNodeKind.MoveAway ||
            movementKind == CombatBehaviorNodeKind.MaintainDistance;
        public bool IsAutoFollowing => IsFollowing && !evaluatedFollow;
        public bool HasFollowNodes { get; }
        public bool UsesFollowMovement => automaticFollow.HasValue || HasFollowNodes;
        HitOutcome? lastOutcome;
        double lastOutcomeTime;
        CombatReactionRole lastRole;
        public CombatBlackboard Blackboard { get; }
        public IReadOnlyDictionary<string, CombatBehaviorNodeState> NodeStates { get; }
        public IEnumerable<string> Logs => logs;
        public string LastReason { get; private set; } = "尚未开始决策";
        public bool Paused { get; private set; }
        public double Elapsed { get; private set; }
        public HitOutcome? LastOutcome => lastOutcome;
        public CombatReactionRole LastOutcomeRole => lastRole;
        public CombatRuntimeRecordBuffer RuntimeDiagnostics { get; } = new CombatRuntimeRecordBuffer();

        sealed class NodeMemory
        {
            public double waited, entered;
            public int active = -1, iterations;
            public bool admitted;
            public float duration = -1;
            public List<int> order;
            public Dictionary<int, CombatBehaviorNodeStatus> results;
            public Dictionary<CombatEnemyCondition, double> services;
            public int childIndex;
            public bool started;
            public long serial;
            public long requestId;
            public bool finished;
            public CombatBehaviorNodeStatus result;
        }

        public CombatEnemyBrain(CombatEnemyDefinition definition, CombatActionRunner selfRunner, CombatActionRunner targetRunner,
            Func<Vector3> selfPosition, Func<Vector3> targetPosition, Func<Quaternion> selfRotation, Func<Quaternion> targetRotation = null)
        {
            var errors = CombatEnemyValidation.Validate(definition);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors), nameof(definition));
            self = selfRunner ?? throw new ArgumentNullException(nameof(selfRunner)); target = targetRunner;
            this.selfPosition = selfPosition ?? throw new ArgumentNullException(nameof(selfPosition));
            this.targetPosition = targetPosition ?? throw new ArgumentNullException(nameof(targetPosition));
            this.selfRotation = selfRotation ?? throw new ArgumentNullException(nameof(selfRotation)); this.targetRotation = targetRotation;
            root = definition.behaviorTree.rootId;
            treeName = definition.behaviorTree.displayName;
            nodes = definition.behaviorTree.nodes.ToDictionary(node => node.id, node => node.Copy(), StringComparer.Ordinal);
#if UNITY_EDITOR
            sourceTree = definition.behaviorTree;
#endif
            ExpandSubtrees();
            if (definition.autoFollowPlayer)
                automaticFollow = (definition.autoFollowStopDistance, definition.autoFollowFallbackSpeed);
            HasFollowNodes = nodes.Values.Any(node => node.OwnsMovement || node.conditions.Any(c => c.kind == CombatEnemyConditionKind.MaintainFacing));
            foreach (var node in nodes.Values)
            {
                foreach (string child in node.children) parents.Add(child, node.id);
                if (node.kind == CombatBehaviorNodeKind.Buff)
                {
                    var effect = definition.actionSet.abilityLibrary.FindEffect(node.effectId);
                    buffMessages[node.id] = "已向自身施加 Buff · " + effect.displayName + " ×" + node.buffStacks;
                }
            }
            Blackboard = new CombatBlackboard(definition.behaviorTree.blackboard, this);
            NodeStates = new ReadOnlyDictionary<string, CombatBehaviorNodeState>(states);
            self.RequestChanged += OnRequestChanged; Reset();
            // This is a diagnostic association only. The caller still owns decision ticks.
            previousDiagnosticBrain = self.EnemyBrain;
            self.EnemyBrain = this;
        }

        internal void BindTarget(CombatActionRunner runner)
        {
            if (target == runner) return;
            following = null;
            target = runner;
            // Start a fresh decision round without losing Blackboard, hit history or an admitted action.
            generation++;
            resetNextTick = true;
        }

        public bool SetBlackboard(string key, float value) => !disposed && Blackboard.Set(key, value);
        public void NotifyContact(CombatHitResult result, bool selfIsAttacker)
            => ObserveHit(result, selfIsAttacker ? CombatReactionRole.Attacker : CombatReactionRole.Defender);
        public void ObserveHit(CombatHitResult result, CombatReactionRole role)
        {
            if (disposed || !Enum.IsDefined(typeof(HitOutcome), result.outcome) || !Enum.IsDefined(typeof(CombatReactionRole), role)) return;
            lastOutcome = result.outcome; lastOutcomeTime = Elapsed; lastRole = role;
            RecordOutcome();
        }
        public void SetLastOutcome(HitOutcome outcome)
        {
            if (!disposed && Enum.IsDefined(typeof(HitOutcome), outcome))
            { lastOutcome = outcome; lastOutcomeTime = Elapsed; lastRole = CombatReactionRole.Defender; RecordOutcome(); }
        }
        public void Reset()
        {
            if (disposed) return;
            generation++; memory.Clear(); states.Clear(); endings.Clear(); endingOrder.Clear(); logs.Clear(); visited.Clear(); runningPath.Clear();
            following = null; protectedAction = 0;
            ResetDecisions();
            Blackboard.Reset(); Elapsed = 0; lastOutcome = null; lastOutcomeTime = 0;
            resetNextTick = false; Paused = false; LastReason = "已重置行为树";
            foreach (string id in nodes.Keys) states[id] = new CombatBehaviorNodeState(CombatBehaviorNodeStatus.Inactive, "尚未执行");
            RuntimeDiagnostics.Record(self.InputTime, CombatRuntimeDiagnosticSeverity.Information, "行为树已重置，节点记忆和黑板恢复初始配置。",
                category: CombatRuntimeDiagnosticCategory.Blackboard);
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; generation++; self.RequestChanged -= OnRequestChanged;
            following = null; SelectFollowTarget = null;
            memory.Clear(); endings.Clear(); endingOrder.Clear(); Paused = true; LastReason = "行为树已停止";
            RuntimeDiagnostics.Record(self.InputTime, CombatRuntimeDiagnosticSeverity.Information, "行为树已停止。");
            if (ReferenceEquals(self.EnemyBrain, this))
            {
                var previous = previousDiagnosticBrain;
                while (previous != null && previous.disposed) previous = previous.previousDiagnosticBrain;
                self.EnemyBrain = previous;
            }
        }

        public void Tick(float seconds)
        {
            if (disposed || ticking || !CombatValidation.Finite(seconds) || seconds < 0) return;
            ticking = true;
            try
            {
                following = null;
                movementKind = CombatBehaviorNodeKind.Follow;
                keepFacing = false;
                Elapsed += seconds; remainingWaitTime = seconds; tickGeneration = generation;
                string pause = PauseReason();
                bool wasPaused = Paused;
                string previousReason = LastReason;
                Paused = pause != null;
                if (RuntimeDiagnostics.Enabled && (wasPaused != Paused || Paused && previousReason != pause))
                    RuntimeDiagnostics.Record(self.InputTime, Paused ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information,
                        Paused ? "行为树暂停：" + pause : "行为树恢复决策。");
                if (Paused)
                {
                    LastReason = pause;
                    foreach (string id in nodes.Keys)
                        if (id == root || states[id].Status == CombatBehaviorNodeStatus.Running || states[id].Status == CombatBehaviorNodeStatus.Paused)
                            SetState(id, CombatBehaviorNodeStatus.Paused, pause);
                    return;
                }
                if (resetNextTick) { AbortBranch(root); memory.Clear(); resetNextTick = false; decision++; }
                decisionTick++;
                visited.Clear(); requestedThisTick = false; evaluatedFollow = false; remainingVisits = CombatEnemyValidation.MaximumNodes;
                var status = Evaluate(root);
                if (generation != tickGeneration || disposed) return;
                // Wait and failed branches don't own movement. A Follow that just arrived
                // or timed out must still own this decision, even when it requests no step.
                if (!evaluatedFollow && automaticFollow.HasValue && self.Current == null &&
                    TryOffset(null, out var offset) && offset.magnitude > automaticFollow.Value.stopDistance + ArrivalTolerance)
                    following = automaticFollow;
                resetNextTick = status == CombatBehaviorNodeStatus.Success || status == CombatBehaviorNodeStatus.Failure;
                runningPath.Clear();
                foreach (var entry in memory)
                {
                    if (entry.Value.serial == 0 || self.Current?.Serial != entry.Value.serial || self.Current.RequestId != entry.Value.requestId) continue;
                    string ancestor = entry.Key;
                    do { runningPath.Add(ancestor); } while (parents.TryGetValue(ancestor, out ancestor));
                }
                foreach (string id in nodes.Keys)
                {
                    if (visited.Contains(id)) continue;
                    SetState(id, CombatBehaviorNodeStatus.Inactive, "本轮未选择此分支");
                    if (!runningPath.Contains(id)) memory.Remove(id);
                }
                LastReason = states[root].Reason;
            }
            finally { ticking = false; }
        }

        string PauseReason()
        {
            if (self.Effects.GetBase(CombatAttributeKeys.Health) <= 0) return "敌人生命耗尽，停止决策";
            if (target == null) return "目标不存在，暂停决策";
            if (target.Context.Self is CombatActionActor actor && (!actor.isActiveAndEnabled || !actor.IsDeployed || actor.Runner != target))
                return "目标尚未部署或已退出，暂停决策";
            if (target.Effects.GetBase(CombatAttributeKeys.Health) <= 0) return "目标生命耗尽，暂停决策";
            if (self.ResponseLockRemaining > 0) return "弹反或受击硬直中，暂停主动决策";
            if (self.Current?.IsReaction == true) return "受击响应动作尚未结束，暂停主动决策";
            if (self.FreezeRemaining > 0) return "卡肉冻结中，暂停主动决策";
            return null;
        }

        CombatBehaviorNodeStatus Evaluate(string id)
        {
            if (disposed || generation != tickGeneration) return CombatBehaviorNodeStatus.Failure;
            if (--remainingVisits < 0 || !visited.Add(id)) return SetState(id, CombatBehaviorNodeStatus.Failure, "本帧行为树执行限额已用尽");
            var node = nodes[id];
            if (!memory.TryGetValue(id, out var local)) memory.Add(id, local = new NodeMemory());
            return EvaluateDecorated(node, local);
        }

        CombatBehaviorNodeStatus Execute(CombatBehaviorNode node, NodeMemory local)
        {
            string id = node.id;
            if (node.kind != CombatBehaviorNodeKind.Action) local.started = true;
            switch (node.kind)
            {
                case CombatBehaviorNodeKind.Selector:
                    return Priority(node, local);
                case CombatBehaviorNodeKind.Sequence:
                case CombatBehaviorNodeKind.RandomSequence:
                case CombatBehaviorNodeKind.RunSubtree:
                    return Sequence(node, local);
                case CombatBehaviorNodeKind.SimpleParallel:
                case CombatBehaviorNodeKind.Parallel:
                    return Parallel(node, local);
                case CombatBehaviorNodeKind.RandomSelector:
                case CombatBehaviorNodeKind.WeightedSelector:
                case CombatBehaviorNodeKind.ProbabilitySelector:
                case CombatBehaviorNodeKind.RoundRobin:
                    return Choose(node, local);
                case CombatBehaviorNodeKind.Condition:
                    return SetState(id, CombatBehaviorNodeStatus.Success, "所有条件满足");
                case CombatBehaviorNodeKind.RandomWait:
                case CombatBehaviorNodeKind.Wait:
                    if (local.duration < 0) local.duration = node.kind == CombatBehaviorNodeKind.RandomWait
                        ? Mathf.Lerp(node.waitSeconds, node.maximumWait, Sample()) : node.waitSeconds;
                    // All waits share one frame budget, including nested sequences and
                    // selector fallbacks. Only the unconsumed remainder may enter a later wait.
                    double consumed = Math.Min(Math.Max(0, local.duration - local.waited), remainingWaitTime);
                    remainingWaitTime -= consumed;
                    local.waited = Math.Min(local.duration, local.waited + consumed);
                    return SetState(id, local.waited >= local.duration ? CombatBehaviorNodeStatus.Success : CombatBehaviorNodeStatus.Running,
                        local.waited >= local.duration ? "等待完成" : "等待中");
                case CombatBehaviorNodeKind.SetBlackboard:
                    if (!local.finished)
                    { local.result = Blackboard.Set(node.blackboardKey, node.blackboardValue) ? CombatBehaviorNodeStatus.Success : CombatBehaviorNodeStatus.Failure; local.finished = true; }
                    return local.result == CombatBehaviorNodeStatus.Success
                        ? SetState(id, local.result, "黑板变量已设置：" + node.blackboardKey)
                        : FailNode(id, "黑板变量写入失败");
                case CombatBehaviorNodeKind.Buff:
                    if (!local.finished)
                    {
                        long handle = self.Effects.Apply(node.effectId, self, node.buffDuration, self.Context.Self, node.buffStacks, out var failure);
                        if (handle == 0) return FailNode(id, "施加 Buff 失败：" + failure);
                        local.finished = true;
                    }
                    return SetState(id, CombatBehaviorNodeStatus.Success, buffMessages[id]);
                case CombatBehaviorNodeKind.Follow:
                    return EvaluateFollow(node, local);
                case CombatBehaviorNodeKind.Action:
                    return EvaluateAction(node, local);
                default:
                    return ExtraTask(node, local);
            }
        }

        CombatBehaviorNodeStatus EvaluateFollow(CombatBehaviorNode node, NodeMemory local)
        {
            evaluatedFollow = true;
            if (self.Current != null)
                return SetState(node.id, CombatBehaviorNodeStatus.Running, "等待当前动作结束后追踪");
            if (SelectFollowTarget != null)
            {
                var selected = SelectFollowTarget(node.followTarget);
                if (selected == null) return FailNode(node.id, "没有可追踪的目标");
                target = selected;
            }
            if (!TryOffset(null, out var offset)) return FailNode(node.id, "无法取得追踪位置");
            if (offset.magnitude <= node.stopDistance + ArrivalTolerance)
                return SetState(node.id, CombatBehaviorNodeStatus.Success, "已进入停止距离");
            if (node.followTimeout > 0)
            {
                double consumed = Math.Min(remainingWaitTime, node.followTimeout - local.waited);
                local.waited += consumed;
                remainingWaitTime -= consumed;
                if (local.waited >= node.followTimeout) return FailNode(node.id, "追踪超时");
            }
            following = (node.stopDistance, node.fallbackSpeed);
            return SetState(node.id, CombatBehaviorNodeStatus.Running, "正在追踪目标");
        }

        bool TryOffset(Vector3? position, out Vector3 offset)
        {
            offset = default;
            try { offset = targetPosition() - (position ?? selfPosition()); }
            catch (Exception) { return false; }
            offset.y = 0;
            return Finite(offset) && CombatValidation.Finite(offset.sqrMagnitude);
        }

        // A decision may span several movement steps. Recheck the distance on each step.
        public void TickFollowMovement(CombatLocomotionController controller, Vector3 position, float yaw,
            float delta, bool grounded, bool actionAtStepStart, out Vector3 displacement, out float rotation)
        {
            displacement = Vector3.zero;
            rotation = 0;
            if (disposed || !UsesFollowMovement || Paused || PauseReason() != null || delta < 0 || !CombatValidation.Finite(delta))
            {
                if (Paused && self.Current == null && self.FreezeRemaining <= 0 && self.ResponseLockRemaining <= 0)
                    controller?.StopFollowing();
                else controller?.Suspend();
                return;
            }
            var movement = following.GetValueOrDefault();
            bool face = ControlsFacing;
            if (face && self.Current == null && !actionAtStepStart && TryOffset(position, out var look) && look.sqrMagnitude > .00001f)
                rotation = Mathf.Clamp(Mathf.DeltaAngle(yaw, Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg), -540 * delta, 540 * delta);
            Vector3 direction = Vector3.zero;
            float available = 0;
            if (IsFollowing && !actionAtStepStart && self.Current == null && TryOffset(position, out var offset))
            {
                available = Mathf.Max(0, offset.magnitude - movement.stopDistance);
                if (movementKind == CombatBehaviorNodeKind.Strafe)
                {
                    available = float.MaxValue;
                    direction = Vector3.Cross(Vector3.up, offset.normalized) * strafeSign;
                }
                else if (movementKind == CombatBehaviorNodeKind.MoveAway)
                {
                    available = Mathf.Max(0, movement.stopDistance - offset.magnitude);
                    direction = offset.sqrMagnitude > .00001f ? -offset.normalized : Vector3.back;
                }
                else if (available > ArrivalTolerance) direction = offset.normalized;
            }
            if (controller != null)
            {
                // Feed zero input after arrival so the normal stop and idle transitions can finish.
                controller.Tick(new Vector2(direction.x, direction.z), actionAtStepStart || self.Current != null ? 0 : delta,
                    yaw, grounded, true, self.Current != null, self.Context, self.LocomotionPredicates, out var step, out var turn,
                    allowActionRequests: false);
                if (direction == Vector3.zero || self.Current != null || delta <= 0) return;
                step.y = 0;
                displacement = Vector3.ClampMagnitude(step, available);
                if (!face) rotation = turn;
            }
            else if (direction != Vector3.zero && delta > 0)
            {
                displacement = direction * Mathf.Min(available, movement.fallbackSpeed * delta);
                float desiredYaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                if (!face) rotation = Mathf.DeltaAngle(yaw, Mathf.MoveTowardsAngle(yaw, desiredYaw, 540f * delta));
            }
        }

        CombatBehaviorNodeStatus EvaluateAction(CombatBehaviorNode node, NodeMemory local)
        {
            if (local.finished) return local.result == CombatBehaviorNodeStatus.Success
                ? SetState(node.id, local.result, "本节点动作已完成") : FailNode(node.id, "本节点动作被取消");
            if (local.serial != 0)
            {
                if (self.Current?.Serial == local.serial && self.Current.RequestId == local.requestId)
                    return SetState(node.id, CombatBehaviorNodeStatus.Running, "等待本节点动作结束");
                bool completed = endings.TryGetValue(local.serial, out var ending) && ending.RequestId == local.requestId && ending.State == CombatActionRequestState.Completed;
                local.finished = true; local.result = completed ? CombatBehaviorNodeStatus.Success : CombatBehaviorNodeStatus.Failure;
                return completed ? SetState(node.id, local.result, "本节点动作自然完成") : FailNode(node.id, "本节点动作被取消或替换");
            }
            if (self.Current != null && self.Current.Serial == protectedAction)
                return SetState(node.id, CombatBehaviorNodeStatus.Running, "保留当前动作，等待自然结束");
            if (self.Current?.Definition.id == node.actionId)
                return SetState(node.id, CombatBehaviorNodeStatus.Running, "相同动作正在执行，等待结束后再请求");
            if (requestedThisTick) return SetState(node.id, CombatBehaviorNodeStatus.Running, "等待下一帧提交动作请求");
            string pause = PauseReason();
            if (pause != null) return SetState(node.id, CombatBehaviorNodeStatus.Paused, pause);
            requestedThisTick = true;
            var result = self.Request(new CombatActionRequest { actionId = node.actionId, targetModuleId = node.targetModuleId,
                source = CombatActionRequestSource.AI, policy = CombatActionRequestPolicy.RespectInterruptWindows, blendSeconds = node.blendSeconds });
            if (disposed || generation != tickGeneration) return CombatBehaviorNodeStatus.Failure;
            if (RuntimeDiagnostics.Enabled)
                RuntimeDiagnostics.Record(self.InputTime, result.Accepted ? CombatRuntimeDiagnosticSeverity.Information : CombatRuntimeDiagnosticSeverity.Warning,
                    "行为节点「" + node.displayName + "」请求动作「" + node.actionId + "」：" + result.Reason,
                    NodeDetail(node.id, result.RequestId, result.Serial), sourceId: node.id);
            if (!result.Accepted || result.State == CombatActionRequestState.Cancelled) return FailNode(node.id, result.Reason);
            local.serial = result.Serial; local.requestId = result.RequestId; local.started = true;
            if (endings.TryGetValue(result.Serial, out var end) && end.RequestId == result.RequestId)
            {
                local.finished = true; local.result = end.State == CombatActionRequestState.Completed ? CombatBehaviorNodeStatus.Success : CombatBehaviorNodeStatus.Failure;
                return end.State == CombatActionRequestState.Completed ? SetState(node.id, local.result, "本节点动作自然完成")
                    : FailNode(node.id, "动作启动回调已取消或替换该动作");
            }
            if (self.Current?.Serial != result.Serial || self.Current.RequestId != result.RequestId)
                return FailNode(node.id, "动作启动回调已改变执行状态");
            if (!node.waitForCompletion) { local.finished = true; local.result = CombatBehaviorNodeStatus.Success; }
            return SetState(node.id, node.waitForCompletion ? CombatBehaviorNodeStatus.Running : CombatBehaviorNodeStatus.Success,
                node.waitForCompletion ? "动作已启动，等待结束" : "动作请求已提交");
        }

        CombatBehaviorNodeStatus FailNode(string id, string reason)
        {
            return SetState(id, CombatBehaviorNodeStatus.Failure, reason);
        }
        void ResetBranchMemory(string id)
        {
            // A failed or unselected branch never owns permission to stop the runner. Keep
            // the executing action token so a later revisit cannot replay that same action.
            if (!memory.TryGetValue(id, out var local) || local.serial == 0 || self.Current?.Serial != local.serial || self.Current.RequestId != local.requestId)
                memory.Remove(id);
            foreach (string child in nodes[id].children) ResetBranchMemory(child);
        }
        void KeepCompletedState(string id)
        {
            visited.Add(id);
            foreach (string child in nodes[id].children) KeepCompletedState(child);
        }

        bool EvaluateCondition(CombatEnemyCondition condition, out string reason)
        {
            reason = ""; bool passed; float actual;
            var subject = condition.subject == CombatConditionSubject.Self ? self : target;
            switch (condition.kind)
            {
                case CombatEnemyConditionKind.Always: passed = true; break;
                case CombatEnemyConditionKind.Distance:
                case CombatEnemyConditionKind.Angle:
                    Vector3 from, to; Quaternion rotation = Quaternion.identity;
                    try
                    {
                        from = condition.subject == CombatConditionSubject.Self ? selfPosition() : targetPosition();
                        to = condition.subject == CombatConditionSubject.Self ? targetPosition() : selfPosition();
                        if (condition.kind == CombatEnemyConditionKind.Angle)
                        {
                            if (condition.subject == CombatConditionSubject.Target && targetRotation == null)
                            { reason = "目标朝向暂不可用"; return false; }
                            rotation = condition.subject == CombatConditionSubject.Self ? selfRotation() : targetRotation();
                        }
                    }
                    catch (Exception) { reason = "角色位置或朝向暂不可用"; return false; }
                    if (!Finite(from) || !Finite(to) || !Finite(rotation)) { reason = "角色位置或朝向包含非有限数值"; return false; }
                    actual = condition.kind == CombatEnemyConditionKind.Distance ? Vector3.Distance(from, to) : Mathf.Abs(CombatHitResolver.IncomingAngle(rotation, to - from));
                    if (condition.kind == CombatEnemyConditionKind.Distance && gates.TryGetValue(condition, out var gate)) gate.sample = actual;
                    passed = Compare(actual, condition.value, condition.comparison); break;
                case CombatEnemyConditionKind.HealthRatio:
                    if (subject == null) { reason = "生命条件对象不存在"; return false; }
                    float maximum = subject.InitialHealth;
                    actual = maximum > 0 ? subject.Effects.GetBase(CombatAttributeKeys.Health) / maximum : 0;
                    passed = Compare(actual, condition.value, condition.comparison); break;
                case CombatEnemyConditionKind.Resource:
                    if (subject == null) { reason = "资源条件对象不存在"; return false; }
                    passed = Compare(subject.Resource, condition.value, condition.comparison); break;
                case CombatEnemyConditionKind.ActionAvailable:
                    // This action reference belongs to the enemy's action set; subject is relevant
                    // to spatial/attribute/tag conditions, not action ownership.
                    passed = self.CanRequestAction(condition.actionId, out reason, condition.targetModuleId); break;
                case CombatEnemyConditionKind.Tag:
                    if (subject == null) { reason = "标签条件对象不存在"; return false; }
                    passed = subject.Effects.HasTag(condition.key) || subject.Context.Self?.HasTag(condition.key) == true; break;
                case CombatEnemyConditionKind.Blackboard:
                    if (!Blackboard.TryGet(condition.key, out actual)) { reason = "黑板变量不存在：" + condition.key; return false; }
                    passed = Compare(actual, condition.value, condition.comparison); break;
                case CombatEnemyConditionKind.LastOutcome:
                    passed = lastOutcome.HasValue && lastOutcome.Value == condition.outcome && Elapsed - lastOutcomeTime <= condition.maxAge; break;
                case CombatEnemyConditionKind.Attribute:
                    passed = subject != null && subject.Effects.TryGetAttribute(condition.attributeId, out actual) && Compare(actual, condition.value, condition.comparison); break;
                case CombatEnemyConditionKind.HasBuff:
                    passed = subject != null && Compare(subject.Effects.GetEffectStacks(condition.key), condition.value, condition.comparison); break;
                case CombatEnemyConditionKind.CurrentAction: passed = subject?.Current?.Definition.id == condition.actionId; break;
                case CombatEnemyConditionKind.TargetValid: passed = target != null && target.Effects.GetBase(CombatAttributeKeys.Health) > 0; break;
                case CombatEnemyConditionKind.CombatTime: passed = Compare((float)Elapsed, condition.value, condition.comparison); break;
                default: reason = "未知行为条件"; return false;
            }
            if (passed == condition.expected) { reason = ""; return true; }
            if (string.IsNullOrEmpty(reason)) reason = "条件未满足：" + ConditionName(condition.kind);
            return false;
        }

        void OnRequestChanged(CombatActionRequestResult result)
        {
            if (disposed || result.Serial == 0 || result.State != CombatActionRequestState.Completed && result.State != CombatActionRequestState.Cancelled) return;
            if (!endings.ContainsKey(result.Serial)) endingOrder.Enqueue(result.Serial);
            endings[result.Serial] = result;
            while (endingOrder.Count > CombatEnemyValidation.MaximumNodes) endings.Remove(endingOrder.Dequeue());
            if (RuntimeDiagnostics.Enabled)
                foreach (var entry in memory)
                {
                    if (entry.Value.serial != result.Serial || entry.Value.requestId != result.RequestId) continue;
                    RuntimeDiagnostics.Record(self.InputTime, result.State == CombatActionRequestState.Cancelled
                        ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information,
                        "行为节点「" + nodes[entry.Key].displayName + "」关联动作" +
                        (result.State == CombatActionRequestState.Completed ? "已完成：" : "被取消：") + result.Reason,
                        NodeDetail(entry.Key, result.RequestId, result.Serial), sourceId: entry.Key);
                }
        }
        CombatBehaviorNodeStatus SetState(string id, CombatBehaviorNodeStatus status, string reason)
        {
            if (disposed || ticking && generation != tickGeneration) return status;
            var next = new CombatBehaviorNodeState(status, reason);
            if (!states.TryGetValue(id, out var old) || old.Status != status || old.Reason != next.Reason)
            {
                states[id] = next;
                logs.Enqueue(Elapsed.ToString("F2") + " 秒 · " + nodes[id].displayName + " · " + StatusName(status) + " · " + next.Reason);
                while (logs.Count > MaximumLogs) logs.Dequeue();
                if (RuntimeDiagnostics.Enabled)
                    RuntimeDiagnostics.Record(self.InputTime, status == CombatBehaviorNodeStatus.Failure || status == CombatBehaviorNodeStatus.Paused
                        ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information,
                        "行为节点「" + nodes[id].displayName + "」 · " + StatusName(status) + " · " + next.Reason, NodeDetail(id), sourceId: id);
            }
            return status;
        }

        internal void RecordBlackboardChange(string name, string key, float previous, float next)
        {
            if (!disposed && RuntimeDiagnostics.Enabled)
                RuntimeDiagnostics.Record(self.InputTime, CombatRuntimeDiagnosticSeverity.Information,
                    "黑板「" + name + "」（" + key + "）变化：" + Number(previous) + " → " + Number(next),
                    category: CombatRuntimeDiagnosticCategory.Blackboard);
        }
        internal void RecordBlackboardFailure(string key, float value)
        {
            if (!disposed && RuntimeDiagnostics.Enabled)
                RuntimeDiagnostics.Record(self.InputTime, CombatRuntimeDiagnosticSeverity.Warning,
                    "黑板写入失败：变量「" + (key ?? "未指定") + "」不存在或数值不符合配置；尝试值 " + Number(value),
                    category: CombatRuntimeDiagnosticCategory.Blackboard);
        }
        void RecordOutcome()
        {
            if (RuntimeDiagnostics.Enabled)
                RuntimeDiagnostics.Record(self.InputTime, CombatRuntimeDiagnosticSeverity.Information,
                    "行为树收到攻防结果：" + OutcomeName(lastOutcome.Value) + "（" + (lastRole == CombatReactionRole.Attacker ? "作为攻击者" : "作为防御者") + "）。");
        }
        string NodeDetail(string id, long? requestId = null, long? serial = null)
        {
            var node = nodes[id];
            memory.TryGetValue(id, out var local);
            return "节点标识：" + id + "　节点类型：" + KindName(node.kind) + "\n节点路径：" + NodePath(id) +
                "\n请求编号：" + (requestId ?? local?.requestId ?? 0) + "　动作执行编号：" + (serial ?? local?.serial ?? 0) +
                "　行为树时间：" + Elapsed.ToString("F3", CultureInfo.InvariantCulture) + " 秒";
        }
        string NodePath(string id)
        {
            var path = new List<string>();
            do { path.Add(Short(nodes[id].displayName, 48)); } while (parents.TryGetValue(id, out id));
            path.Reverse();
            return Short(string.Join(" → ", path), 1200);
        }

        /// <summary>Reads compiled node state and memory; never evaluates decisions or pose providers.</summary>
        public string GetBlackboardDiagnosticSnapshot()
        {
            var text = "黑板状态 · " + Short(treeName, 80) + "\n行为树：" +
                (disposed ? "已停止" : Paused ? "暂停" : "决策中") + "\n变量：\n" + Blackboard.DescribeValues(64);
            return Short(text, 4096);
        }

        /// <summary>Reads compiled node state and memory; never evaluates decisions or pose providers.</summary>
        public string GetDiagnosticSnapshot()
        {
            var text = new StringBuilder("敌人行为树 · ").Append(Short(treeName, 80))
                .Append("\n状态：").Append(disposed ? "已停止" : Paused ? "暂停" : "决策中")
                .Append("　累计决策时间：").Append(Elapsed.ToString("F3", CultureInfo.InvariantCulture)).Append(" 秒")
                .Append("\n原因：").Append(Short(LastReason, 240));
            if (IsFollowing)
                text.Append("\n移动：").Append(IsAutoFollowing ? "战斗自动追踪" : "Follow 节点")
                    .Append("　停止距离 ").Append(Number(following.Value.stopDistance)).Append(" 米");
            var active = nodes.Values.Where(node => states.TryGetValue(node.id, out var state) &&
                (state.Status == CombatBehaviorNodeStatus.Running || state.Status == CombatBehaviorNodeStatus.Paused)).ToList();
            var leaves = active.Where(node => !node.children.Any(child => active.Any(item => item.id == child))).ToList();
            text.Append(disposed ? "\n停止时执行路径：" : "\n执行路径：").Append(leaves.Count == 0 ? "无执行中的分支" : "");
            foreach (var node in leaves.Take(3)) text.Append("\n  ").Append(Short(NodePath(node.id), 360));
            if (leaves.Count > 3) text.Append("\n  其余 ").Append(leaves.Count - 3).Append(" 条执行路径未展开");
            var visible = nodes.Values.Where(node => states[node.id].Status != CombatBehaviorNodeStatus.Inactive)
                .OrderBy(node => states[node.id].Status == CombatBehaviorNodeStatus.Running || states[node.id].Status == CombatBehaviorNodeStatus.Paused ? 0 :
                    states[node.id].Status == CombatBehaviorNodeStatus.Failure ? 1 : 2).ToList();
            text.Append(disposed ? "\n停止时节点状态：" : "\n节点状态：");
            if (visible.Count == 0) text.Append("尚未执行");
            foreach (var node in visible.Take(10))
            {
                var state = states[node.id];
                text.Append("\n  ").Append(Short(node.displayName, 32)).Append("（").Append(Short(node.id, 40)).Append("／")
                    .Append(KindName(node.kind)).Append("） · ").Append(StatusName(state.Status)).Append(" · ").Append(Short(state.Reason, 64));
                if (memory.TryGetValue(node.id, out var local) && local.requestId != 0)
                    text.Append(" · 请求 #").Append(local.requestId).Append("／执行 #").Append(local.serial);
            }
            if (visible.Count > 10) text.Append("\n  其余 ").Append(visible.Count - 10).Append(" 个节点状态未展开");
            text.Append("\n黑板变量：");
            if (Blackboard.Values.Count == 0) text.Append("无");
            foreach (var value in Blackboard.Values.Take(24))
                text.Append("\n  ").Append(Short(value.Key, 64)).Append(" = ").Append(Number(value.Value));
            if (Blackboard.Values.Count > 24) text.Append("\n  其余 ").Append(Blackboard.Values.Count - 24).Append(" 项未展开");
            if (lastOutcome.HasValue) text.Append("\n最近攻防结果：").Append(OutcomeName(lastOutcome.Value)).Append("　距今 ")
                .Append((Elapsed - lastOutcomeTime).ToString("F3", CultureInfo.InvariantCulture)).Append(" 秒");
            return Short(text.ToString(), 4096);
        }
        static string Number(float value) => value.ToString("G6", CultureInfo.InvariantCulture);
        static string Short(string value, int limit) => string.IsNullOrEmpty(value) ? "未命名" : value.Length > limit ? value.Substring(0, limit) + "…" : value;
        static string KindName(CombatBehaviorNodeKind kind) => kind == CombatBehaviorNodeKind.SetBlackboard ? "Set Blackboard" : kind.ToString();
        static string OutcomeName(HitOutcome outcome) => new[] { "普通命中", "被格挡", "被弹反", "被闪避", "被完美闪避", "破防" }[(int)outcome];
        static bool Compare(float actual, float desired, CombatAttributeComparison comparison)
        {
            if (!CombatValidation.Finite(actual)) return false;
            switch (comparison)
            {
                case CombatAttributeComparison.Equal: return actual == desired;
                case CombatAttributeComparison.NotEqual: return actual != desired;
                case CombatAttributeComparison.Greater: return actual > desired;
                case CombatAttributeComparison.GreaterOrEqual: return actual >= desired;
                case CombatAttributeComparison.Less: return actual < desired;
                default: return actual <= desired;
            }
        }
        static bool Finite(Vector3 value) => CombatValidation.Finite(value.x) && CombatValidation.Finite(value.y) && CombatValidation.Finite(value.z);
        static bool Finite(Quaternion value) => CombatValidation.Finite(value.x) && CombatValidation.Finite(value.y) && CombatValidation.Finite(value.z) && CombatValidation.Finite(value.w);
        static string StatusName(CombatBehaviorNodeStatus status) => new[] { "未执行", "执行中", "成功", "失败", "暂停" }[(int)status];
        static string ConditionName(CombatEnemyConditionKind kind) => new[] { "固定判断", "距离", "朝向角度", "生命比例", "战斗资源", "动作可用性", "状态标签", "黑板变量", "最近攻防结果", "属性", "Buff 层数", "当前动作", "有效目标", "战斗时长" }[(int)kind];
    }
}
