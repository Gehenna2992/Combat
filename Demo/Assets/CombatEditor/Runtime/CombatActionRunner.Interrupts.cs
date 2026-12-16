using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        readonly struct ActionCandidate
        {
            public readonly ActionTransition entry;
            public readonly CombatInterruptWindow interrupt;
            public readonly int order;
            public ActionCandidate(ActionTransition entry, CombatInterruptWindow interrupt, int order)
            { this.entry = entry; this.interrupt = interrupt; this.order = order; }
            public int Priority => interrupt == null ? entry.priority : interrupt.priority;
            public int EntryPriority => entry?.priority ?? int.MinValue;
            public bool Movement => entry == null;
        }
        readonly List<ActionCandidate> actionCandidates = new List<ActionCandidate>();
        static readonly Comparison<ActionCandidate> compareActionCandidates = CompareActionCandidates;
        static int CompareActionCandidates(ActionCandidate left, ActionCandidate right)
        {
            int result = right.Priority.CompareTo(left.Priority);
            if (result == 0) result = left.Movement.CompareTo(right.Movement);
            if (result == 0) result = (left.entry?.IsAutomatic == true).CompareTo(right.entry?.IsAutomatic == true);
            if (result == 0) result = (left.interrupt != null).CompareTo(right.interrupt != null);
            if (result == 0) result = right.EntryPriority.CompareTo(left.EntryPriority);
            return result == 0 ? left.order.CompareTo(right.order) : result;
        }
        void AddActionCandidate(ActionTransition entrance, CombatInterruptWindow window = null)
            => actionCandidates.Add(new ActionCandidate(entrance, window, actionCandidates.Count));

        public bool TryInterrupt(string actionId, out string reason, CombatActionRequestSource source = CombatActionRequestSource.Ability)
        {
            var result = Request(new CombatActionRequest
            {
                actionId = actionId, source = source, policy = CombatActionRequestPolicy.RespectInterruptWindows
            });
            reason = result.Reason;
            return result.Accepted;
        }

        // The actor can route this specific exit into its locomotion network.
        public bool TryInterruptMovement(out string reason)
        {
            reason = "当前动作未在允许移动打断的区间内";
            if (evaluatingConditions > 0)
            { conditionMutationAttempted = true; reason = "条件判断期间不能打断动作"; return false; }
            if (ResponseLockRemaining > 0)
            { reason = "受击硬直中，暂时无法主动移动打断动作"; return false; }
            var instance = Current;
            if (instance == null) { reason = "当前没有战斗动作"; return false; }
            var window = instance.Definition.interruptWindows
                .Where(item => item.allowMovement && InterruptActive(instance, item))
                .OrderByDescending(item => item.priority).FirstOrDefault();
            return window != null && InterruptMovement(instance, window, out reason);
        }

        static bool InterruptTimeActive(CombatActionInstance instance, CombatInterruptWindow window)
            => instance != null && window != null && instance.Time >= window.start && instance.Time <= window.end;

        static bool InterruptDefenseRequirementMet(CombatActionInstance instance, CombatInterruptWindow window)
            => window.defenseRequirement switch
            {
                CombatInterruptDefenseRequirement.None => true,
                CombatInterruptDefenseRequirement.Blocked => instance.BlockSucceeded,
                CombatInterruptDefenseRequirement.Parried => instance.ParrySucceeded,
                _ => false
            };

        static bool InterruptHitRequirementMet(CombatActionInstance instance, CombatInterruptWindow window)
            => window.hitRequirement switch
            {
                CombatInterruptHitRequirement.None => true,
                CombatInterruptHitRequirement.ConfirmedHit => instance.ConfirmedHit,
                CombatInterruptHitRequirement.Whiff => instance.HitWindowsSettled && !instance.HasAttackContact,
                CombatInterruptHitRequirement.Blocked => instance.HasAttackOutcome(HitOutcome.Blocked),
                CombatInterruptHitRequirement.Parried => instance.HasAttackOutcome(HitOutcome.Parried),
                CombatInterruptHitRequirement.Dodged => instance.HasAttackOutcome(HitOutcome.Dodged),
                CombatInterruptHitRequirement.PerfectDodged => instance.HasAttackOutcome(HitOutcome.PerfectDodged),
                CombatInterruptHitRequirement.GuardBroken => instance.HasAttackOutcome(HitOutcome.GuardBroken),
                _ => false
            };

        static bool InterruptActive(CombatActionInstance instance, CombatInterruptWindow window)
            => InterruptTimeActive(instance, window) && InterruptDefenseRequirementMet(instance, window) &&
                InterruptHitRequirementMet(instance, window);

        bool InterruptAllows(CombatActionInstance instance, CombatInterruptWindow window, string actionId, bool traversedInputWindow = false)
            => (InterruptTimeActive(instance, window) || traversedInputWindow && ticking &&
                PreInputExecutionOpen(instance, window.start, window.end)) &&
                InterruptDefenseRequirementMet(instance, window) && InterruptHitRequirementMet(instance, window) &&
                instance.Definition.interruptWindows.Contains(window) && window.actionIds.Contains(actionId);

        CombatInterruptWindow FindInterruptWindow(CombatActionInstance instance, string actionId)
            => instance?.Definition.interruptWindows.Where(item => InterruptAllows(instance, item, actionId))
                .OrderByDescending(item => item.priority).FirstOrDefault();

        bool InterruptMovement(CombatActionInstance instance, CombatInterruptWindow window, out string reason)
        {
            reason = "当前动作未在允许移动打断的区间内";
            if (Current != instance || !window.allowMovement || !InterruptActive(instance, window)) return false;
            long expected = mutationVersion;
            AddTrace(CombatTraceKind.Candidate, instance.Definition.id, window.id, 0, instance.Serial, "候选打断：普通移动");
            if (Current != instance || mutationVersion != expected)
            { reason = "打断回调已改变执行状态"; return false; }
            instance.InterruptedBlendSeconds = window.blendSeconds;
            instance.InterruptedByMovement = true;
            instance.MovementInterruptWindow = window;
            reason = "被普通移动打断";
            Finish(reason, false);
            return true;
        }

        bool TryActionCandidates(CombatActionInstance instance, ActionTransition comboEdge,
            CombatInputHistory.Record comboRecord, long comboCandidateVersion)
        {
            actionCandidates.Clear();
            if (instance.ModuleId == ActiveModuleId)
                foreach (var edge in instance.Definition.transitions) AddActionCandidate(edge);
            if (comboEdge != null) AddActionCandidate(comboEdge);
            var entries = GetActiveEntries();
            foreach (var window in instance.Definition.interruptWindows)
            {
                foreach (var binding in entries)
                    if (window.actionIds.Contains(binding.targetId)) AddActionCandidate(binding, window);
                if (InterruptActive(instance, window) && window.allowMovement && Inputs.Direction != CombatInputDirection.Neutral)
                    AddActionCandidate(null, window);
            }
            foreach (var candidate in actionCandidates)
                if (!candidate.Movement && candidate.entry != comboEdge)
                    CapturePreInput(instance, candidate.entry, candidate.interrupt);
            RecordBlockedEntrances(instance, entries);
            // One arbitration list: action inputs beat sustained movement on ties, and existing derivatives
            // retain their tie order. Entrance priority resolves simultaneous inputs inside one cancel window.
            actionCandidates.Sort(compareActionCandidates);
            foreach (var candidate in actionCandidates)
            {
                if (Current != instance) return true;
                if (candidate.Movement)
                {
                    if (Inputs.Direction != CombatInputDirection.Neutral && InterruptMovement(instance, candidate.interrupt, out _)) return true;
                    if (Current != instance) return true;
                    continue;
                }
                var edge = candidate.entry;
                if (edge == comboEdge && mutationVersion != comboCandidateVersion) return true;
                CombatInputHistory.Record record;
                WaitingInput pending = null;
                if (edge == comboEdge) record = comboRecord;
                else if (edge.IsAutomatic)
                {
                    if (candidate.interrupt != null)
                    {
                        if (!InterruptActive(instance, candidate.interrupt)) continue;
                    }
                    else if (!ReachedActionPoint(edge.start) ||
                        !(instance.attemptedAutomaticTransitions ??= new HashSet<string>()).Add(edge.id)) continue;
                    if (!MatchInput(edge, instance.StartedAt, instance, out record, candidate.interrupt?.id)) continue;
                }
                else if (!MatchPreInput(instance, edge, candidate.interrupt, out record, out pending)) continue;
                if (candidate.interrupt != null)
                {
                    bool defenseMet = InterruptDefenseRequirementMet(instance, candidate.interrupt);
                    if (!defenseMet || !InterruptHitRequirementMet(instance, candidate.interrupt))
                    {
                        if (DetailedDiagnosticsEnabled)
                            RecordRuleSkipped(edge, instance, record?.sequence ?? 0,
                                defenseMet ? "interrupt-hit-result-required" : "interrupt-defense-required",
                                defenseMet ? "本次动作尚未满足打断窗口的命中结果" : "本次动作尚未满足打断窗口的防守结果",
                                candidate.interrupt.id);
                        continue;
                    }
                }
                AddTrace(CombatTraceKind.Candidate, edge.targetId, candidate.interrupt?.id ?? edge.id, 0, instance.Serial,
                    (candidate.interrupt != null ? "候选打断：" : edge.IsAutomatic ? "自动跳转：" : "候选派生：") +
                    edge.displayName + DiagnosticInputLabel(record),
                    diagnosticAttempt: DiagnosticAttemptKey(edge, record, instance, candidate.interrupt), inputSequence: record?.sequence ?? 0);
                if (Current != instance) return true;
                if (edge == comboEdge && mutationVersion != comboCandidateVersion) return true;
                if (pending != null && (pending.generation != Inputs.Generation ||
                    !Inputs.BufferedInputValid(record, edge.minimumHold, InputTime))) continue;
                if (pending != null) pending.submitting = true;
                var result = RequestInternal(new CombatActionRequest
                {
                    actionId = edge.targetId, targetModuleId = edge.targetModuleId, source = CombatActionRequestSource.Input,
                    policy = candidate.interrupt == null ? CombatActionRequestPolicy.Replace : CombatActionRequestPolicy.RespectInterruptWindows,
                    priority = candidate.Priority, blendSeconds = candidate.interrupt?.blendSeconds ?? edge.blendSeconds,
                    blendCurve = edge.blendCurve, targetStart = edge.targetStart
                }, edge, candidate.interrupt, inputRecord: record, traversedInputWindow: pending != null);
                if (pending != null)
                {
                    pending.submitting = false;
                    if (result.Accepted) PreInputDiagnostic(pending, "执行：" + DiagnosticActionName(edge.targetId));
                    else if (Current != instance) PreInputDiagnostic(pending, "取消：" + result.Reason);
                }
                if (result.Accepted) { if (pending != null) Inputs.ConsumeBuffered(record); else Inputs.Consume(record); return true; }
                if (Current != instance) return true;
            }
            return false;
        }
    }
}
