using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public enum CombatRuntimeDiagnosticSeverity { Information, Warning, Error }

    /// <summary>A bounded, structured execution record. Reading it never dispatches gameplay callbacks.</summary>
    public readonly struct CombatRuntimeDiagnostic
    {
        public long Sequence { get; }
        public long Order { get; }
        public double Time { get; }
        public CombatRuntimeDiagnosticSeverity Severity { get; }
        public CombatTraceKind Kind { get; }
        public CombatRuntimeTopic Topic { get; }
        public CombatRuntimeDiagnosticCategory Category { get; }
        public string ActionId { get; }
        public string TransitionId { get; }
        public long RequestId { get; }
        public long Serial { get; }
        public long InputSequence { get; }
        public string Message { get; }
        internal CombatRuntimeDiagnostic(long sequence, double time, CombatRuntimeDiagnosticSeverity severity,
            CombatTraceKind kind, string actionId, string transitionId, long requestId, long serial, string message, CombatRuntimeTopic topic = CombatRuntimeTopic.Attack,
            CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None, long inputSequence = 0)
        {
            Sequence = sequence; Order = CombatRuntimeRecordOrder.Next(); Time = time; Severity = severity; Kind = kind;
            ActionId = actionId ?? ""; TransitionId = transitionId ?? "";
            Topic = topic;
            Category = category;
            RequestId = requestId; Serial = serial; Message = message ?? "";
            InputSequence = inputSequence;
        }
    }

    internal readonly struct CombatInputMatchDiagnostic
    {
        internal CombatInputHistory.Record Record { get; }
        internal string Code { get; }
        internal string Reason { get; }
        internal int Progress { get; }
        internal bool Relevant => !string.IsNullOrEmpty(Code);
        internal CombatInputMatchDiagnostic(CombatInputHistory.Record record, string code, string reason, int progress)
        { Record = record; Code = code; Reason = reason; Progress = progress; }
    }

    public sealed partial class CombatActionRunner
    {
        const int MaximumDiagnostics = 300;
        const int MaximumDiagnosticRules = 512;
        readonly Queue<CombatRuntimeDiagnostic> diagnostics = new Queue<CombatRuntimeDiagnostic>();
        readonly Dictionary<string, string> diagnosticRuleReasons = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly Queue<string> diagnosticRuleOrder = new Queue<string>();
        readonly Dictionary<long, string> diagnosticRequests = new Dictionary<long, string>();
        readonly Dictionary<long, long> diagnosticRequestInputs = new Dictionary<long, long>();
        readonly Queue<long> diagnosticRequestOrder = new Queue<long>();
        long diagnosticSequence;
        public bool DetailedDiagnosticsEnabled { get; set; }
        public CombatRuntimeDiagnosticCategory EnabledDiagnosticCategories { get; set; }
        public IEnumerable<CombatRuntimeDiagnostic> Diagnostics => diagnostics;
        public long DiagnosticSequence => diagnosticSequence;

        void RecordDiagnostic(CombatTraceKind kind, string actionId, string ruleId, long requestId, long instanceSerial,
            string message, string attemptKey = null, CombatRuntimeTopic topic = CombatRuntimeTopic.Attack,
            CombatRuntimeDiagnosticSeverity? severityOverride = null, CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None,
            long inputSequence = 0)
        {
            if (admissionProbe > 0) return;
            if (kind == CombatTraceKind.Candidate || kind == CombatTraceKind.Requested ||
                kind == CombatTraceKind.ConditionFailed || kind == CombatTraceKind.Rejected)
            {
                if (attemptKey == null && requestId > 0) diagnosticRequests.TryGetValue(requestId, out attemptKey);
                // Only input arbitration supplies this context. External and reentrant requests
                // retain every record; gameplay Trace, callbacks and retries are never suppressed.
                if (attemptKey != null && !RememberDiagnosticReason("attempt|" + attemptKey + "|" + kind, message)) return;
            }
            var severity = severityOverride ?? (kind == CombatTraceKind.ConditionFailed || kind == CombatTraceKind.Rejected || kind == CombatTraceKind.RuleSkipped
                ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information);
            if (inputSequence == 0 && requestId > 0) diagnosticRequestInputs.TryGetValue(requestId, out inputSequence);
            diagnostics.Enqueue(new CombatRuntimeDiagnostic(++diagnosticSequence, InputTime, severity,
                kind, actionId, ruleId, requestId, instanceSerial, message, topic,
                category == CombatRuntimeDiagnosticCategory.None ? InferDiagnosticCategory(kind, actionId, topic) : category, inputSequence));
            while (diagnostics.Count > MaximumDiagnostics) diagnostics.Dequeue();
        }

        bool RememberDiagnosticReason(string key, string reason)
        {
            if (diagnosticRuleReasons.TryGetValue(key, out var previous) && previous == reason) return false;
            if (!diagnosticRuleReasons.ContainsKey(key))
            {
                diagnosticRuleOrder.Enqueue(key);
                while (diagnosticRuleOrder.Count > MaximumDiagnosticRules) diagnosticRuleReasons.Remove(diagnosticRuleOrder.Dequeue());
            }
            diagnosticRuleReasons[key] = reason;
            return true;
        }

        string DiagnosticAttemptKey(ActionTransition edge, CombatInputHistory.Record record,
            CombatActionInstance source, CombatInterruptWindow interrupt = null)
            => (source?.Serial ?? 0) + "|" + ActiveModuleId + "|" + (interrupt?.id ?? edge.id) + "|" +
                edge.id + "|" + edge.targetId + "|" + (record?.sequence ?? 0);

        void RememberDiagnosticRequest(long requestId, ActionTransition edge, CombatInputHistory.Record record,
            CombatInterruptWindow interrupt)
        {
            diagnosticRequests[requestId] = DiagnosticAttemptKey(edge, record, Current, interrupt);
            diagnosticRequestInputs[requestId] = record?.sequence ?? 0;
            diagnosticRequestOrder.Enqueue(requestId);
            while (diagnosticRequestOrder.Count > MaximumDiagnosticRules)
            {
                long expired = diagnosticRequestOrder.Dequeue();
                diagnosticRequests.Remove(expired); diagnosticRequestInputs.Remove(expired);
            }
        }

        void RecordRuleSkipped(ActionTransition edge, CombatActionInstance instance, long inputSequence,
            string code, string reason, string ruleId = null)
        {
            if (!DetailedDiagnosticsEnabled || edge == null || admissionProbe > 0) return;
            ruleId = ruleId ?? edge.id;
            string key = "skip|" + (instance?.Serial ?? 0) + "|" + ruleId + "|" + edge.id + "|" + inputSequence;
            if (!RememberDiagnosticReason(key, code)) return;
            string ruleName = string.IsNullOrWhiteSpace(edge.displayName) ? "动作入口" : edge.displayName;
            string actionName = definitions.TryGetValue(edge.targetId ?? "", out var target) ? target.displayName : edge.targetId;
            RecordDiagnostic(CombatTraceKind.RuleSkipped, edge.targetId, ruleId, 0, instance?.Serial ?? 0,
                "规则「" + ruleName + "」→「" + actionName + "」未执行：" + reason +
                (inputSequence > 0 ? "（输入 #" + inputSequence + "）" : ""), inputSequence: inputSequence);
        }

        void RecordResponseLock(CombatActionInstance instance)
        {
            if (!DetailedDiagnosticsEnabled || ResponseLockRemaining <= 0 || admissionProbe > 0) return;
            if (instance != null)
                foreach (var edge in instance.Definition.transitions) RecordResponseLockedRule(instance, edge);
            var entries = GetActiveEntries();
            foreach (var edge in entries.Explicit) RecordResponseLockedRule(instance, edge);
            if (entries.Implicit != null) RecordResponseLockedRule(instance, entries.Implicit);
            if (TryRememberedCombo(out var group, out var next) && IsActionAvailable(next.id, ActiveModuleId) &&
                (instance == null || instance.Definition.comboGroupId != group.id))
                RecordResponseLockedRule(instance, ComboResumeEdge(group, next, new UnityEngine.Vector2(0, next.duration)));
        }

        void RecordResponseLockedRule(CombatActionInstance instance, ActionTransition edge)
        {
            // The lock bypasses arbitration. Observe matching input only: do not request actions,
            // consume input or evaluate authored/registered admission predicates a second time.
            if (!Inputs.Match(edge, InputTime, instance?.StartedAt ?? InputTime, out var record)) return;
            RecordRuleSkipped(edge, instance, record?.sequence ?? 0, "response-lock",
                "受击硬直中，暂时无法主动执行动作；剩余 " + ResponseLockRemaining.ToString("F3") + " 秒");
        }

        bool MatchInput(ActionTransition edge, double actionStart, CombatActionInstance instance,
            out CombatInputHistory.Record record, string ruleId = null)
        {
            if (!DetailedDiagnosticsEnabled) return Inputs.Match(edge, InputTime, actionStart, out record);
            bool matched = Inputs.Match(edge, InputTime, actionStart, out record, out var diagnostic);
            if (!matched && diagnostic.Relevant)
                RecordRuleSkipped(edge, instance, diagnostic.Record?.sequence ?? 0, diagnostic.Code, diagnostic.Reason, ruleId);
            return matched;
        }

        void RecordClosedWindow(ActionTransition edge, CombatActionInstance instance)
        {
            if (!DetailedDiagnosticsEnabled || !Inputs.Match(edge, InputTime, instance.StartedAt, out var record)) return;
            bool early = instance.Time < edge.start;
            RecordRuleSkipped(edge, instance, record?.sequence ?? 0, early ? "window-not-open" : "window-ended",
                "派生窗口" + (early ? "尚未开放" : "已经结束") + "；动作时间 " + instance.Time.ToString("F3") +
                " 秒，允许区间 " + edge.start.ToString("F3") + "～" + edge.end.ToString("F3") + " 秒");
        }

        void RecordBlockedEntrances(CombatActionInstance instance, EntryBindings entries)
        {
            if (!DetailedDiagnosticsEnabled) return;
            foreach (var edge in entries.Explicit) RecordBlockedEntrance(instance, edge);
            if (entries.Implicit != null) RecordBlockedEntrance(instance, entries.Implicit);
        }

        void RecordBlockedEntrance(CombatActionInstance instance, ActionTransition edge)
        {
            // Only explain a matching input. This observation never requests an action or evaluates predicates.
            if (!Inputs.Match(edge, InputTime, instance.StartedAt, out var record)) return;
            bool permitted = false;
            foreach (var window in instance.Definition.interruptWindows)
            {
                if (!window.actionIds.Contains(edge.targetId)) continue;
                permitted = true;
                if (InterruptActive(instance, window)) return;
                if (window.preInput?.enabled == true && waitingInputs.ContainsKey(WaitingKey(edge, window))) return;
            }
            // A regular derivative owns the same target/input and will supply its own window explanation.
            foreach (var transition in instance.Definition.transitions)
                if (transition.targetId == edge.targetId && Inputs.Match(transition, InputTime, instance.StartedAt, out _)) return;
            RecordRuleSkipped(edge, instance, record?.sequence ?? 0,
                permitted ? "interrupt-window-closed" : "interrupt-not-allowed",
                permitted ? "当前动作的打断窗口尚未开放或已经结束" : "当前动作没有允许此目标动作打断的窗口");
        }

        static string DiagnosticDirectionName(CombatInputDirection direction)
        {
            switch (direction)
            {
                case CombatInputDirection.Any: return "任意";
                case CombatInputDirection.Forward: return "前";
                case CombatInputDirection.ForwardRight: return "右前";
                case CombatInputDirection.Right: return "右";
                case CombatInputDirection.BackwardRight: return "右后";
                case CombatInputDirection.Backward: return "后";
                case CombatInputDirection.BackwardLeft: return "左后";
                case CombatInputDirection.Left: return "左";
                case CombatInputDirection.ForwardLeft: return "左前";
                default: return "无方向";
            }
        }

        string DiagnosticActionName(string id)
            => definitions.TryGetValue(id ?? "", out var action) ? action.displayName + "（" + id + "）" : id;

        static string DiagnosticInputLabel(CombatInputHistory.Record record)
            => record == null ? "（自动规则）" : "（输入 #" + record.sequence + "）";

        static string DiagnosticSourceName(CombatActionRequestSource source)
        {
            switch (source)
            {
                case CombatActionRequestSource.Input: return "玩家输入";
                case CombatActionRequestSource.AI: return "敌人行为";
                case CombatActionRequestSource.Preview: return "编辑器试打";
                case CombatActionRequestSource.Ability: return "技能";
                case CombatActionRequestSource.Opportunity: return "动作机会";
                default: return "程序请求";
            }
        }
    }
}
