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
            public readonly Dictionary<string, BuffLease> held = new Dictionary<string, BuffLease>();
            public readonly Dictionary<string, HashSet<object>> hitVictims = new Dictionary<string, HashSet<object>>();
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
        readonly struct BuffLease
        {
            public readonly CombatEffectSystem target;
            public readonly long handle;
            public BuffLease(CombatEffectSystem target, long handle) { this.target = target; this.handle = handle; }
        }
        void InitializeAbilities(CombatActionSet set, float? initialHealth)
        {
            Effects = new CombatEffectSystem(set.abilityLibrary, initialHealth);
            Effects.ActionRunner = this;
            Effects.StateRuleTriggeredWithContext += OnStateRuleTriggered;
            hasBuffCues = definitions.Values.Any(action => action.buffCues.Count > 0 || action.skill?.enabled == true ||
                action.windows.Any(window => window.effectRules.Count > 0 || window.damageRules.Count > 0));
            Context.Self = Effects;
            foreach (var source in set.abilityLibrary ? set.abilityLibrary.abilities : new List<CombatAbilityDefinition>())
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
        List<CombatAbilityCost> CostsFor(CombatAction action, CombatAbilityDefinition ability)
        {
            if (action.skill?.enabled == true) return action.skill.costs.ConvertAll(item => item.Copy());
            var costs = ability?.costs?.ConvertAll(item => item.Copy()) ?? new List<CombatAbilityCost>();
            if (!costs.Exists(item => item.attributeId == CombatAttributeKeys.Resource) && action.cost > 0)
                costs.Add(new CombatAbilityCost { attributeId = CombatAttributeKeys.Resource, amount = action.cost });
            return costs;
        }
        CombatAbilityDefinition EnteringAbility(CombatAction action, CombatActionInstance previous, ActionTransition edge)
            => abilitiesByAction.TryGetValue(action.id, out var bound) ? bound :
                edge != null || ReferenceEquals(previous, sustainExitSource) ? previous?.Ability : null;
        bool ValidateAbility(CombatAction action, CombatActionInstance previous, ActionTransition edge, long requestId, out string reason)
        {
            reason = "";
            abilitiesByAction.TryGetValue(action.id, out var ability);
            bool configured = action.skill?.enabled == true;
            string cooldownKey = ability?.id ?? (string.IsNullOrEmpty(action.skill?.abilityId) ? action.id : action.skill.abilityId);
            if (ability == null && action.skill?.enabled != true && Resource < action.cost) { reason = "资源不足：" + action.displayName; return false; }
            if ((ability != null || configured) && CooldownRemaining(cooldownKey) > 0)
                reason = (ability?.displayName ?? action.displayName) + "冷却中，剩余 " + CooldownRemaining(cooldownKey).ToString("F2") + " 秒";
            if (reason.Length == 0) Effects.CanSpend(CostsFor(action, ability), out reason);
            if (reason.Length == 0 && (ability != null || configured))
            {
                var conditions = configured ? action.skill.conditions : ability.conditions;
                Evaluate(conditions, previous, out reason, action.id, cooldownKey, requestId);
            }
            if (reason.Length == 0 && ResolveEffects(Context.Target) == null)
            {
                var enteringAbility = EnteringAbility(action, previous, edge);
                bool needsLegacyTarget = LegacyAbilityActive(ability) && ability.onActivateEffects.Exists(item => item.target == CombatEffectTarget.Target);
                bool needsTimelineTarget = action.buffCues.Exists(cue => cue.mode == CombatBuffCueMode.ActionStart &&
                    cue.target == CombatEffectTarget.Target && (string.IsNullOrEmpty(cue.requiredAbilityId) || cue.requiredAbilityId == enteringAbility?.id));
                if (needsLegacyTarget || needsTimelineTarget)
                    reason = "技能需要可接收状态效果的目标";
            }
            if (reason.Length != 0) { if (ability != null || configured) LastAbilityFailure = reason; return false; }
            return true;
        }
        void CommitAbility(CombatAction action, long requestId)
        {
            abilitiesByAction.TryGetValue(action.id, out var ability);
            if (!Effects.TrySpend(CostsFor(action, ability), out var reason))
                throw new InvalidOperationException("已校验的技能消耗提交失败：" + reason);
            if (ability != null || action.skill?.enabled == true)
            {
                string key = ability?.id ?? (string.IsNullOrEmpty(action.skill.abilityId) ? action.id : action.skill.abilityId);
                float duration = action.skill?.enabled == true ? action.skill.cooldown : ability.cooldown;
                cooldowns[key] = InputTime + duration;
                if (duration > 0 && DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Cooldown))
                    RecordDiagnostic(CombatTraceKind.Diagnostic, action.id, key, requestId, serial + 1,
                        "技能冷却开始：「" + (ability?.displayName ?? action.displayName) + "」（" + key + "） · " + Number(duration) + " 秒",
                        category: CombatRuntimeDiagnosticCategory.Cooldown);
                LastAbilityFailure = "";
            }
        }
        void ActivateAbility(CombatActionInstance instance, CombatAbilityDefinition ability)
        {
            if (ability == null || !LegacyAbilityActive(ability)) return;
            ApplyEffects(instance, ability.onActivateEffects, ResolveEffects(Context.Target), "释放效果");
        }
        bool LegacyAbilityActive(CombatAbilityDefinition ability) => ability != null &&
            (!definitions.TryGetValue(ability.actionId ?? "", out var entryAction) || entryAction.skill?.enabled != true);
        public void ApplyHitEffects(CombatActionInstance instance, ICombatConditionSource victim, CombatHitResult hit)
            => ApplyHitEffects(instance, instance?.Definition.windows.Find(window => window.id == hit.windowId), victim, hit);
        public void ApplyHitEffects(CombatActionInstance instance, CombatWindow window, ICombatConditionSource victim, CombatHitResult hit)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (instance == null || Current != instance) return;
            if (CombatHitResolver.IsConfirmedHit(hit.outcome)) instance.ConfirmedHit = true;
            if (window != null) ApplyWindowEffectRules(instance, window, victim, TriggerFor(hit.outcome));
            if (Current != instance || hit.outcome != HitOutcome.Hit) return;
            instance.ConfirmedHit = true;
            var victimEffects = ResolveEffects(victim);
            // Legacy assets remain executable until their effects have been moved to timeline cues.
            if (LegacyAbilityActive(instance.Ability)) ApplyEffects(instance, instance.Ability.onHitEffects, victimEffects, "命中效果");
            if (!buffPlayback.TryGetValue(instance, out var playback)) return;
            object victimKey = (object)victimEffects ?? victim;
            foreach (var cue in instance.Definition.buffCues)
            {
                if (Current != instance) return;
                if (cue.mode != CombatBuffCueMode.HitRange || instance.Time < cue.start || instance.Time > cue.end) continue;
                if (cue.hitFrequency == CombatBuffHitFrequency.OncePerTarget &&
                    playback.hitVictims.TryGetValue(cue.id, out var previousVictims) && previousVictims.Contains(victimKey)) continue;
                if (!BuffConditionsAllow(cue, instance, victim) || Current != instance) continue;
                var target = cue.target == CombatEffectTarget.Self ? Effects : victimEffects;
                if (target == null) { Log(cue.displayName + "失败：本次命中敌人无法接收状态效果", CombatRuntimeTopic.Buff); continue; }
                long handle = ApplySourceEffect(target, cue.effectId, this, cue.duration, out var reason);
                if (handle == 0) { Log(cue.displayName + "失败：" + reason, CombatRuntimeTopic.Buff); continue; }
                if (cue.hitFrequency == CombatBuffHitFrequency.OncePerTarget)
                {
                    if (!playback.hitVictims.TryGetValue(cue.id, out var victims))
                        playback.hitVictims.Add(cue.id, victims = new HashSet<object>(BuffVictimComparer.Instance));
                    victims.Add(victimKey);
                }
            }
        }
        void ApplyEffects(CombatActionInstance instance, IEnumerable<CombatEffectApplication> applications, CombatEffectSystem victim, string label)
        {
            foreach (var application in applications)
            {
                if (Current != instance) return;
                var target = application.target == CombatEffectTarget.Self ? Effects : victim;
                if (target == null) { Log(label + "失败：目标无法接收状态效果", CombatRuntimeTopic.Buff); continue; }
                long handle = ApplySourceEffect(target, application.effectId, this, application.durationOverride, out var reason);
                if (handle == 0) Log(label + "失败：" + reason, CombatRuntimeTopic.Buff);
            }
        }
        internal static CombatEffectSystem ResolveEffects(ICombatConditionSource source)
            => source is ICombatEffectTarget target ? target.Effects : source as CombatEffectSystem;
        void InitializeBuffs(CombatActionInstance instance)
        {
            if (Current != instance) return;
            buffPlayback[instance] = new BuffPlayback();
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
                    if (!BuffConditionsAllow(cue, instance, Context.Target) || Current != instance) continue;
                    var target = cue.target == CombatEffectTarget.Self ? Effects : ResolveEffects(Context.Target);
                    if (target == null) { Log(cue.displayName + "失败：缺少效果目标", CombatRuntimeTopic.Buff); continue; }
                    if (ApplySourceEffect(target, cue.effectId, this, cue.duration, out var reason) == 0) Log(cue.displayName + "失败：" + reason, CombatRuntimeTopic.Buff);
                }
                else if (cue.mode == CombatBuffCueMode.HeldRange)
                {
                    bool active = time >= cue.start && time < cue.end;
                    if (active) active = BuffConditionsAllow(cue, instance, Context.Target);
                    if (Current != instance) return;
                    if (active && !playback.held.ContainsKey(cue.id))
                    {
                        var target = cue.target == CombatEffectTarget.Self ? Effects : ResolveEffects(Context.Target);
                        if (target == null) { Log(cue.displayName + "失败：缺少效果目标", CombatRuntimeTopic.Buff); continue; }
                        var owner = new object();
                        long handle = ApplySourceEffect(target, cue.effectId, owner, -1, out var reason);
                        if (handle != 0) playback.held.Add(cue.id, new BuffLease(target, handle));
                        else Log(cue.displayName + "失败：" + reason, CombatRuntimeTopic.Buff);
                    }
                    if (!active && playback.held.TryGetValue(cue.id, out var lease))
                    { lease.target.Remove(lease.handle); playback.held.Remove(cue.id); }
                }
            }
        }
        bool BuffConditionsAllow(CombatBuffCue cue, CombatActionInstance instance, ICombatConditionSource target)
        {
            if (!string.IsNullOrEmpty(cue.requiredAbilityId) && cue.requiredAbilityId != instance.Ability?.id)
            { RecordBuffCondition(instance, cue.id, cue.displayName, "当前动作未使用要求的技能「" + cue.requiredAbilityId + "」"); return false; }
            if (cue.conditions.Count == 0) return true;
            var targetEffects = ResolveEffects(target);
            long ownVersion = Effects.Version, targetVersion = targetEffects?.Version ?? 0, runnerVersion = mutationVersion;
            var selfSource = Context.Self;
            var contextTarget = Context.Target;
            var evaluation = new CombatConditionContext(selfSource, target, Resource)
            { CurrentAction = instance, InputTime = InputTime, ActiveModuleId = ActiveModuleId, UserData = Context.UserData };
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
        void ReleaseBuffs(CombatActionInstance instance)
        {
            if (!buffPlayback.TryGetValue(instance, out var playback)) return;
            foreach (var lease in playback.held.Values) lease.target.Remove(lease.handle);
            buffPlayback.Remove(instance);
        }
        long ApplySourceEffect(CombatEffectSystem target, string id, object owner, float duration, out string reason)
        {
            if (!Effects.TryGetEffectDefinition(id, out var definition)) { reason = "来源状态效果不存在：" + id; return 0; }
            long handle = target.Apply(definition, owner, duration, Context.Self, out reason);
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
            if (LegacyAbilityActive(instance.Ability)) rules = rules.Concat(instance.Ability.damageRules);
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
            if (realDelta == 0 || abilitiesById.Count == 0 && !hasBuffCues && !hasPresentationCues && Effects.ActiveEffectCount == 0)
            { TickStep(realDelta); return; }
            advancingEffectClock = true;
            float totalActionDelta = 0;
            try
            {
                double remaining = realDelta;
                while (remaining > 0)
                {
                    float step = (float)remaining;
                    var instance = Current;
                    if (instance != null)
                    {
                        var sustain = instance.Definition.sustain;
                        if (!(instance.Phase == CombatActionPhase.Sustain && sustain.playback == CombatSustainPlayback.HoldPose))
                        {
                            float next = instance.Definition.duration;
                            void Boundary(float time) { if (time > instance.Time + .000001f) next = Mathf.Min(next, time); }
                            foreach (var cue in instance.Definition.buffCues) { Boundary(cue.start); if(cue.mode!=CombatBuffCueMode.PointTimed)Boundary(cue.end); }
                            foreach (var cue in instance.Definition.audioCues) Boundary(cue.start);
                            foreach (var cue in instance.Definition.effectCues) { Boundary(cue.start); Boundary(cue.end); }
                            foreach(var window in instance.Definition.windows) { Boundary(window.start); Boundary(window.end); }
                            foreach (var window in instance.Definition.windows)
                                foreach (var rule in window.effectRules)
                                    if (rule.useTriggerRange) { Boundary(rule.triggerStart); Boundary(rule.triggerEnd); }
                            if(sustain?.enabled==true){Boundary(sustain.start);Boundary(sustain.end);}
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
