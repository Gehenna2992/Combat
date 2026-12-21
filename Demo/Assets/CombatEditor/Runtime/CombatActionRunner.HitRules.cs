using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        internal void ApplyParrySuccessEffect(string effectId, CombatActionRunner attacker)
        {
            using (attacker.Effects.DeferStateRules(this, attacker.Context.Self ?? attacker.Effects))
                if (ApplySourceEffect(attacker.Effects, effectId, this, 0, 1, out var reason) == 0)
                    Log("弹反成功 Buff 施加失败：" + reason, CombatRuntimeTopic.Buff);
        }

        static CombatHitEffectTrigger TriggerFor(HitOutcome outcome)
        {
            switch (outcome)
            {
                case HitOutcome.Blocked: return CombatHitEffectTrigger.Blocked;
                case HitOutcome.Parried: return CombatHitEffectTrigger.Parried;
                case HitOutcome.Dodged: return CombatHitEffectTrigger.Dodged;
                case HitOutcome.PerfectDodged: return CombatHitEffectTrigger.PerfectDodged;
                case HitOutcome.GuardBroken: return CombatHitEffectTrigger.GuardBroken;
                default: return CombatHitEffectTrigger.Hit;
            }
        }

        static string RuleScope(CombatWindow window, CombatHitEffectRule rule)
            => window.id + ":" + rule.id;

        bool HitConditionsAllow(List<CombatCondition> conditions, CombatActionInstance instance,
            ICombatConditionSource target, string name, string diagnosticId)
        {
            var targetEffects = ResolveEffects(target);
            long ownVersion = Effects.Version, targetVersion = targetEffects?.Version ?? 0, runnerVersion = mutationVersion;
            var selfSource = Context.Self; var contextTarget = Context.Target;
            var evaluation = new CombatConditionContext(selfSource, target, Resource)
            { CurrentAction = instance, InputTime = InputTime, ActiveModuleId = ActiveModuleId, UserData = Context.UserData };
            bool passed; string failure; conditionMutationAttempted = false; evaluatingConditions++;
            try { passed = CombatConditions.Evaluate(conditions, evaluation, predicates, out failure); }
            finally { evaluatingConditions--; }
            if (conditionMutationAttempted || ownVersion != Effects.Version || targetVersion != (targetEffects?.Version ?? 0) ||
                runnerVersion != mutationVersion || !ReferenceEquals(selfSource, Context.Self) || !ReferenceEquals(contextTarget, Context.Target) ||
                !ReferenceEquals(selfSource, evaluation.Self) || !ReferenceEquals(target, evaluation.Target))
            { Log("命中规则条件不能修改战斗状态：" + name, CombatRuntimeTopic.Buff); return false; }
            RecordBuffCondition(instance, diagnosticId, name, passed ? "" : failure);
            return passed;
        }

        void ApplyWindowEffectRules(CombatActionInstance instance, CombatWindow window,
            ICombatConditionSource victim, CombatHitEffectTrigger trigger)
        {
            if (!buffPlayback.TryGetValue(instance, out var playback) || window.kind != CombatWindowKind.Hit) return;
            if (trigger == CombatHitEffectTrigger.Hit || trigger == CombatHitEffectTrigger.GuardBroken) playback.confirmedWindows.Add(window.id);
            var targetEffects = ResolveEffects(victim); object victimKey = (object)targetEffects ?? victim;
            // All sibling rules see the pre-result state. Attribute/Buff threshold rules run after the batch.
            var allowed = new List<CombatHitEffectRule>();
            foreach (var rule in window.effectRules)
            {
                if (Current != instance) return;
                if (rule.trigger != trigger || !string.IsNullOrEmpty(rule.requiredAbilityId) && rule.requiredAbilityId != instance.Ability?.id) continue;
                string scope = RuleScope(window, rule);
                if (rule.frequency == CombatHitEffectFrequency.OncePerAction && playback.effectRulesFired.Contains(scope) ||
                    rule.frequency == CombatHitEffectFrequency.OncePerTarget && playback.effectRuleVictims.TryGetValue(scope, out var victims) && victims.Contains(victimKey)) continue;
                if (HitConditionsAllow(rule.conditions, instance, victim, rule.displayName,
                    Effects.RuntimeDiagnostics.Enabled ? "hit-rule:" + window.id + ":" + rule.id : null)) allowed.Add(rule);
            }
            using (Effects.DeferStateRules(this, victim))
            using (targetEffects != null && !ReferenceEquals(targetEffects, Effects) ? targetEffects.DeferStateRules(this, victim) : null)
            foreach (var rule in allowed)
            {
                bool applied = false;
                foreach (var change in rule.attributeChanges)
                {
                    if (Current != instance) return;
                    var recipient = change.target == CombatEffectTarget.Self ? Effects : targetEffects;
                    if (recipient == null) { Log(rule.displayName + "失败：没有实际命中目标可接收属性修改", CombatRuntimeTopic.Buff); continue; }
                    if (!recipient.TryModifyAttribute(change, out var reason)) Log(rule.displayName + "失败：" + reason, CombatRuntimeTopic.Buff);
                    else applied = true;
                }
                foreach (var application in rule.applications)
                {
                    if (Current != instance) return;
                    var recipient = application.target == CombatEffectTarget.Self ? Effects : targetEffects;
                    if (recipient == null) { Log(rule.displayName + "失败：没有实际接触目标可执行 Buff 操作", CombatRuntimeTopic.Buff); continue; }
                    if (application.buffOperation != CombatBuffCueResult.Apply)
                    {
                        // A no-op removal alone must not consume a once-per-action or once-per-target rule.
                        applied |= application.RemoveFrom(recipient);
                        continue;
                    }
                    if (ApplySourceEffect(recipient, application.effectId, this, application.durationOverride, application.stackCount, out var reason) == 0)
                        Log(rule.displayName + "失败：" + reason, CombatRuntimeTopic.Buff);
                    else applied = true;
                }
                foreach (var opportunity in rule.opportunities)
                {
                    if (Current != instance) return;
                    if (!OpenResultOpportunity(opportunity, victim, this, out var reason)) Log(rule.displayName + "未开放动作机会：" + reason);
                    else applied = true;
                }
                if (!applied) continue;
                string scope = RuleScope(window, rule);
                if (rule.frequency == CombatHitEffectFrequency.OncePerAction) playback.effectRulesFired.Add(scope);
                else if (rule.frequency == CombatHitEffectFrequency.OncePerTarget)
                {
                    if (!playback.effectRuleVictims.TryGetValue(scope, out var victims))
                        playback.effectRuleVictims.Add(scope, victims = new HashSet<object>(BuffVictimComparer.Instance));
                    victims.Add(victimKey);
                }
            }
        }

        void BeginHitWindowSample(CombatActionInstance instance, CombatWindow window, float previous, float time)
        {
            if (previous <= window.start && time >= window.start && buffPlayback.TryGetValue(instance, out var playback))
                playback.sampledWindows.Add(window.id);
        }

        void CompleteHitWindows(CombatActionInstance instance, float previous, float time)
        {
            if (!buffPlayback.TryGetValue(instance, out var playback)) return;
            foreach (var window in instance.Definition.windows)
            {
                if (Current != instance) return;
                if (window.kind != CombatWindowKind.Hit || previous >= window.end || time < window.end ||
                    !playback.sampledWindows.Contains(window.id) || !playback.finishedWindows.Add(window.id)) continue;
                if (playback.confirmedWindows.Contains(window.id)) continue;
                var effective = instance.resolvedHitWindows.TryGetValue(window.id, out var resolved) ? resolved : window;
                if (effective != null) ApplyWindowEffectRules(instance, effective, null, CombatHitEffectTrigger.Miss);
            }
        }

        void UpdateHitWindowSettlement(CombatActionInstance instance)
        {
            if (instance.HitWindowsSettled || instance.HasAttackContact ||
                !instance.Definition.interruptWindows.Exists(window => window.hitRequirement == CombatInterruptHitRequirement.Whiff)) return;

            var sustain = instance.Definition.sustain;
            float settledThrough = instance.Time;
            // A looping or held pose can still sample windows in its sustain phase until release.
            if (sustain?.enabled == true && instance.Phase != CombatActionPhase.Exit)
                settledThrough = Mathf.Min(settledThrough, sustain.start);
            bool hasHitWindow = false;
            foreach (var window in instance.Definition.windows)
            {
                if (window.kind != CombatWindowKind.Hit) continue;
                if (window.end > settledThrough) return;
                hasHitWindow = true;
            }
            instance.HitWindowsSettled = hasHitWindow;
        }
    }
}
