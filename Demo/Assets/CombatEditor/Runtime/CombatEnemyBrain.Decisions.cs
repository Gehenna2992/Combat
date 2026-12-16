using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using K = CombatEditor.CombatEnemyConditionKind;
using N = CombatEditor.CombatBehaviorNodeKind;
using S = CombatEditor.CombatBehaviorNodeStatus;

namespace CombatEditor
{
    public sealed partial class CombatEnemyBrain
    {
        // Lives on the brain instance, outside the short-lived sequence/selector memory.
        sealed class GateState
        {
            public double ready, nextSample, nextService = -1;
            public bool used;
            public bool? passed;
            public float sample;
            public int decision = -1, tick = -1;
            public float phase;
        }

        readonly Dictionary<CombatEnemyCondition, GateState> gates = new Dictionary<CombatEnemyCondition, GateState>();
        readonly Dictionary<string, double> shared = new Dictionary<string, double>();
        readonly Dictionary<string, int> cursors = new Dictionary<string, int>();
        readonly Dictionary<string, Queue<int>> history = new Dictionary<string, Queue<int>>();
        readonly System.Random random = new System.Random();
        int decision, decisionTick;
        bool keepFacing;
        N movementKind;
        float strafeSign;
#if UNITY_EDITOR
        public static event Action<CombatEnemyBrain,CombatBehaviorTree,string,CombatBreakpoint> EditorDecision;
        readonly Dictionary<string,(CombatBehaviorTree tree, string id)> subtreeSources = new();
        CombatBehaviorTree sourceTree;
#endif
        [System.Diagnostics.Conditional("UNITY_EDITOR")]
        void DecisionEvent(string id, CombatBreakpoint point)
        {
#if UNITY_EDITOR
            if (subtreeSources.TryGetValue(id, out var source))
                EditorDecision?.Invoke(this,source.tree,source.id,point);
            else EditorDecision?.Invoke(this,sourceTree,id,point);
#endif
        }
        float Sample() => Math.Min(.99999994f, (float)random.NextDouble());
        double Delay(CombatEnemyCondition c) => c.seconds + (c.deviation > 0 ? (2 * Sample() - 1) * c.deviation : 0);
        void ExpandSubtrees()
        {
            // Validation has already checked cycles, compatible keys and the expanded size.
            var pending = new Queue<CombatBehaviorNode>(nodes.Values);
            while (pending.Count > 0)
            {
                var parent = pending.Dequeue();
                if (parent.kind != N.RunSubtree) continue;
                string prefix = parent.id + "/";
                parent.children.Add(prefix + parent.subtree.rootId);
                foreach (var source in parent.subtree.nodes)
                {
                    var clone = source.Copy();
                    clone.id = prefix + source.id;
                    clone.children = source.children.ConvertAll(id => prefix + id);
                    nodes.Add(clone.id, clone);
#if UNITY_EDITOR
                    subtreeSources.Add(clone.id, (parent.subtree, source.id));
#endif
                    pending.Enqueue(clone);
                }
            }
        }

        void ResetDecisions()
        {
            gates.Clear(); shared.Clear(); cursors.Clear(); history.Clear();
            decision = decisionTick = 0;
            foreach (var node in nodes.Values)
                foreach (var c in node.conditions)
                {
                    gates[c] = new GateState();
                    if (!c.disabled && c.kind == K.Interval && c.initialCooldown) Cool(c, 0);
                }
        }

        double Ready(CombatEnemyCondition c) => !string.IsNullOrWhiteSpace(c.group) &&
            shared.TryGetValue(c.group, out var until) ? until : gates[c].ready;

        void Cool(CombatEnemyCondition c, double now)
        {
            var until = now + Delay(c);
            if (string.IsNullOrWhiteSpace(c.group)) gates[c].ready = until;
            else shared[c.group] = Math.Max(Ready(c), until);
        }

        public string AttachmentState(string id, int index)
        {
            if (!nodes.TryGetValue(id, out var n) || index < 0 || index >= n.conditions.Count) return "";
            var c = n.conditions[index];
            var g = gates[c];
            if (c.disabled) return "已禁用";
            if (c.kind == K.Interval) return Ready(c) > Elapsed ? "冷却 " + (Ready(c) - Elapsed).ToString("0.00") + "s" : "就绪";
            if (c.IsService) return g.nextService >= 0 && memory.ContainsKey(id) ? "下次 " + Math.Max(0, g.nextService - Elapsed).ToString("0.0") + "s" : "";
            if (c.kind == K.Once) return g.used ? "已执行" : "";
            if (!g.passed.HasValue) return "";
            string suffix = c.kind == K.Probability ? g.sample.ToString("0.000") :
                c.kind == K.Distance ? g.sample.ToString("0.00") + "m" : "";
            return (g.passed.Value ? "通过 " : "未通过 ") + suffix;
        }

