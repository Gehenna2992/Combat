using System;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatActionRequestState { Requested, Started, Rejected, Completed, Cancelled }
    public enum CombatActionRequestSource { System, Input, AI, Preview, Ability, Opportunity }
    public enum CombatActionRequestPolicy { Replace, IdleOnly, RespectPriority, RespectInterruptWindows }
    public enum CombatTraceKind { Input, Candidate, ConditionFailed, Requested, Rejected, Committed, Completed, Cancelled, ModuleChanged, Diagnostic, RuleSkipped }

    public sealed class CombatActionRequest
    {
        public string actionId;
        public string targetModuleId;
        public CombatActionRequestSource source;
        public CombatActionRequestPolicy policy;
        public int priority;
        public float blendSeconds = .12f;
        public AnimationCurve blendCurve;
        public float targetStart;
        internal CombatActionRequest Copy()
        {
            var result = (CombatActionRequest)MemberwiseClone();
            result.blendCurve = CombatBlend.Copy(blendCurve);
            return result;
        }
    }

    public readonly struct CombatActionRequestResult
    {
        public readonly long RequestId;
        public readonly long Serial;
        public readonly string ActionId;
        public readonly string ModuleId;
        public readonly CombatActionRequestSource Source;
        public readonly CombatActionRequestState State;
        public readonly string Reason;
        public bool Accepted => State == CombatActionRequestState.Started || State == CombatActionRequestState.Completed || State == CombatActionRequestState.Cancelled;
        internal CombatActionRequestResult(long requestId, long serial, string actionId, string moduleId,
            CombatActionRequestSource source, CombatActionRequestState state, string reason)
        {
            RequestId = requestId; Serial = serial; ActionId = actionId; ModuleId = moduleId;
            Source = source; State = state; Reason = reason ?? "";
        }
    }

    public readonly struct CombatExecutionTrace
    {
        public readonly double Time;
        public readonly CombatTraceKind Kind;
        public readonly string ActionId;
        public readonly string TransitionId;
        public readonly long RequestId;
        public readonly long Serial;
        public readonly string Reason;
        internal CombatExecutionTrace(double time, CombatTraceKind kind, string actionId, string transitionId,
            long requestId, long serial, string reason)
        {
            Time = time; Kind = kind; ActionId = actionId; TransitionId = transitionId;
            RequestId = requestId; Serial = serial; Reason = reason ?? "";
        }
    }
}
