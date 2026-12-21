using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        public CombatReactionSnapshot Responses { get; private set; }
        public float MaximumPoise => Effects.MaximumPoise;
        public float Poise => Effects.GetBase(CombatAttributeKeys.CurrentPoise);
        public float PoiseRecoveryRemaining => Effects.PoiseRecoveryRemaining;
        public float ResponseLockRemaining { get; private set; }
        internal bool RecoveringPoise => Effects.RecoveringPoise;
        internal bool HasPoiseBreakReaction => !string.IsNullOrEmpty(Responses.poiseBreakActionId);
        internal bool PlayingPoiseBreakReaction => Current != null && Current.Serial == poiseBreakReactionSerial;
        bool pendingPoiseBreakReaction;
        long poiseBreakReactionSerial;
        readonly HashSet<ContactKey> committedContacts = new HashSet<ContactKey>();
        readonly Queue<ContactKey> contactOrder = new Queue<ContactKey>();

        readonly struct ContactKey : IEquatable<ContactKey>
        {
            readonly CombatActionRunner source;
            readonly long serial;
            readonly string window;
            readonly int index;
            readonly double time;
            public ContactKey(CombatActionRunner source, CombatHitResult hit)
            { this.source = source; serial = hit.attackSerial; window = hit.windowId; index = hit.contactIndex; time = source == null ? hit.contactTime : 0; }
            public bool Equals(ContactKey other) => ReferenceEquals(source, other.source) && serial == other.serial && window == other.window && index == other.index && time == other.time;
            public override bool Equals(object other) => other is ContactKey key && Equals(key);
            public override int GetHashCode() => (((source?.GetHashCode() ?? 0) * 397 ^ serial.GetHashCode()) * 397 ^ (window?.GetHashCode() ?? 0)) * 397 ^ index ^ time.GetHashCode();
        }

        void AdvanceResponses(float delta)
        {
            ResponseLockRemaining = Mathf.Max(0, ResponseLockRemaining - delta);
        }
        public void ResetPoise()
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            Effects.ResetPoise();
            mutationVersion++;
        }
        public void Stun(float seconds)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (!CombatValidation.Finite(seconds)) return;
            float duration = Mathf.Max(ResponseLockRemaining, Mathf.Max(0, seconds));
            if (duration == ResponseLockRemaining) return;
            ResponseLockRemaining = duration;
            mutationVersion++;
        }
        public bool ForceReaction(string actionId, out string reason, float blend = .12f)
        {
            var result = RequestInternal(new CombatActionRequest { actionId = actionId, source = CombatActionRequestSource.System,
                policy = CombatActionRequestPolicy.Replace, priority = int.MaxValue, blendSeconds = blend }, null, null, true);
            reason = result.Reason;
            return result.Accepted;
        }
        internal bool RegisterContact(CombatActionRunner source, CombatHitResult result)
        {
            if (evaluatingConditions > 0 || source != null && source.evaluatingConditions > 0)
            {
                if (evaluatingConditions > 0) conditionMutationAttempted = true;
                if (source != null && source.evaluatingConditions > 0) source.conditionMutationAttempted = true;
                return false;
            }
            var key = new ContactKey(source, result);
            if (!committedContacts.Add(key)) return false;
            contactOrder.Enqueue(key);
            while (contactOrder.Count > 256) committedContacts.Remove(contactOrder.Dequeue());
            return true;
        }
        internal void CommitHitResources(CombatHitResult hit)
        {
            Effects.SetBase(CombatAttributeKeys.Health, Mathf.Max(0, Effects.GetBase(CombatAttributeKeys.Health) - hit.damage));
            if (hit.resourceDamage > 0) SetResource(Mathf.Max(0, Resource - hit.resourceDamage));
            Effects.CommitPoiseHit(hit.poiseDamage, hit.poiseBroken);
        }
        internal void QueuePoiseBreakReaction()
        {
            if (HasPoiseBreakReaction) pendingPoiseBreakReaction = true;
        }
        internal bool TryStartPoiseBreakReaction()
        {
            if (!pendingPoiseBreakReaction) return false;
            pendingPoiseBreakReaction = false;
            if (Effects.GetBase(CombatAttributeKeys.Health) <= 0) return false;
            if (PlayingPoiseBreakReaction) return true;
            if (ForceReaction(Responses.poiseBreakActionId, out var failure, Responses.poiseBreakBlendSeconds))
            {
                if (Current?.IsReaction == true && Current.Definition.id == Responses.poiseBreakActionId)
                    poiseBreakReactionSerial = Current.Serial;
                return true;
            }
            Log("破韧响应未启动：" + failure);
            return false;
        }
        internal void ApplyResponse(CombatReactionRole role, CombatHitResult hit)
        {
            if (Effects.GetBase(CombatAttributeKeys.Health) <= 0) { Stop("生命耗尽"); return; }
            if (role == CombatReactionRole.Defender &&
                (hit.reactionSuppressed || hit.skipHitReaction || PlayingPoiseBreakReaction && hit.outcome == HitOutcome.Hit)) return;
            bool armorBreak = role == CombatReactionRole.Defender && hit.armor.broken;
            if (armorBreak && !string.IsNullOrEmpty(hit.armor.breakActionId))
            {
                if (ForceReaction(hit.armor.breakActionId, out var failure)) return;
                Log("破霸响应未启动，尝试普通受击：" + failure);
            }
            var rule = Responses.Select(role, hit);
            if (!string.IsNullOrEmpty(rule?.actionId))
            {
                if (!ForceReaction(rule.actionId, out var reason, rule.blendSeconds)) Log("受击响应未启动：" + reason);
            }
            else if (armorBreak) Stop("霸体被击破");
            else if (role == CombatReactionRole.Attacker && hit.outcome == HitOutcome.Parried) Stop("攻击被弹反");
            else if (role == CombatReactionRole.Defender && hit.outcome == HitOutcome.GuardBroken) Stop("格挡被击破");
            if (role == CombatReactionRole.Attacker && hit.outcome == HitOutcome.Parried) Stun(hit.parryAttackerStun);
        }
    }
}