        bool Gate(CombatBehaviorNode n, CombatEnemyCondition c, out string reason)
        {
            reason = "";
            var g = gates[c];
            bool pass;
            switch (c.kind)
            {
                case K.Interval:
                    pass = Elapsed + 1e-7 >= Ready(c); reason = "间隔冷却中"; break;
                case K.Once:
                    if (c.onceReset == CombatOnceReset.Phase && Blackboard.TryGet(c.key, out float phase) && phase != g.phase)
                    { g.phase = phase; g.used = false; }
                    pass = !g.used; reason = "本轮已执行"; break;
                case K.Probability:
                    bool retry = c.probabilityMode == CombatProbabilityMode.Periodic ||
                        (c.probabilityMode == CombatProbabilityMode.Decision ? g.decision != decision : g.tick != decisionTick);
                    if (g.tick < 0 || retry && Elapsed + 1e-7 >= g.nextSample && g.tick != decisionTick)
                    {
                        g.sample = Sample(); g.tick = decisionTick; g.decision = decision;
                        g.nextSample = Elapsed + (c.probabilityMode == CombatProbabilityMode.Periodic || g.sample >= c.probability ? c.retrySeconds : 0);
                    }
                    pass = g.sample < c.probability; reason = "概率判定未通过"; break;
                default:
                    if (!c.IsPredicate) return true;
                    pass = EvaluateCondition(c, out reason);
                    break;
            }
            if (g.passed.HasValue && g.passed.Value != pass) DecisionEvent(n.id, CombatBreakpoint.ConditionChange);
            g.passed = pass;
            return pass;
        }

        bool CanEnter(CombatBehaviorNode n, out string reason)
        {
            reason = "节点已禁用";
            if (n.disabled) return false;
            // Roll only after deterministic eligibility checks.
            foreach (var c in n.conditions)
                if (!c.disabled && c.kind != K.Probability && !Gate(n, c, out reason)) return false;
            foreach (var c in n.conditions)
                if (!c.disabled && c.kind == K.Probability && !Gate(n, c, out reason)) return false;
            return true;
        }

        void AbortBranch(string id)
        {
            if (!memory.TryGetValue(id, out var m)) return;
            var n = nodes[id];
            if (m.admitted)
            {
                foreach (var c in n.conditions)
                    if (!c.disabled && c.kind == K.Interval && c.cooldownStart == CombatCooldownStart.Exit) Cool(c, Elapsed);
                if (n.OwnsMovement && visited.Contains(id)) following = null;
                visited.Add(id);
                SetState(id, S.Inactive, "分支已中断");
            }
            memory.Remove(id);
            foreach (string child in n.children) AbortBranch(child);
        }

