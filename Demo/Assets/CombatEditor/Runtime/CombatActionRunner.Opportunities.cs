using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        sealed class LiveOpportunity
        {
            public long token;
            public CombatActionOpportunity definition;
            public ICombatConditionSource target;
            public double openedAt, expiresAt;
            public int remaining;
            public readonly HashSet<string> used = new HashSet<string>(StringComparer.Ordinal);
            public readonly Dictionary<CombatActionRunner, long> inputBaselines = new Dictionary<CombatActionRunner, long>();
        }
        readonly List<LiveOpportunity> actionOpportunities = new List<LiveOpportunity>();
        readonly HashSet<(long token, string choiceId, long inputSequence, string reason)> rejectedOpportunityInputs =
            new HashSet<(long, string, long, string)>();
        LiveOpportunity[] opportunitySnapshot;
        ActionTransition opportunityInputBinding;
        long nextOpportunity;
        bool executingOpportunity;
        CombatActionRunner opportunityAdmissionOwner;

        public IReadOnlyList<CombatOpportunitySnapshot> Opportunities => actionOpportunities
            .Where(OpportunityValid).Select(item => new CombatOpportunitySnapshot(item.token, item.definition,
                (float)Math.Max(0, item.expiresAt - InputTime), item.remaining, item.used)).ToList().AsReadOnly();

        static bool LivingTarget(ICombatConditionSource target)
            => target != null && TargetAvailable(target) &&
                target.TryGetAttribute(CombatAttributeKeys.Health, out var health) && health > 0 && CombatValidation.Finite(health);
        static bool TargetAvailable(ICombatConditionSource target)
            => !(target is UnityEngine.Object obj && !obj) &&
                !(target is CombatActionActor actor && (!actor.isActiveAndEnabled || !actor.IsDeployed || actor.health <= 0));
        bool OpportunityValid(LiveOpportunity item)
            => item.remaining > 0 && InputTime < item.expiresAt && Effects.GetBase(CombatAttributeKeys.Health) > 0 &&
                TargetAvailable(item.target) && !(Context.Self is CombatActionActor actor && !actor.isActiveAndEnabled) &&
                (!item.definition.requireLivingTarget || LivingTarget(item.target));

        public bool OpenOpportunity(CombatActionOpportunity definition, ICombatConditionSource target, out string reason)
        {
            reason = "";
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; reason = "条件判断期间不能开放动作机会"; return false; }
            var snapshot = definition?.Copy(); var errors = new List<string>();
            CombatOpportunityValidation.ValidateDefinition(snapshot, errors, "");
            if (errors.Count > 0) { reason = string.Join("；", errors); return false; }
            if (Effects.GetBase(CombatAttributeKeys.Health) <= 0) { reason = "角色生命耗尽"; return false; }
            if (!TargetAvailable(target)) { reason = "机会绑定目标已销毁、死亡或退场"; return false; }
            if (snapshot.requireLivingTarget && !LivingTarget(target)) { reason = "机会需要仍然存活的实际目标"; return false; }
            AdvanceOpportunities();
            if (actionOpportunities.Exists(item => item.definition.id == snapshot.id && ReferenceEquals(item.target, target)))
            { reason = "同一目标的动作机会仍然有效，保留原期限与次数"; return false; }
            if (actionOpportunities.Count >= 64) { reason = "同时有效的动作机会已达到上限"; return false; }
            var live = new LiveOpportunity { token = ++nextOpportunity, definition = snapshot, target = target,
                openedAt = InputTime, expiresAt = InputTime + snapshot.duration, remaining = snapshot.executions };
            live.inputBaselines[this] = Inputs.LastSequence;
            var actor = Context.Self as CombatActionActor;
            if (actor && actor.Team)
                foreach (var teammate in actor.Team.GetOpportunitySourcesSnapshot()) live.inputBaselines[teammate] = teammate.Inputs.LastSequence;
            actionOpportunities.Add(live);
            opportunitySnapshot = null;
            mutationVersion++;
            Log("开放动作机会：" + snapshot.displayName + "，有效 " + snapshot.duration.ToString("0.###") + " 秒，可执行 " + snapshot.executions + " 次");
            return true;
        }

        bool OpenResultOpportunity(CombatActionOpportunity definition, ICombatConditionSource target,
            CombatActionRunner instigator, out string reason)
        {
            if (definition?.recipient == CombatOpportunityRecipient.Instigator)
            {
                if (instigator == null) { reason = "本次状态变化没有可接收动作机会的行为来源"; return false; }
                return instigator.OpenOpportunity(definition, target, out reason);
            }
            return OpenOpportunity(definition, target, out reason);
        }

        void OnStateRuleTriggered(CombatStateRuleTrigger trigger)
        {
            var rule = trigger.Definition;
            var sourceTarget = ReferenceEquals(trigger.Instigator, this) ? (trigger.HasTarget ? trigger.Target : null) : Context.Self;
            foreach (var opportunity in rule.opportunities)
                if (!OpenResultOpportunity(opportunity, opportunity?.recipient == CombatOpportunityRecipient.Instigator ? sourceTarget : Context.Target,
                    trigger.Instigator, out var reason))
                    Log("状态规则「" + rule.displayName + "」未开放动作机会：" + reason);
        }

        // Start and diagnostic callbacks can change the live list while this frame is scanning it.
        LiveOpportunity[] GetOpportunitySnapshot() => opportunitySnapshot ??= actionOpportunities.ToArray();

        void RemoveOpportunity(LiveOpportunity item)
        {
            actionOpportunities.Remove(item);
            opportunitySnapshot = null;
            mutationVersion++;
        }

        LiveOpportunity FindOpportunity(long token)
        {
            foreach (var item in actionOpportunities)
                if (item.token == token) return item;
            return null;
        }

        void AdvanceOpportunities()
        {
            foreach (var item in GetOpportunitySnapshot())
            {
                if (OpportunityValid(item)) continue;
                RemoveOpportunity(item);
                Log("动作机会结束：" + item.definition.displayName + "，" + (item.remaining <= 0 ? "次数耗尽" :
                    InputTime >= item.expiresAt ? "选择超时" : "角色或绑定目标已失效"));
            }
        }

        public bool CancelOpportunity(long token, out string reason)
        {
            reason = "";
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; reason = "条件判断期间不能取消动作机会"; return false; }
            var item = FindOpportunity(token);
            if (item == null) { reason = "动作机会不存在或已经结束"; return false; }
            RemoveOpportunity(item);
            Log("取消动作机会：" + item.definition.displayName); return true;
        }

        bool ResolveOpportunityChoice(long token, string choiceId, out LiveOpportunity item,
            out CombatOpportunityChoice choice, out CombatActionRunner candidate, out CombatTeamController team, out string memberId, out string reason)
        {
            item = FindOpportunity(token);
            choice = null; candidate = null; team = null; memberId = ""; reason = "";
            if (item == null || !OpportunityValid(item)) { reason = "动作机会已结束或目标失效"; return false; }
            foreach (var configuredChoice in item.definition.choices)
            {
                if (configuredChoice.id != choiceId) continue;
                choice = configuredChoice;
                break;
            }
            if (choice == null || item.definition.eachChoiceOnce && item.used.Contains(choiceId))
            { reason = "候选不存在或已执行"; return false; }
            var actor = Context.Self as CombatActionActor; team = actor ? actor.Team : null;
            memberId = choice.memberId;
            if (string.IsNullOrEmpty(memberId)) { candidate = this; if (team) memberId = team.GetMemberId(actor); }
            else
            {
                if (!team) { reason = "此角色尚未接入队伍，无法执行队员动作"; return false; }
                var member = team.FindMemberActor(memberId); candidate = member ? member.Runner : null;
            }
            if (candidate == null) { reason = "候选角色执行器未就绪"; return false; }
            if (candidate.Context.Self is CombatActionActor candidateActor && !candidateActor.isActiveAndEnabled)
            { reason = "候选角色已禁用"; return false; }
            return true;
        }

        public bool CanExecuteOpportunity(long token, string choiceId, out string reason)
            => CheckOpportunity(token, choiceId, CombatProbabilityRolls.Probe, out reason);

        bool CheckOpportunity(long token, string choiceId, CombatProbabilityRolls rolls, out string reason)
        {
            reason = "";
            if (executingOpportunity || evaluatingConditions > 0) { reason = "动作机会正在提交或条件判断中"; return false; }
            if (!ResolveOpportunityChoice(token, choiceId, out var item, out var choice, out var candidate, out var team, out var memberId, out reason)) return false;
            if (candidate.evaluatingConditions > 0) { reason = "候选角色正在判断条件，不能嵌套查询动作机会"; return false; }
            if (!OpportunityConditions(candidate, choice.conditions, item.target, rolls, out reason)) return false;
            var previousGuard = candidate.opportunityAdmissionOwner;
            var previousTarget = candidate.Context.Target;
            candidate.opportunityAdmissionOwner = this;
            try
            {
                if (team && team.ActiveActor?.Runner != candidate)
                    return team.CanSwitchTo(memberId, choice.actionId, item.definition.forceReleaseControl, item.target, out reason);
                candidate.Context.Target = item.target;
                return candidate.CanRequest(new CombatActionRequest { actionId = choice.actionId, source = CombatActionRequestSource.Opportunity,
                    policy = item.definition.forceReleaseControl ? CombatActionRequestPolicy.Replace : CombatActionRequestPolicy.RespectInterruptWindows }, out reason);
            }
            finally { candidate.Context.Target = previousTarget; candidate.opportunityAdmissionOwner = previousGuard; }
        }

        bool OpportunityConditions(CombatActionRunner candidate, List<CombatCondition> conditions,
            ICombatConditionSource target, CombatProbabilityRolls rolls, out string reason)
        {
            var evaluation = new CombatConditionContext(candidate.Context.Self, target, candidate.Resource)
            { CurrentAction = candidate.Current, ActiveModuleId = candidate.ActiveModuleId, InputTime = candidate.InputTime,
                UserData = candidate.Context.UserData, ProbabilityRolls = rolls };
            long ownVersion = candidate.Effects.Version, targetVersion = ResolveEffects(target)?.Version ?? 0, runnerVersion = candidate.mutationVersion;
            var selfSource = candidate.Context.Self; var contextTarget = candidate.Context.Target;
            long ownerVersion = mutationVersion, ownerEffects = Effects.Version;
            var ownerSelf = Context.Self; var ownerTarget = Context.Target;
            bool otherCandidate = !ReferenceEquals(candidate, this);
            conditionMutationAttempted = false;
            if (otherCandidate) evaluatingConditions++;
            candidate.conditionMutationAttempted = false; candidate.evaluatingConditions++;
            bool passed;
            try { passed = CombatConditions.Evaluate(conditions, evaluation, candidate.predicates, out reason); }
            finally { candidate.evaluatingConditions--; if (otherCandidate) evaluatingConditions--; }
            if (conditionMutationAttempted || ownerVersion != mutationVersion || ownerEffects != Effects.Version ||
                !ReferenceEquals(ownerSelf, Context.Self) || !ReferenceEquals(ownerTarget, Context.Target) ||
                candidate.conditionMutationAttempted || ownVersion != candidate.Effects.Version ||
                targetVersion != (ResolveEffects(target)?.Version ?? 0) || runnerVersion != candidate.mutationVersion ||
                !ReferenceEquals(selfSource, candidate.Context.Self) || !ReferenceEquals(contextTarget, candidate.Context.Target) ||
                !ReferenceEquals(selfSource, evaluation.Self) || !ReferenceEquals(target, evaluation.Target))
            { reason = "动作机会的条件判断不能修改战斗状态"; return false; }
            return passed;
        }

        public bool TryExecuteOpportunity(long token, string choiceId, out string reason)
            => TryExecuteOpportunity(token, choiceId, null, out reason);

        bool TryExecuteOpportunity(long token, string choiceId, CombatInputHistory.Record input, out string reason)
        {
            if (!CheckOpportunity(token, choiceId, input?.ProbabilityRolls, out reason)) return false;
            if (!ResolveOpportunityChoice(token, choiceId, out var item, out var choice, out var candidate, out var team, out var memberId, out reason)) return false;
            executingOpportunity = true;
            var previousGuard = candidate.opportunityAdmissionOwner;
            candidate.opportunityAdmissionOwner = this;
            try
            {
                bool success;
                if (team && team.ActiveActor?.Runner != candidate)
                    success = team.TrySwitchTo(memberId, choice.actionId, item.definition.forceReleaseControl, item.target, input, out reason);
                else
                {
                    var previousTarget = candidate.Context.Target;
                    var actor = candidate.Context.Self as CombatActionActor;
                    var previousBinding = actor ? actor.CaptureConditionTargetBinding() : default;
                    candidate.Context.Target = item.target;
                    if (actor) actor.SetOpportunityTarget(item.target);
                    var result = candidate.Request(new CombatActionRequest { actionId = choice.actionId, source = CombatActionRequestSource.Opportunity,
                        policy = item.definition.forceReleaseControl ? CombatActionRequestPolicy.Replace : CombatActionRequestPolicy.RespectInterruptWindows }, input);
                    success = result.State == CombatActionRequestState.Started && candidate.Current?.Serial == result.Serial;
                    reason = success ? "" : result.State == CombatActionRequestState.Started ? "候选动作在启动回调中被取消或替换" : result.Reason;
                    if (!success) { if (actor) actor.RestoreConditionTargetBinding(previousBinding); candidate.Context.Target = previousTarget; }
                }
                if (!success) return false;
                item.used.Add(choice.id); item.remaining--; mutationVersion++;
                if (item.definition.eachChoiceOnce && item.used.Count == item.definition.choices.Count) item.remaining = 0;
                AdvanceOpportunities();
                Log("执行动作机会：" + item.definition.displayName + " → " + choice.displayName + "，剩余 " + item.remaining + " 次");
                return true;
            }
            finally { candidate.opportunityAdmissionOwner = previousGuard; executingOpportunity = false; }
        }

        bool TryOpportunityInput()
        {
            if (Inputs.Records.Count == 0) return false;
            var actor = Context.Self as CombatActionActor; var team = actor ? actor.Team : null;
            if (!team) return TryOpportunityInputFrom(this);
            if (team.ActiveActor != actor) return false;
            foreach (var source in team.GetOpportunitySourcesSnapshot())
                if (TryOpportunityInputFrom(source)) return true;
            return false;
        }

        bool TryOpportunityInputFrom(CombatActionRunner source)
        {
            foreach (var item in source.GetOpportunitySnapshot())
            {
                if (!source.OpportunityValid(item) || !item.inputBaselines.TryGetValue(this, out var baseline)) continue;
                foreach (var choice in item.definition.choices)
                {
                    if (string.IsNullOrEmpty(choice.inputKey) || item.definition.eachChoiceOnce && item.used.Contains(choice.id)) continue;
                    // Never reuse an attack press that happened before the opportunity was opened.
                    double localOpenedAt = InputTime - (source.InputTime - item.openedAt);
                    if (!MatchOpportunityInput(choice, localOpenedAt, out var record) || record.sequence <= baseline) continue;
                    if (source.TryExecuteOpportunity(item.token, choice.id, record, out var reason)) { Inputs.Consume(record); return true; }
                    var rejection = (item.token, choice.id, record.sequence, reason ?? "");
                    if (rejectedOpportunityInputs.Count > 128) rejectedOpportunityInputs.Clear();
                    if (rejectedOpportunityInputs.Add(rejection)) Log("动作机会「" + item.definition.displayName + "」不可执行：" + reason);
                }
            }
            return false;
        }

        bool MatchOpportunityInput(CombatOpportunityChoice choice, double openedAt, out CombatInputHistory.Record record)
        {
            var binding = opportunityInputBinding ??= new ActionTransition
            {
                sequence = new List<InputToken> { new InputToken { direction = CombatInputDirection.Any } }
            };
            binding.id = choice.id;
            binding.bufferSeconds = Inputs.BufferSeconds;
            binding.minimumHold = Inputs.HoldThreshold;
            binding.sequence[0].key = choice.inputKey;
            binding.sequence[0].gesture = choice.inputGesture;
            return Inputs.Match(binding, InputTime, openedAt + binding.bufferSeconds, out record);
        }

        public string GetOpportunityDiagnosticSnapshot()
        {
            var available = Opportunities;
            return "动作机会：" + (available.Count == 0 ? "无" : "\n" + string.Join("\n", available.Select(item =>
                item.DisplayName + " · 剩余 " + item.RemainingSeconds.ToString("F3") + " 秒 · " + item.RemainingExecutions + " 次\n" +
                string.Join("\n", item.Choices.Select(choice => "  " + choice.DisplayLabel() + " · " +
                    (CanExecuteOpportunity(item.Token, choice.id, out var reason) ? "可执行" : reason))))));
        }
    }

    static class CombatOpportunityLabels
    {
        internal static string DisplayLabel(this CombatOpportunityChoice choice) => choice.displayName +
            (string.IsNullOrEmpty(choice.inputKey) ? "" : "（输入 " + choice.inputKey + "）");
    }
}
