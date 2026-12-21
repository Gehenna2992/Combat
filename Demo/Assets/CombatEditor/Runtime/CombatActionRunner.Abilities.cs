using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace CombatEditor
{
    public readonly struct CombatAbilityCooldown
    {
        public readonly string Id, DisplayName;
        public readonly float Remaining;
        public CombatAbilityCooldown(string id, string name, float remaining)
        { Id = id; DisplayName = name; Remaining = remaining; }
    }

    public sealed partial class CombatActionRunner
    {
        readonly Dictionary<string, CombatAbilityDefinition> abilitiesByAction = new Dictionary<string, CombatAbilityDefinition>();
        readonly Dictionary<string, CombatAbilityDefinition> abilitiesById = new Dictionary<string, CombatAbilityDefinition>();
        readonly Dictionary<string, double> cooldowns = new Dictionary<string, double>();
        readonly Dictionary<CombatActionInstance, BuffPlayback> buffPlayback = new Dictionary<CombatActionInstance, BuffPlayback>();
        bool advancingEffectClock;
        bool hasBuffCues;
        public CombatEffectSystem Effects { get; private set; }
        public string LastAbilityFailure { get; private set; } = "";
        public IReadOnlyList<CombatAbilityCooldown> AbilityCooldowns => abilitiesById.Values
            .Select(ability => new CombatAbilityCooldown(ability.id, ability.displayName, CooldownRemaining(ability.id))).ToArray();
        sealed class BuffPlayback
        {
            public readonly HashSet<string> fired = new HashSet<string>();
            public long inputSequence;
            public bool listensForPresses;
            public readonly HashSet<string> effectRulesFired = new HashSet<string>();
            public readonly Dictionary<string, HashSet<object>> effectRuleVictims = new Dictionary<string, HashSet<object>>();
            public readonly HashSet<string> sampledWindows = new HashSet<string>();
            public readonly HashSet<string> confirmedWindows = new HashSet<string>();
            public readonly HashSet<string> finishedWindows = new HashSet<string>();
        }
        sealed class BuffVictimComparer : IEqualityComparer<object>
        {
            public static readonly BuffVictimComparer Instance = new BuffVictimComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object value) => value == null ? 0 : RuntimeHelpers.GetHashCode(value);
        }
        void InitializeAbilities(CombatActionSet set, float? initialHealth)
        {
            float? initialPoise = set.reactionProfile ? Responses.initialPoise : null;
            Effects = new CombatEffectSystem(set.abilityLibrary, initialHealth, initialPoise, Responses.poiseRecoveryDelay);
            Effects.ActionRunner = this;
            Effects.StateRuleTriggeredWithContext += OnStateRuleTriggered;
            hasBuffCues = definitions.Values.Any(action => action.buffCues.Count > 0 || action.skill?.enabled == true ||
                action.windows.Any(window => window.HasHitEffects || window.HasDamageRules));
            Context.Self = Effects;
            foreach (var source in set.abilityLibrary.abilities)
            {
                var ability = source.Copy();
                abilitiesById.Add(ability.id, ability);
                abilitiesByAction.Add(ability.actionId, ability);
            }
            foreach (var action in definitions.Values)
            {
                if (action.skill?.enabled != true || abilitiesByAction.ContainsKey(action.id)) continue;
                var identity = new CombatAbilityDefinition { id = string.IsNullOrEmpty(action.skill.abilityId) ? action.id : action.skill.abilityId,
                    actionId = action.id, displayName = action.displayName, aliases = action.aliases };
                abilitiesById.Add(identity.id, identity);
            }
        }
        public float CooldownRemaining(string abilityId) => cooldowns.TryGetValue(abilityId ?? "", out var deadline)
            ? (float)Math.Max(0, deadline - InputTime) : 0;
        public CombatActionRequestResult RequestAbility(string abilityId, bool respectInterruptWindows = true)
        {
            var id = abilitiesById.TryGetValue(abilityId ?? "", out var ability) ? ability.actionId : "";
            return Request(new CombatActionRequest { actionId = id, source = CombatActionRequestSource.Ability,
                policy = respectInterruptWindows ? CombatActionRequestPolicy.RespectInterruptWindows : CombatActionRequestPolicy.Replace });
        }
        CombatAbilityDefinition EnteringAbility(CombatAction action, CombatActionInstance previous, ActionTransition edge)
            => abilitiesByAction.TryGetValue(action.id, out var bound) ? bound :
                edge != null || ReferenceEquals(previous, sustainExitSource) ? previous?.Ability : null;
        bool ValidateAbility(CombatAction action, CombatActionInstance previous, ActionTransition edge,
            long requestId, CombatProbabilityRolls rolls, out string reason)
        {
            reason = "";
            abilitiesByAction.TryGetValue(action.id, out var ability);
            bool configured = action.skill?.enabled == true;
            string cooldownKey = ability?.id ?? (string.IsNullOrEmpty(action.skill?.abilityId) ? action.id : action.skill.abilityId);
            if ((ability != null || configured) && CooldownRemaining(cooldownKey) > 0)
                reason = (ability?.displayName ?? action.displayName) + "冷却中，剩余 " + CooldownRemaining(cooldownKey).ToString("F2") + " 秒";
            if (reason.Length == 0 && configured && Effects.CanSpend(action.skill.costs, out reason))
                Evaluate(action.skill.conditions, previous, out reason, action.id, cooldownKey, requestId, rolls);
            if (reason.Length == 0 && ResolveEffects(Context.Target) == null)
            {
                var enteringAbility = EnteringAbility(action, previous, edge);
                bool needsTimelineTarget = action.buffCues.Exists(cue => cue.mode == CombatBuffCueMode.ActionStart &&
                    cue.target == CombatEffectTarget.Target && (string.IsNullOrEmpty(cue.requiredAbilityId) || cue.requiredAbilityId == enteringAbility?.id));
                if (needsTimelineTarget)
                    reason = "技能需要可接收状态效果的目标";
            }
            if (reason.Length != 0) { if (ability != null || configured) LastAbilityFailure = reason; return false; }
            return true;
        }
        void CommitAbility(CombatAction action, long requestId)
        {
            if (action.skill?.enabled != true) return;
            if (!Effects.TrySpend(action.skill.costs, out var reason))
                throw new InvalidOperationException("已校验的技能消耗提交失败：" + reason);
            abilitiesByAction.TryGetValue(action.id, out var ability);
            string key = ability?.id ?? (string.IsNullOrEmpty(action.skill.abilityId) ? action.id : action.skill.abilityId);
            float duration = action.skill.cooldown;
            cooldowns[key] = InputTime + duration;
            if (duration > 0 && DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Cooldown))
                RecordDiagnostic(CombatTraceKind.Diagnostic, action.id, key, requestId, serial + 1,
                    "技能冷却开始：「" + (ability?.displayName ?? action.displayName) + "」（" + key + "） · " + Number(duration) + " 秒",
                    category: CombatRuntimeDiagnosticCategory.Cooldown);
            LastAbilityFailure = "";
        }
        public void ApplyHitEffects(CombatActionInstance instance, ICombatConditionSource victim, CombatHitResult hit)
            => ApplyHitEffects(instance, instance?.Definition.windows.Find(window => window.id == hit.windowId), victim, hit);
        public void ApplyHitEffects(CombatActionInstance instance, CombatWindow window, ICombatConditionSource victim, CombatHitResult hit)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (instance == null || Current != instance) return;
            if (CombatHitResolver.IsConfirmedHit(hit.outcome)) instance.ConfirmedHit = true;
            if (window != null) ApplyWindowEffectRules(instance, window, victim, TriggerFor(hit.outcome));
        }
        internal static CombatEffectSystem ResolveEffects(ICombatConditionSource source)
            => source is ICombatEffectTarget target ? target.Effects : source as CombatEffectSystem;
        void InitializeBuffs(CombatActionInstance instance)
        {
            if (Current != instance) return;
            buffPlayback[instance] = new BuffPlayback
            {
                inputSequence = Inputs.LastSequence,
                listensForPresses = instance.Definition.buffCues.Exists(cue => cue.mode == CombatBuffCueMode.ConditionRange)
            };
            SampleBuffs(instance, instance.Time, instance.Time, true);
        }
        void SampleBuffs(CombatActionInstance instance, float previous, float time, bool initialize = false)
        {
            if (!buffPlayback.TryGetValue(instance, out var playback)) return;
            foreach (var cue in instance.Definition.buffCues)
            {
                if (Current != instance) return;
                if (cue.mode == CombatBuffCueMode.PointTimed || cue.mode == CombatBuffCueMode.ActionStart)
                {
                    bool crossed = cue.mode == CombatBuffCueMode.ActionStart ? initialize :
                        initialize ? Mathf.Abs(cue.start - time) < .00001f : previous < cue.start && time >= cue.start;
                    if (!crossed || !playback.fired.Add(cue.id)) continue;
                    TriggerBuff(cue, instance, playback);
                }
            }
        }
        void SampleInputBuffs(CombatActionInstance instance, double through)
        {
            if (!ActionInputEnabled || ResponseLockRemaining > 0 || !buffPlayback.TryGetValue(instance, out var playback) ||
                !playback.listensForPresses || Inputs.LastSequence <= playback.inputSequence) return;

            foreach (var record in Inputs.Records.ToArray())
            {
                if (Current != instance || record.time > through + .0000005) break;
                if (record.sequence <= playback.inputSequence) continue;
                playback.inputSequence = record.sequence;
                if (record.gesture != InputGesture.Press || record.time < instance.StartedAt) continue;

                float time = InputActionTime(instance, record.time);
                foreach (var cue in instance.Definition.buffCues)
                {
                    if (Current != instance) return;
                    if (cue.mode != CombatBuffCueMode.ConditionRange || cue.InputPressKey != record.key ||
                        time + .0000005f < cue.start || time + .0000005f >= cue.end ||
                        cue.TriggerResult == CombatBuffCueResult.Apply && playback.fired.Contains(cue.id))
                        continue;
                    TriggerBuff(cue, instance, playback, record.key);
                }
            }
        }

        void TriggerBuff(CombatBuffCue cue, CombatActionInstance instance, BuffPlayback playback, string pressedInputKey = null)
        {
            if (!BuffConditionsAllow(cue, instance, Context.Target, pressedInputKey) || Current != instance) return;
            var target = cue.target == CombatEffectTarget.Self ? Effects : ResolveEffects(Context.Target);
            if (target == null) { Log(cue.displayName + "失败：缺少效果目标", CombatRuntimeTopic.Buff); return; }

            switch (cue.TriggerResult)
            {
                case CombatBuffCueResult.Apply:
                    bool input = cue.mode == CombatBuffCueMode.ConditionRange;
                    if (input) playback.fired.Add(cue.id);
                    if (ApplySourceEffect(target, cue.effectId, this, input ? 0 : cue.duration, cue.stackCount, out var reason) == 0)
                        Log(cue.displayName + "失败：" + reason, CombatRuntimeTopic.Buff);
                    break;
                case CombatBuffCueResult.Reduce:
                    target.ReduceEffectStacks(cue.effectId, Math.Max(1, cue.stackCount));
                    break;
                case CombatBuffCueResult.Clear:
                    target.RemoveEffects(cue.effectId);
                    break;
            }
        }

        bool BuffConditionsAllow(CombatBuffCue cue, CombatActionInstance instance, ICombatConditionSource target, string pressedInputKey = null)
        {
            if (!string.IsNullOrEmpty(cue.requiredAbilityId) && cue.requiredAbilityId != instance.Ability?.id)
            { RecordBuffCondition(instance, cue.id, cue.displayName, "当前动作未使用要求的技能「" + cue.requiredAbilityId + "」"); return false; }
            if (cue.conditions.Count == 0) return true;
            var targetEffects = ResolveEffects(target);
            long ownVersion = Effects.Version, targetVersion = targetEffects?.Version ?? 0, runnerVersion = mutationVersion;
            var selfSource = Context.Self;
            var contextTarget = Context.Target;
            var evaluation = new CombatConditionContext(selfSource, target, Resource)
            { CurrentAction = instance, InputTime = InputTime, ActiveModuleId = ActiveModuleId, UserData = Context.UserData, PressedInputKey = pressedInputKey };
            bool passed; string failure;
            conditionMutationAttempted = false; evaluatingConditions++;
            try { passed = CombatConditions.Evaluate(cue.conditions, evaluation, predicates, out failure); }
            finally { evaluatingConditions--; }
            if (conditionMutationAttempted || ownVersion != Effects.Version || targetVersion != (targetEffects?.Version ?? 0) ||
                runnerVersion != mutationVersion || !ReferenceEquals(selfSource, Context.Self) || !ReferenceEquals(contextTarget, Context.Target) ||
                !ReferenceEquals(selfSource, evaluation.Self) || !ReferenceEquals(target, evaluation.Target))
            { Log("Buff 触发条件不能修改战斗状态：" + cue.displayName, CombatRuntimeTopic.Buff); return false; }
            RecordBuffCondition(instance, cue.id, cue.displayName, passed ? "" : failure);
            return passed;
        }
        long ApplySourceEffect(CombatEffectSystem target, string id, object owner, float duration, int stackCount, out string reason)
        {
            if (!Effects.TryGetEffectDefinition(id, out var definition)) { reason = "来源状态效果不存在：" + id; return 0; }
            long handle = target.Apply(definition, owner, duration, Context.Self, stackCount, out reason);
            if (handle > 0 && !ReferenceEquals(target, Effects) && Effects.RuntimeDiagnostics.Enabled)
                RecordDiagnostic(CombatTraceKind.Diagnostic, Current?.Definition.id, null, Current?.RequestId ?? 0, Current?.Serial ?? 0,
                    "向目标施加 Buff「" + definition.displayName + "」（" + id + "） · 目标实例 #" + handle, topic: CombatRuntimeTopic.Buff);
            return handle;
        }
        void RecordBuffCondition(CombatActionInstance instance, string id, string name, string failure)
        {
            if (!Effects.RuntimeDiagnostics.Enabled) return;
            if (!RememberDiagnosticReason("buff-condition|" + instance.Serial + "|" + id, failure ?? "")) return;
            if (string.IsNullOrEmpty(failure)) return;
            RecordDiagnostic(CombatTraceKind.ConditionFailed, instance.Definition.id, id, instance.RequestId, instance.Serial,
                "Buff 规则「" + name + "」未生效：" + failure, topic: CombatRuntimeTopic.Buff);
        }
        public float AbilityDamageMultiplier(CombatActionInstance instance, ICombatConditionSource victim)
            => AbilityDamageMultiplier(instance, instance?.Definition.windows.Find(window => window.kind == CombatWindowKind.Hit), victim);
        public float AbilityDamageMultiplier(CombatActionInstance instance, CombatWindow window, ICombatConditionSource victim)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return 1; }
            if (instance == null) return 1;
            double multiplier = 1;
            IEnumerable<CombatAbilityDamageRule> rules = window?.damageRules ?? new List<CombatAbilityDamageRule>();
            foreach (var rule in rules)
            {
                if (!string.IsNullOrEmpty(rule.requiredAbilityId) && rule.requiredAbilityId != instance.Ability?.id) continue;
                var target = ResolveEffects(victim); long ownVersion = Effects.Version, targetVersion = target?.Version ?? 0;
                long runnerVersion = mutationVersion;
                var selfSource = Context.Self; var contextTarget = Context.Target;
                var evaluation = new CombatConditionContext(Context.Self, victim, Resource)
                { CurrentAction = instance, InputTime = InputTime, ActiveModuleId = ActiveModuleId, UserData = Context.UserData };
                bool passed; conditionMutationAttempted = false; evaluatingConditions++;
                try { passed = CombatConditions.Evaluate(rule.conditions, evaluation, predicates, out _); }
                finally { evaluatingConditions--; }
                if (conditionMutationAttempted || ownVersion != Effects.Version || targetVersion != (target?.Version ?? 0) ||
                    runnerVersion != mutationVersion || !ReferenceEquals(selfSource, Context.Self) || !ReferenceEquals(contextTarget, Context.Target) ||
                    !ReferenceEquals(selfSource, evaluation.Self) || !ReferenceEquals(victim, evaluation.Target))
                { Log("技能强化条件不能修改战斗状态：" + rule.displayName); return 1; }
                if (passed) multiplier *= rule.multiplier;
            }
            return (float)Math.Min(float.MaxValue, multiplier);
        }

        // Split at action/cue/contact boundaries so effect duration and periodic ticks do not depend on caller frame size.
        public void Tick(float realDelta)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (advancingEffectClock || ticking || !CombatValidation.Finite(realDelta) || realDelta < 0) return;
            bool splitEffects = abilitiesById.Count > 0 || hasBuffCues || hasPresentationCues || Effects.ActiveEffectCount > 0;
            var source = Current;
            bool automaticPoints = ActionInputEnabled && source != null && source.ModuleId == ActiveModuleId &&
                source.Definition.transitions.Exists(edge => edge.IsAutomatic);
            bool hitResultInterrupts = source?.Definition.interruptWindows.Exists(window => window.hitRequirement != CombatInterruptHitRequirement.None) == true;
            if (realDelta == 0 || !splitEffects && !automaticPoints && !hitResultInterrupts)
            { TickStep(realDelta); return; }
            advancingEffectClock = true;
            float totalActionDelta = 0;
            try
            {
                double remaining = realDelta;
                // A point at the entry pose is sampled before advancing past it.
                if (automaticPoints && freezeRemaining <= 0 && ResponseLockRemaining <= 0 &&
                    source.Definition.transitions.Exists(edge => edge.IsAutomatic && edge.start == source.Time &&
                        source.attemptedAutomaticTransitions?.Contains(edge.id) != true))
                    TickStep(0);
                while (remaining > 0)
                {
                    float step = (float)remaining;
                    var instance = Current;
                    if (instance != null)
                    {
                        if (ActionInputEnabled && buffPlayback.TryGetValue(instance, out var playback) && playback.listensForPresses)
                            foreach (var record in Inputs.Records)
                                if (record.sequence > playback.inputSequence && record.gesture == InputGesture.Press && record.time > InputTime)
                                    step = Mathf.Min(step, Mathf.Max(.0000005f, (float)(record.time - InputTime)));
                        var sustain = instance.Definition.sustain;
                        if (!(instance.Phase == CombatActionPhase.Sustain && sustain.playback == CombatSustainPlayback.HoldPose))
                        {
                            float next = instance.Definition.duration;
                            void Boundary(float time) { if (time > instance.Time + .000001f) next = Mathf.Min(next, time); }
                            foreach (var cue in instance.Definition.buffCues) { Boundary(cue.start); if(cue.mode!=CombatBuffCueMode.PointTimed)Boundary(cue.end); }
                            foreach (var cue in instance.Definition.audioCues) Boundary(cue.start);
                            foreach (var cue in instance.Definition.effectCues) { Boundary(cue.start); Boundary(cue.end); }
                            foreach(var window in instance.Definition.windows) { Boundary(window.start); Boundary(window.end); }
                            // A result settled later in the same external tick must not reopen an expired window.
                            foreach (var window in instance.Definition.interruptWindows)
                            {
                                if (window.hitRequirement == CombatInterruptHitRequirement.None) continue;
                                Boundary(window.start);
                                Boundary(window.end);
                            }
                            if(sustain?.enabled==true){Boundary(sustain.start);Boundary(sustain.end);}
                            if (ActionInputEnabled && instance.ModuleId == ActiveModuleId)
                                foreach (var edge in instance.Definition.transitions)
                                    if (edge.IsAutomatic && instance.attemptedAutomaticTransitions?.Contains(edge.id) != true)
                                        Boundary(edge.start);
                            float toBoundary = Mathf.Max(.000001f, (next-instance.Time)/instance.Definition.playbackSpeed);
                            step = Mathf.Min(step, freezeRemaining + toBoundary);
                        }
                        if (instance.Phase == CombatActionPhase.Sustain)
                        {
                            float budget = float.PositiveInfinity;
                            if (sustain.maximumSeconds > 0) budget = Mathf.Min(budget, sustain.maximumSeconds - instance.SustainTime);
                            if (sustain.mode == CombatSustainMode.RepeatPress) budget = Mathf.Min(budget, instance.sustainDeadline - instance.SustainTime);
                            if (sustain.resourcePerSecond > 0) budget = Mathf.Min(budget, Resource / sustain.resourcePerSecond);
                            step = Mathf.Min(step, freezeRemaining + Mathf.Max(.000001f, budget));
                        }
                    }
                    TickStep(step); totalActionDelta += LastActionDelta;
                    remaining = Math.Max(0, remaining - step);
                }
                LastActionDelta = totalActionDelta;
            }
            finally { advancingEffectClock = false; }
        }
    }
}