        S EvaluateDecorated(CombatBehaviorNode n, NodeMemory m)
        {
            string id = n.id;
            if (!m.admitted)
            {
                if (!CanEnter(n, out var reason))
                {
                    memory.Remove(id);
                    DecisionEvent(id, CombatBreakpoint.Failure);
                    return FailNode(id, reason);
                }
                m.entered = Elapsed;
                foreach (string child in n.children)
                    foreach (var c in nodes[child].conditions)
                        if (c.kind == K.Once && c.onceReset == CombatOnceReset.Parent) gates[c].used = false;
            }
            else foreach (var c in n.conditions)
            {
                if (c.disabled) continue;
                bool timeout = c.kind == K.TimeLimit && Elapsed - m.entered >= c.seconds;
                bool watch = c.IsPredicate && (c.observer == CombatObserverAbort.Self || c.observer == CombatObserverAbort.Both);
                if (!timeout && (!watch || Gate(n, c, out _))) continue;
                if (!timeout && self.Current != null)
                {
                    if (c.abortPolicy == CombatAbortPolicy.WaitForEnd) continue;
                    if (c.abortPolicy == CombatAbortPolicy.KeepAction) protectedAction = self.Current.Serial;
                }
                AbortBranch(id);
                DecisionEvent(id, CombatBreakpoint.Failure);
                return FailNode(id, timeout ? "超过执行时限" : "观察条件失效");
            }
            TickServices(n, m);
            S status = Execute(n, m);
            if (disposed || generation != tickGeneration) return S.Failure;
            if (!m.admitted && status != S.Failure && m.started)
            {
                m.admitted = true;
                DecisionEvent(id, CombatBreakpoint.Enter);
                foreach (var c in n.conditions)
                    if (!c.disabled && c.kind == K.Interval && c.cooldownStart == CombatCooldownStart.Enter) Cool(c, Elapsed);
            }
            if (status == S.Running) return status;
            m.iterations++;
            for (int i = n.conditions.Count - 1; i >= 0; i--)
            {
                var c = n.conditions[i];
                if (c.disabled) continue;
                if (c.kind == K.ForceSuccess) status = S.Success;
                if (c.kind == K.ForceFailure) status = S.Failure;
                if (c.kind == K.Inverter) status = status == S.Success ? S.Failure : S.Success;
                if (status == S.Success && (c.kind == K.Loop && (c.count == 0 || m.iterations < c.count) ||
                    c.kind == K.RepeatUntil && !Until(c)))
                {
                    foreach (string child in n.children) ResetBranchMemory(child);
                    memory[id] = new NodeMemory { iterations = m.iterations, entered = m.entered, admitted = true, services = m.services };
                    return SetState(id, S.Running, "循环 · 已完成 " + m.iterations + " 次");
                }
            }
            foreach (var c in n.conditions)
            {
                if (c.disabled) continue;
                if (c.kind == K.Once && status == S.Success) gates[c].used = true;
                if (c.kind == K.Interval && (c.cooldownStart == CombatCooldownStart.Exit && m.admitted ||
                    c.cooldownStart == CombatCooldownStart.Success && status == S.Success)) Cool(c, Elapsed);
            }
            m.admitted = false;
            DecisionEvent(id, status == S.Success ? CombatBreakpoint.Success : CombatBreakpoint.Failure);
            if (status == S.Failure) ResetBranchMemory(id);
            if (states[id].Status != status) SetState(id, status, "修饰节点改变执行结果");
            return status;
        }

        bool Until(CombatEnemyCondition c)
        {
            var condition = c.Copy(); condition.kind = c.untilKind;
            return EvaluateCondition(condition, out _);
        }

        S Priority(CombatBehaviorNode n, NodeMemory m)
        {
            if (n.children.Count == 0) return SetState(n.id, S.Running, "尚未配置行为分支");
            for (int i = 0; i < n.children.Count; i++)
            {
                string child = n.children[i];
                long previousProtection = protectedAction;
                if (i < m.active)
                {
                    var higher = nodes[child];
                    var observer = higher.conditions.Find(c => !c.disabled && c.IsPredicate &&
                        (c.observer == CombatObserverAbort.LowerPriority || c.observer == CombatObserverAbort.Both));
                    if (observer == null || observer.abortPolicy == CombatAbortPolicy.WaitForEnd && self.Current != null ||
                        !CanEnter(higher, out _)) continue;
                    if (observer.abortPolicy == CombatAbortPolicy.KeepAction && self.Current != null)
                        protectedAction = self.Current.Serial;
                }
                var result = Evaluate(child);
                if (result == S.Failure) { protectedAction = previousProtection; continue; }
                if (m.active >= 0 && i < m.active) AbortBranch(n.children[m.active]);
                m.active = i;
                return SetState(n.id, result, "选择「" + nodes[child].displayName + "」：" + states[child].Reason);
            }
            return FailNode(n.id, "所有可选分支均未满足");
        }

        S Sequence(CombatBehaviorNode n, NodeMemory m)
        {
            if (n.kind == N.RandomSequence && m.order == null)
            {
                m.order = Enumerable.Range(0, n.children.Count).ToList();
                for (int i = m.order.Count - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (m.order[i], m.order[j]) = (m.order[j], m.order[i]);
                }
            }
            string Child(int i) => n.children[m.order == null ? i : m.order[i]];
            for (int i = 0; i < m.childIndex; i++) KeepCompletedState(Child(i));
            while (m.childIndex < n.children.Count)
            {
                string child = Child(m.childIndex);
                var result = Evaluate(child);
                if (result != S.Success) return SetState(n.id, result, "执行「" + nodes[child].displayName + "」：" + states[child].Reason);
                m.childIndex++;
            }
            return SetState(n.id, S.Success, "顺序分支全部完成");
        }

