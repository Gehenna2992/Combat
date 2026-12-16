namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        int admissionProbe;

        // Uses the same admission rules as an AI request, without submitting a request, paying
        // costs, starting cooldowns or emitting execution callbacks/diagnostics.
        public bool CanRequestAction(string actionId, out string reason, string targetModuleId = null)
            => CanRequest(new CombatActionRequest { actionId = actionId, targetModuleId = targetModuleId,
                source = CombatActionRequestSource.AI, policy = CombatActionRequestPolicy.RespectInterruptWindows }, out reason);

        public bool CanRequest(CombatActionRequest source, out string reason)
        {
            reason = "";
            if (evaluatingConditions > 0 || admissionProbe > 0) { reason = "条件判断期间不能递归查询动作可用性"; return false; }
            if (source == null) { reason = "没有提供动作请求"; return false; }
            var request = source.Copy();
            string previousFailure = LastAbilityFailure;
            admissionProbe++;
            try
            {
                var current = Current;
                var interrupt = current == null || request.policy != CombatActionRequestPolicy.RespectInterruptWindows
                    ? null : FindInterruptWindow(current, request.actionId);
                if (interrupt != null) request.blendSeconds = interrupt.blendSeconds;
                string module = string.IsNullOrEmpty(request.targetModuleId) ? ActiveModuleId : request.targetModuleId;
                return ValidateRequest(request, null, interrupt, module, current, 0, CombatProbabilityRolls.Probe, out _, out reason);
            }
            finally { admissionProbe--; LastAbilityFailure = previousFailure; }
        }

        public bool CanReleaseControl(out string reason)
        {
            reason = "";
            if (evaluatingConditions > 0) { reason = "条件判断期间不能交接控制权"; return false; }
            if (ResponseLockRemaining > 0) { reason = "受击硬直中，暂时无法交接控制权"; return false; }
            if (Current == null) return true;
            foreach (var window in Current.Definition.interruptWindows)
                if (window.allowRoleSwitch && InterruptActive(Current, window)) return true;
            reason = "当前动作未在允许换人的打断区间内"; return false;
        }

        // Retired members retain status, resource and cooldown clocks, but do not process action input.
        public void TickBackground(float realDelta)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (ticking || advancingEffectClock || !CombatValidation.Finite(realDelta) || realDelta < 0) return;
            ticking = backgroundTicking = true;
            try
            {
                LastActionDelta = MotionSampleDelta = 0;
                Stop("后台队员停止动作");
                double previousInputTime = InputTime;
                InputTime += realDelta;
                AdvanceAbilityCooldownDiagnostics(previousInputTime);
                AdvanceResponses(realDelta);
                Effects.Tick(realDelta);
                freezeRemaining = UnityEngine.Mathf.Max(0, freezeRemaining - realDelta);
                Inputs.Advance(InputTime);
                AdvanceComboClock();
                AdvanceOpportunities();
                RefreshContext();
            }
            finally { ticking = backgroundTicking = false; }
        }
    }
}
