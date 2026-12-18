using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public sealed class CombatStateRuleTrigger
    {
        public CombatStateRule Definition { get; }
        public CombatActionRunner Instigator { get; }
        public ICombatConditionSource Target { get; }
        public bool HasTarget { get; }
        internal CombatStateRuleTrigger(CombatStateRule definition, CombatActionRunner instigator,
            ICombatConditionSource target, bool hasTarget)
        { Definition = definition; Instigator = instigator; Target = target; HasTarget = hasTarget; }
    }

    public sealed partial class CombatEffectSystem
    {
        readonly struct StateRuleOrigin
        {
            internal readonly CombatActionRunner instigator;
            internal readonly ICombatConditionSource target;
            internal readonly bool hasTarget;
            internal StateRuleOrigin(CombatActionRunner instigator, ICombatConditionSource target, bool hasTarget)
            { this.instigator = instigator; this.target = target; this.hasTarget = hasTarget; }
        }

        sealed class StateRuleRuntime
        {
            internal CombatStateRule definition;
            internal bool matched;
            internal bool pending;
            internal bool awaitingFirstTick;
            internal double nextAllowedAt;
            internal StateRuleOrigin pendingOrigin;
            internal bool observedMatch, observedEdgeCaptured;
            internal StateRuleOrigin observedEdgeOrigin;
        }

        sealed class ReadyStateRule
        {
            internal StateRuleRuntime rule;
            internal StateRuleOrigin origin;
        }

        sealed class StateRuleBatch : IDisposable
        {
            CombatEffectSystem system;
            internal readonly StateRuleOrigin origin;
            internal StateRuleBatch(CombatEffectSystem system, StateRuleOrigin origin)
            { this.system = system; this.origin = origin; }
            public void Dispose()
            {
                var owner = system;
                if (owner == null) return;
                system = null;
                owner.stateRuleBatches.Remove(this);
                if (--owner.stateRuleBatchDepth == 0) owner.ReconcileStateRules();
            }
        }

        sealed class EmptyStateRuleBatch : IDisposable
        {
            internal static readonly EmptyStateRuleBatch Instance = new EmptyStateRuleBatch();
            public void Dispose() { }
        }

        readonly List<StateRuleRuntime> stateRules = new List<StateRuleRuntime>();
        readonly List<StateRuleBatch> stateRuleBatches = new List<StateRuleBatch>();
        int stateRuleBatchDepth;
        bool checkingStateRules;
        bool stateRulesDirty;
        int stateRuleGeneration;
        StateRuleOrigin executingStateRuleOrigin;
        internal CombatActionRunner ActionRunner { get; set; }
        StateRuleOrigin CurrentStateRuleOrigin => stateRuleBatches.Count > 0
            ? stateRuleBatches[stateRuleBatches.Count - 1].origin : executingStateRuleOrigin;
        /// <summary>Called after the local results. Each subscriber receives its own definition copy.</summary>
        public event Action<CombatStateRule> StateRuleTriggered;
        public event Action<CombatStateRuleTrigger> StateRuleTriggeredWithContext;

        void InitializeStateRules(CombatAbilityLibrary library)
        {
            if (!library || library.stateRules == null) return;
            foreach (var authored in library.stateRules)
            {
                if (!authored.enabled) continue;
                var rule = new StateRuleRuntime { definition = authored.Copy() };
                rule.matched = StateRuleMatches(rule.definition);
                rule.observedMatch = rule.matched;
                // Initial results wait for Tick, including when initialization writes attributes
                // or disposes a batch before the actor's target and listeners are ready.
                rule.pending = rule.matched && rule.definition.fireOnInitialMatch;
                rule.awaitingFirstTick = rule.pending;
                stateRules.Add(rule);
            }
        }

        /// <summary>Captures the current initialization baseline and resets pending edges and cooldowns.
        /// Explicit initial matches wait for the next Tick outside a batch.</summary>
        public void PrimeStateRules()
        {
            stateRuleGeneration++;
            stateRulesDirty = false;
            foreach (var rule in stateRules)
            {
                rule.matched = StateRuleMatches(rule.definition);
                rule.pending = rule.matched && rule.definition.fireOnInitialMatch;
                rule.awaitingFirstTick = rule.pending;
                rule.nextAllowedAt = Time;
                rule.pendingOrigin = default;
                rule.observedMatch = rule.matched;
                rule.observedEdgeCaptured = false;
                rule.observedEdgeOrigin = default;
            }
        }

        void ReleaseInitialStateRules()
        {
            if (stateRuleBatchDepth > 0) return;
            foreach (var rule in stateRules) rule.awaitingFirstTick = false;
        }

        /// <summary>Defers state rules until all changes in the batch are committed; Buff removals remain immediate.</summary>
        public IDisposable DeferStateRules(CombatActionRunner instigator = null)
        {
            var inherited = CurrentStateRuleOrigin;
            var origin = instigator == null ? inherited : new StateRuleOrigin(instigator,
                inherited.hasTarget ? inherited.target : instigator.Context.Target, true);
            return DeferStateRules(origin);
        }

        /// <summary>Provides the actual behavior target. An explicit null remains null instead of inheriting a target.</summary>
        public IDisposable DeferStateRules(CombatActionRunner instigator, ICombatConditionSource target)
            => DeferStateRules(new StateRuleOrigin(instigator ?? CurrentStateRuleOrigin.instigator, target, true));

        IDisposable DeferStateRules(StateRuleOrigin origin)
        {
            if (stateRules.Count == 0) return EmptyStateRuleBatch.Instance;
            stateRuleBatchDepth++;
            var batch = new StateRuleBatch(this, origin);
            stateRuleBatches.Add(batch);
            return batch;
        }

        StateRuleOrigin ResolveAppliedStateRuleOrigin(ICombatConditionSource source)
        {
            if (stateRuleBatches.Count > 0 || checkingStateRules) return CurrentStateRuleOrigin;
            var instigator = ResolveStateRuleInstigator(source);
            return new StateRuleOrigin(instigator, instigator?.Context.Target, instigator != null);
        }

        static CombatActionRunner ResolveStateRuleInstigator(ICombatConditionSource source)
        {
            if (source is UnityEngine.Object obj && !obj) return null;
            return (source as ICombatEffectTarget)?.Effects?.ActionRunner ?? (source as CombatEffectSystem)?.ActionRunner;
        }

        void ObserveStateRuleEdges()
        {
            foreach (var rule in stateRules)
            {
                bool matches = StateRuleMatches(rule.definition);
                if (!matches) { rule.observedEdgeCaptured = false; rule.observedEdgeOrigin = default; }
                else if (!rule.observedMatch)
                {
                    rule.observedEdgeCaptured = true;
                    rule.observedEdgeOrigin = CurrentStateRuleOrigin;
                }
                rule.observedMatch = matches;
            }
        }

        /// <summary>Changes the base attribute in this recipient; target selection belongs to the caller.</summary>
        public bool TryModifyAttribute(CombatAttributeChange change, out string reason)
        {
            if (change == null || !Enum.IsDefined(typeof(CombatEffectTarget), change.target))
            { reason = "属性修改结果或目标无效"; return false; }
            return TryModifyAttribute(change.attributeId, change.operation, change.magnitude, out reason);
        }

        public bool TryModifyAttribute(string attributeId, CombatAttributeOperation operation, float magnitude, out string reason)
        {
            reason = "";
            if (string.IsNullOrWhiteSpace(attributeId) || !attributes.TryGetValue(attributeId, out var definition))
            { reason = "修改属性不存在：" + (attributeId ?? "未指定"); return false; }
            if (!Enum.IsDefined(typeof(CombatAttributeOperation), operation) || !CombatValidation.Finite(magnitude))
            { reason = "属性修改方式或数值无效"; return false; }
            double previous = bases[attributeId], next;
            switch (operation)
            {
                case CombatAttributeOperation.Add: next = previous + magnitude; break;
                case CombatAttributeOperation.Multiply: next = previous * magnitude; break;
                default: next = magnitude; break;
            }
            float value = ClampBaseChange(next, definition);
            if (value != bases[attributeId])
            {
                bases[attributeId] = value; Version++;
                RecordAttribute(attributeId, (float)previous, value, "条件结果修改");
                ReconcileRemovals();
            }
            return true;
        }

        bool StateRuleMatches(CombatStateRule rule)
        {
            var context = new CombatConditionContext(this, null, GetBase(CombatAttributeKeys.Resource));
            return CombatConditions.Evaluate(rule.conditions, context, null, out _);
        }

        double NextStateRuleTime()
        {
            if (stateRuleBatchDepth > 0) return double.PositiveInfinity;
            double next = double.PositiveInfinity;
            foreach (var rule in stateRules)
                if (rule.pending && rule.matched && !rule.awaitingFirstTick)
                    next = Math.Min(next, Math.Max(Time, rule.nextAllowedAt));
            return next;
        }

        void ResetStateRuleEdges()
        {
            stateRuleGeneration++;
            stateRulesDirty = false;
            foreach (var rule in stateRules)
            {
                rule.matched = StateRuleMatches(rule.definition);
                rule.pending = false;
                rule.awaitingFirstTick = false;
                rule.pendingOrigin = default;
                rule.observedMatch = rule.matched;
                rule.observedEdgeCaptured = false;
                rule.observedEdgeOrigin = default;
            }
        }

        void ReconcileStateRules()
        {
            if (stateRules.Count == 0) return;
            // Capture provenance even inside a batch. Only the final committed state can fire,
            // while nested operations retain the source that actually crossed the threshold.
            ObserveStateRuleEdges();
            stateRulesDirty = true;
            if (checkingStateRules || stateRuleBatchDepth > 0) return;
            checkingStateRules = true;
            var fired = new HashSet<StateRuleRuntime>();
            int generation = stateRuleGeneration;
            try
            {
                while (stateRulesDirty)
                {
                    stateRulesDirty = false;
                    var ready = new List<ReadyStateRule>();
                    // Decide every rule before applying any result. Sibling conditions see the
                    // same state, and the next round observes all results from this round.
                    foreach (var rule in stateRules)
                    {
                        bool matches = StateRuleMatches(rule.definition);
                        if (!matches)
                        { rule.pending = false; rule.awaitingFirstTick = false; rule.pendingOrigin = default; }
                        else if (!rule.matched)
                        {
                            rule.pending = true;
                            rule.pendingOrigin = rule.observedEdgeCaptured ? rule.observedEdgeOrigin : CurrentStateRuleOrigin;
                        }
                        rule.matched = matches;
                        rule.observedMatch = matches;
                        rule.observedEdgeCaptured = false;
                        rule.observedEdgeOrigin = default;
                        if (!matches || !rule.pending || rule.awaitingFirstTick || !Due(rule.nextAllowedAt, Time)) continue;
                        rule.pending = false;
                        var origin = rule.pendingOrigin;
                        rule.pendingOrigin = default;
                        if (!fired.Add(rule))
                        {
                            if (RuntimeDiagnostics.Enabled) RuntimeDiagnostics.Record(Time, CombatRuntimeDiagnosticSeverity.Warning,
                                "状态规则「" + rule.definition.displayName + "」已阻止循环触发", "同一次状态变化内，每条规则最多执行一次。规则标识：" + rule.definition.id);
                            continue;
                        }
                        ready.Add(new ReadyStateRule { rule = rule, origin = origin });
                    }
                    foreach (var pending in ready)
                    {
                        if (generation != stateRuleGeneration) return;
                        var rule = pending.rule;
                        var previousOrigin = executingStateRuleOrigin;
                        executingStateRuleOrigin = pending.origin;
                        try
                        {
                            rule.nextAllowedAt = Time + rule.definition.cooldown;
                            bool successful = false;
                            foreach (var change in rule.definition.attributeChanges ?? new List<CombatAttributeChange>())
                            {
                                if (TryModifyAttribute(change, out string reason)) successful = true;
                                else RecordStateRuleFailure(rule, reason);
                            }
                            foreach (var application in rule.definition.applications)
                            {
                                if (application.buffOperation != CombatBuffCueResult.Apply)
                                {
                                    successful |= application.RemoveFrom(this);
                                    continue;
                                }
                                if (Apply(application.effectId, rule, application.durationOverride, this, application.stackCount, out string reason) > 0)
                                    successful = true;
                                else RecordStateRuleFailure(rule, reason);
                            }
                            RecordInformation("状态规则「" + rule.definition.displayName + "」触发",
                                "规则标识：" + rule.definition.id + "　冷却：" + rule.definition.cooldown.ToString("G6") + " 秒" +
                                "　属性/Buff 结果：" + (successful ? "已执行" : "无本地结果"));
                            foreach (var callback in StateRuleTriggered?.GetInvocationList() ?? new Delegate[0])
                            {
                                if (generation != stateRuleGeneration) return;
                                try { ((Action<CombatStateRule>)callback)(rule.definition.Copy()); }
                                catch (Exception error) { RecordStateRuleFailure(rule, "状态规则通知执行失败：" + error.GetType().Name); }
                            }
                            foreach (var callback in StateRuleTriggeredWithContext?.GetInvocationList() ?? new Delegate[0])
                            {
                                if (generation != stateRuleGeneration) return;
                                try { ((Action<CombatStateRuleTrigger>)callback)(new CombatStateRuleTrigger(rule.definition.Copy(),
                                    pending.origin.instigator, pending.origin.target, pending.origin.hasTarget)); }
                                catch (Exception error) { RecordStateRuleFailure(rule, "状态规则来源通知执行失败：" + error.GetType().Name); }
                            }
                        }
                        finally { executingStateRuleOrigin = previousOrigin; }
                    }
                    if (generation != stateRuleGeneration) return;
                }
            }
            finally { checkingStateRules = false; }
        }

        void RecordStateRuleFailure(StateRuleRuntime rule, string reason)
        {
            if (RuntimeDiagnostics.Enabled) RuntimeDiagnostics.Record(Time, CombatRuntimeDiagnosticSeverity.Warning,
                "状态规则「" + rule.definition.displayName + "」结果失败：" + reason, "规则标识：" + rule.definition.id);
        }
    }
}