        S Choose(CombatBehaviorNode n, NodeMemory m)
        {
            if (m.order == null)
            {
                m.order = new List<int>();
                int count = n.children.Count;
                cursors.TryGetValue(n.id, out int cursor);
                float roll = Sample();
                for (int k = 0; k < count; k++)
                {
                    int i = n.kind == N.RoundRobin ? (cursor + k) % count : k;
                    var child = nodes[n.children[i]];
                    if (n.kind == N.ProbabilitySelector)
                    {
                        roll -= child.chance;
                        if (roll >= 0) continue;
                        m.order.Add(i);
                        break;
                    }
                    if (n.kind == N.WeightedSelector && child.weight <= 0) continue;
                    if (CanEnter(child, out var reason)) m.order.Add(i);
                    else SetState(child.id, S.Failure, reason);
                }
                if (n.kind == N.WeightedSelector && history.TryGetValue(n.id, out var recent))
                {
                    var fresh = m.order.Where(i => !recent.Contains(i)).ToList();
                    if (fresh.Count > 0) m.order = fresh;
                }
            }
            while (m.active >= 0 || m.order.Count > 0)
            {
                if (m.active < 0)
                {
                    int slot = 0;
                    if (n.kind == N.RandomSelector) slot = random.Next(m.order.Count);
                    if (n.kind == N.WeightedSelector)
                    {
                        double roll = random.NextDouble() * m.order.Sum(i => (double)nodes[n.children[i]].weight);
                        while (slot + 1 < m.order.Count && (roll -= nodes[n.children[m.order[slot]]].weight) >= 0) slot++;
                    }
                    m.active = m.order[slot]; m.order.RemoveAt(slot);
                }
                string id = n.children[m.active];
                var result = Evaluate(id);
                if (result == S.Success)
                {
                    if (n.kind == N.RoundRobin) cursors[n.id] = (m.active + 1) % n.children.Count;
                    if (n.kind == N.WeightedSelector && n.avoidRecent > 0)
                    {
                        if (!history.TryGetValue(n.id, out var recent)) history[n.id] = recent = new Queue<int>();
                        recent.Enqueue(m.active);
                        while (recent.Count > n.avoidRecent) recent.Dequeue();
                    }
                }
                if (result != S.Failure || !n.retryOther)
                    return SetState(n.id, result, "选择「" + nodes[id].displayName + "」：" + states[id].Reason);
                m.active = -1;
            }
            return FailNode(n.id, "本轮没有可执行的分支");
        }

        S Parallel(CombatBehaviorNode n, NodeMemory m)
        {
            m.results ??= new Dictionary<int, S>();
            double budget = remainingWaitTime, remaining = budget;
            int count = n.children.Count, success = 0, failure = 0;
            for (int i = 0; i < count; i++)
            {
                if (!m.results.TryGetValue(i, out var result))
                {
                    remainingWaitTime = budget;
                    result = Evaluate(n.children[i]);
                    remaining = Math.Min(remaining, remainingWaitTime);
                    if (result == S.Success || result == S.Failure) m.results[i] = result;
                }
                else KeepCompletedState(n.children[i]);
                if (result == S.Success) success++;
                if (result == S.Failure) failure++;
                if (n.kind == N.SimpleParallel && i == 0 && result != S.Running && !n.waitForBackground) break;
            }
            remainingWaitTime = remaining;
            int Need(CombatParallelPolicy policy, int threshold) =>
                policy == CombatParallelPolicy.All ? count : policy == CombatParallelPolicy.Any ? 1 : threshold;
            S status = S.Running;
            if (n.kind == N.SimpleParallel)
            {
                if (m.results.TryGetValue(0, out var main) && (!n.waitForBackground || m.results.ContainsKey(1))) status = main;
            }
            else if (failure >= Need(n.failurePolicy, n.failureCount)) status = S.Failure;
            else if (success >= Need(n.successPolicy, n.successCount)) status = S.Success;
            else if (m.results.Count == count) status = S.Failure;
            if (status != S.Running)
                for (int i = 0; i < count; i++)
                    if (!m.results.ContainsKey(i)) AbortBranch(n.children[i]);
            return SetState(n.id, status, "并行完成 " + m.results.Count + "/" + count);
        }

        void TickServices(CombatBehaviorNode n, NodeMemory m)
        {
            foreach (var c in n.conditions)
            {
                if (c.disabled || !c.IsService) continue;
                var g = gates[c];
                m.services ??= new Dictionary<CombatEnemyCondition, double>();
                if (!m.services.ContainsKey(c))
                {
                    m.services.Add(c, Elapsed);
                    if (g.nextService < 0 || c.restartTimer) g.nextService = c.immediate ? Elapsed : Elapsed + Delay(c);
                }
                if (c.kind == K.MaintainFacing) keepFacing = true;
                if (Elapsed < g.nextService) continue;
                g.nextService = Elapsed + Delay(c);
                switch (c.kind)
                {
                    case K.UpdateTarget: ChooseTarget(c.target); break;
                    case K.UpdateDistance:
                        if (TryOffset(null, out var delta)) Blackboard.Set(c.key, delta.magnitude);
                        break;
                    case K.UpdateAngle:
                        if (TryOffset(null, out var offset)) Blackboard.Set(c.key, Vector3.Angle(selfRotation() * Vector3.forward, offset));
                        break;
                    case K.UpdateAttribute:
                        if ((c.subject == CombatConditionSubject.Self ? self : target).Effects.TryGetAttribute(c.attributeId, out float value))
                            Blackboard.Set(c.key, value);
                        break;
                    case K.UpdatePhase:
                        Blackboard.Set(c.key, self.Effects.GetBase(CombatAttributeKeys.Health) <= self.InitialHealth * c.value ? 2 : 1);
                        break;
                    case K.UpdateBlackboard: Blackboard.Set(c.key, c.value); break;
                }
            }
        }

        bool ChooseTarget(CombatFollowTarget mode)
        {
            var selected = SelectFollowTarget == null ? target : SelectFollowTarget(mode);
            if (selected == null) return false;
            target = selected;
            return true;
        }

        S ExtraTask(CombatBehaviorNode n, NodeMemory m)
        {
            string id = n.id;
            switch (n.kind)
            {
                case N.SelectTarget:
                    return ChooseTarget(n.followTarget) ? SetState(id, S.Success, "目标已更新") : FailNode(id, "没有有效目标");
                case N.RemoveBuff:
                    self.Effects.RemoveEffects(n.effectId);
                    return SetState(id, S.Success, "已移除 Buff");
                case N.ModifyBlackboard:
                    if (!Blackboard.TryGet(n.blackboardKey, out float current)) return FailNode(id, "黑板变量不存在");
                    float change = n.blackboardValue;
                    float value = n.operation switch
                    {
                        CombatBlackboardOperation.Add => current + change,
                        CombatBlackboardOperation.Subtract => current - change,
                        CombatBlackboardOperation.Multiply => current * change,
                        _ => current / change
                    };
                    return Blackboard.Set(n.blackboardKey, value) ? SetState(id, S.Success, "黑板已更新") : FailNode(id, "运算结果无效");
            }
            evaluatedFollow = true;
            if (n.kind == N.StopMovement)
            {
                following = null;
                return SetState(id, S.Success, "已停止移动");
            }
            if (self.Current != null) return SetState(id, S.Running, "等待动作结束");
            if (!TryOffset(null, out var offset)) return FailNode(id, "无法取得目标位置");
            movementKind = n.kind;
            float distance = offset.magnitude;
            if (n.kind == N.FaceTarget)
                return SetState(id, distance < .001f || Vector3.Angle(selfRotation() * Vector3.forward, offset) <= 2 ? S.Success : S.Running, "转向目标");
            if (n.kind == N.Strafe)
            {
                strafeSign = n.strafeLeft ? -1 : 1;
                if (Elapsed - m.entered >= n.waitSeconds) return SetState(id, S.Success, "横移完成");
            }
            else
            {
                if (n.followTimeout > 0 && Elapsed - m.entered >= n.followTimeout) return FailNode(id, "移动超时");
                if (distance >= n.stopDistance && (n.kind == N.MoveAway || distance <= n.maxDistance))
                    return SetState(id, S.Success, "已在目标距离");
                if (distance < n.stopDistance) movementKind = N.MoveAway;
            }
            following = (movementKind == N.MaintainDistance ? n.maxDistance : n.stopDistance, n.fallbackSpeed);
            return SetState(id, S.Running, "移动中");
        }
    }
}
