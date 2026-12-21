using System;
using UnityEngine;

namespace CombatEditor
{
    public readonly struct CombatHitResult
    {
        public readonly HitOutcome outcome;
        public readonly float damage;
        public readonly Vector3 point, normal;
        public readonly long attackSerial;
        public readonly int contactIndex;
        public readonly string windowId;
        public readonly double contactTime;
        public readonly HitFeedbackSnapshot feedback;
        public readonly float? impactAngle;
        public readonly CombatAttackStrength strength;
        public readonly CombatHitDirection direction, attackerDirection;
        public readonly float resourceDamage, poiseDamage, parryAttackerStun, knockbackDistance, knockbackDuration;
        public readonly bool poiseBroken, reactionSuppressed, threatOnly, skipHitReaction;
        public readonly CombatStateLeases.ArmorResult armor;
        public readonly string reason;
        internal readonly string parrySuccessEffectId;
        public CombatHitResult(HitOutcome outcome, float damage, Vector3 point, Vector3 normal,
            long attackSerial, string windowId, double contactTime, HitFeedbackSnapshot feedback,
            CombatAttackStrength strength = CombatAttackStrength.Light, CombatHitDirection direction = CombatHitDirection.Front,
            CombatHitDirection attackerDirection = CombatHitDirection.Front, float resourceDamage = 0, float poiseDamage = 0,
            bool poiseBroken = false, bool reactionSuppressed = false, float parryAttackerStun = 0,
            float knockbackDistance = 0, bool threatOnly = false, string reason = "", int contactIndex = 0, bool skipHitReaction = false,
            float? impactAngle = null, CombatStateLeases.ArmorResult armor = default, float knockbackDuration = 0,
            string parrySuccessEffectId = null)
        {
            this.outcome = outcome; this.damage = damage; this.point = point; this.normal = normal;
            this.attackSerial = attackSerial; this.windowId = windowId; this.contactTime = contactTime; this.feedback = feedback;
            this.contactIndex = contactIndex; this.impactAngle = impactAngle;
            this.strength = strength; this.direction = direction; this.attackerDirection = attackerDirection;
            this.resourceDamage = resourceDamage; this.poiseDamage = poiseDamage; this.poiseBroken = poiseBroken;
            this.reactionSuppressed = reactionSuppressed; this.parryAttackerStun = parryAttackerStun;
            this.knockbackDistance = knockbackDistance; this.knockbackDuration = knockbackDuration;
            this.threatOnly = threatOnly; this.reason = reason;
            this.skipHitReaction = skipHitReaction;
            this.armor = armor;
            this.parrySuccessEffectId = parrySuccessEffectId;
        }
    }
    public static class CombatHitResolver
    {
        static readonly CombatDefenseParameters DefaultDefense = new CombatDefenseParameters();
        public static bool IsConfirmedHit(HitOutcome outcome) => outcome == HitOutcome.Hit || outcome == HitOutcome.GuardBroken;
        public static CombatHitDirection Direction(float angle)
        {
            angle = Mathf.DeltaAngle(0, angle);
            if (Mathf.Abs(angle) <= 45) return CombatHitDirection.Front;
            if (Mathf.Abs(angle) >= 135) return CombatHitDirection.Back;
            return angle > 0 ? CombatHitDirection.Right : CombatHitDirection.Left;
        }
        public static float IncomingAngle(Quaternion defenderRotation, Vector3 towardAttacker)
        {
            towardAttacker.y = 0;
            var forward = defenderRotation * Vector3.forward; forward.y = 0;
            return towardAttacker.sqrMagnitude < .000001f ? 0 : Vector3.SignedAngle(forward, towardAttacker, Vector3.up);
        }
        public static Vector3 KnockbackDirection(Vector3 towardDefender, Vector3 attackerForward)
        {
            towardDefender.y = 0;
            return towardDefender.sqrMagnitude > .000001f ? towardDefender : attackerForward;
        }

        public static bool CanPerfectDodgeThreat(CombatActionRunner defender) => defender != null &&
            defender.States.Has(CombatWindowKind.PerfectDodge) &&
            defender.Effects.HasTag(CombatTags.Invulnerable);
        public static float ThreatRadius(CombatActionRunner defender)
        {
            if (!CanPerfectDodgeThreat(defender)) return 0;
            float radius = 0;
            foreach (var window in defender.States.Windows(CombatWindowKind.PerfectDodge))
                if (window?.defense != null) radius = Mathf.Max(radius, window.defense.perfectDodgeThreatRadius);
            return radius;
        }
        static CombatDefenseParameters SelectDefense(CombatStateLeases states, CombatWindowKind kind, float angle, CombatAttackStrength strength)
        {
            foreach (var window in states.Windows(kind))
            {
                var settings = window?.defense ?? DefaultDefense;
                if (Mathf.Abs(angle) <= settings.angle * .5f && strength <= settings.maximumStrength) return settings;
            }
            return null;
        }

        public static CombatHitResult Resolve(CombatWindow attack, CombatStateLeases defense, bool facing,
            Vector3 point, Vector3 normal, long serial, double contactTime)
            => Resolve(attack, defense, facing, point, normal, serial, contactTime, null, null);
        public static CombatHitResult Resolve(CombatWindow attack, CombatStateLeases defense, bool facing,
            Vector3 point, Vector3 normal, long serial, double contactTime, CombatEffectSystem attacker, CombatEffectSystem victim, float abilityMultiplier = 1)
            => ResolveCore(attack, defense, facing ? 0 : 361, point, normal, serial, contactTime, attacker, victim,
                null, victim == null ? float.MaxValue : victim.GetBase(CombatAttributeKeys.Resource), 0, false, false, abilityMultiplier, false, 0);

        public static CombatHitResult Resolve(CombatWindow attack, CombatActionRunner attacker, CombatActionRunner defender,
            float incomingAngle, Vector3 point, Vector3 normal, long serial, double contactTime,
            float abilityMultiplier = 1, bool threatOnly = false, float attackerAngle = 0, int contactIndex = 0, Vector3 impactTravel = default)
        {
            if (defender == null) throw new ArgumentNullException(nameof(defender));
            if (threatOnly && !CanPerfectDodgeThreat(defender)) throw new ArgumentException("近身威胁判定需要无敌状态与完美闪避窗口", nameof(threatOnly));
            float maximumPoise = defender.MaximumPoise;
            return ResolveCore(attack, defender.States, incomingAngle, point, normal, serial, contactTime,
                attacker?.Effects, defender.Effects, defender.Responses, defender.Resource, defender.Poise,
                maximumPoise > 0, defender.RecoveringPoise, abilityMultiplier, threatOnly, attackerAngle, contactIndex, impactTravel,
                defender.PlayingPoiseBreakReaction);
        }
        static CombatHitResult ResolveCore(CombatWindow attack, CombatStateLeases defense, float angle,
            Vector3 point, Vector3 normal, long serial, double contactTime, CombatEffectSystem attacker, CombatEffectSystem victim,
            CombatReactionSnapshot responses, float resource, float poise, bool enabledPoise, bool poiseRecovering,
            float abilityMultiplier, bool threatOnly, float attackerAngle, int contactIndex = 0, Vector3 impactTravel = default,
            bool playingPoiseBreakReaction = false)
        {
            if (attack == null) throw new ArgumentNullException(nameof(attack));
            if (defense == null) throw new ArgumentNullException(nameof(defense));
            var parameters = attack.attack ?? new CombatAttackParameters();
            HitOutcome outcome = HitOutcome.Hit;
            float resourceDamage = 0, parryStun = 0, chip = 0;
            string parrySuccessEffectId = null;
            string reason = "攻击实际接触，未被有效防御";
            if (victim?.HasTag(CombatTags.Invulnerable) == true)
            {
                outcome = defense.Has(CombatWindowKind.PerfectDodge) ? HitOutcome.PerfectDodged : HitOutcome.Dodged;
                reason = threatOnly ? "攻击进入近身威胁范围；无敌与完美闪避窗口同时有效" : "攻击实际接触；无敌状态有效";
            }
            else
            {
                var parry = attack.parryable ? SelectDefense(defense, CombatWindowKind.Parry, angle, parameters.strength) : null;
                var block = attack.blockable ? SelectDefense(defense, CombatWindowKind.Block, angle, parameters.strength) : null;
                if (parry != null)
                {
                    outcome = HitOutcome.Parried;
                    parryStun = parry.parryAttackerStun;
                    parrySuccessEffectId = parry.parrySuccessEffectId;
                    reason = "攻击可弹反，处于弹反角度与强度范围内";
                }
                else if (block != null)
                {
                    float cost = Saturate((double)parameters.guardDamage * block.resourceMultiplier);
                    resourceDamage = Mathf.Min(resource, cost);
                    if (parameters.forceGuardBreak || cost > 0 && resource <= cost)
                    { outcome = HitOutcome.GuardBroken; reason = parameters.forceGuardBreak ? "攻击具有强制破防能力" : "格挡冲击耗尽战斗资源，格挡被击破"; }
                    else { outcome = HitOutcome.Blocked; chip = block.blockedDamageMultiplier; reason = "格挡角度与强度有效，资源足够；按削血比例结算"; }
                }
                else if (defense.Has(CombatWindowKind.Block) || defense.Has(CombatWindowKind.Parry))
                    reason = "防御失败：攻击不可防御，或超出防御角度／可承受强度";
            }
            float outgoing = Attribute(attacker, CombatAttributeKeys.DamageMultiplier);
            float incoming = Attribute(victim, CombatAttributeKeys.DamageTakenMultiplier);
            float baseDamage = Saturate((double)attack.damage * outgoing * incoming * abilityMultiplier);
            float damage = IsConfirmedHit(outcome) ? baseDamage : outcome == HitOutcome.Blocked ? baseDamage * chip : 0;
            if (victim?.SimulationHealthLocked == true && damage > 0)
            {
                damage = 0;
                reason += "；调试锁血";
            }
            bool damagesPoise = IsConfirmedHit(outcome) && enabledPoise && !poiseRecovering && parameters.poiseDamage > 0;
            float poiseDamage = damagesPoise ? Mathf.Min(poise, parameters.poiseDamage) : 0;
            bool broken = damagesPoise && poiseDamage >= poise;
            var armor = outcome == HitOutcome.Hit ? defense.ResolveArmor(parameters) : default;
            bool armorTag = !string.IsNullOrEmpty(responses?.superArmorTag) && victim?.HasTag(responses.superArmorTag) == true;
            // A window break must react on this hit even when character poise is still positive.
            bool ordinaryProtectedHit = outcome == HitOutcome.Hit && !parameters.bypassSuperArmor;
            bool protectsMotion = ordinaryProtectedHit &&
                (armor.held || !armor.broken && !broken && (armorTag || enabledPoise && poise > 0));
            bool recoveringPoise = ordinaryProtectedHit && !armor.broken && enabledPoise && poiseRecovering;
            bool breaksIntoReaction = broken && !string.IsNullOrEmpty(responses?.poiseBreakActionId);
            bool remainsInBreakReaction = playingPoiseBreakReaction && outcome == HitOutcome.Hit;
            bool suppressed = !breaksIntoReaction && (protectsMotion || recoveringPoise || remainsInBreakReaction);
            bool skipHitReaction = outcome == HitOutcome.Hit && parameters.skipHitReaction;
            if (broken) reason += "；韧性被击破";
            if (breaksIntoReaction) reason += "；触发破韧动作";
            else if (remainsInBreakReaction) reason += "；继续播放破韧动作";
            else if (armor.held || armor.broken) reason += "；" + armor.reason;
            else if (protectsMotion) reason += armorTag ? "；霸体标签保持当前动作" : "；韧性未被击破，保持当前动作";
            else if (recoveringPoise) reason += "；等待韧性回满，跳过重复受击动作";
            if (skipHitReaction) reason += "；命中窗口设置为跳过普通受击动作";
            var feedback = ResolveFeedback(attack, outcome);
            float knockbackDistance = IsConfirmedHit(outcome) && !protectsMotion && feedback != null ? feedback.knockbackDistance : 0;
            return new CombatHitResult(outcome, damage, point, normal, serial, attack.id, contactTime, feedback,
                parameters.strength, Direction(angle), Direction(attackerAngle), resourceDamage, poiseDamage, broken, suppressed,
                parryStun, knockbackDistance, threatOnly, reason, contactIndex, skipHitReaction,
                CombatImpactMotion.Angle(attack, impactTravel), armor, knockbackDistance > 0 ? feedback.knockbackDuration : 0,
                parrySuccessEffectId);
        }
        static float Attribute(CombatEffectSystem effects, string key) => effects != null && effects.TryGetAttribute(key, out float value) ? value : 1;
        static float Saturate(double value) => double.IsNaN(value) || value <= 0 ? 0 : (float)Math.Min(float.MaxValue, value);
        public static HitFeedbackSnapshot ResolveFeedback(CombatWindow window, HitOutcome outcome)
        {
            var feedback = SelectFeedback(window, outcome);
            return outcome == HitOutcome.Hit && window.hitSoundOverride && feedback != null
                ? feedback.WithSound(window.hitSoundOverride)
                : feedback;
        }

        static HitFeedbackSnapshot SelectFeedback(CombatWindow window, HitOutcome outcome)
        {
            if (window.outcomeFeedbacks != null)
                foreach (var entry in window.outcomeFeedbacks)
                    if (entry != null && entry.outcome == outcome)
                        return entry.compiledFeedback ?? (entry.feedback ? new HitFeedbackSnapshot(entry.feedback) : null);
            if (outcome == HitOutcome.Dodged || outcome == HitOutcome.PerfectDodged) return null;
            return window.compiledFeedback ?? (window.feedback ? new HitFeedbackSnapshot(window.feedback) : null);
        }

        // Both physics actors and the workbench use this commit order. Buff rules observe the resolved
        // contact before either participant changes action; damage/resource/poise can only commit once.
        public static bool Commit(CombatHitResult hit, CombatActionRunner attacker, CombatActionRunner defender,
            Action applyEffects = null, Action<Vector3> knockback = null)
            => Commit(hit, attacker, defender, -hit.normal, applyEffects, knockback);

        internal static bool Commit(CombatHitResult hit, CombatActionRunner attacker, CombatActionRunner defender,
            Vector3 knockbackDirection, Action applyEffects, Action<Vector3> knockback)
        {
            if (defender == null || !defender.RegisterContact(attacker, hit)) return false;
            var victim = defender.Context.Self ?? defender.Effects;
            using (defender.Effects.DeferStateRules(attacker, victim))
            using (attacker != null && !ReferenceEquals(attacker, defender) ? attacker.Effects.DeferStateRules(attacker, victim) : null)
                return CommitRegistered(hit, attacker, defender, knockbackDirection, applyEffects, knockback);
        }

        static bool CommitRegistered(CombatHitResult hit, CombatActionRunner attacker, CombatActionRunner defender,
            Vector3 knockbackDirection, Action applyEffects, Action<Vector3> knockback)
        {
            var sourceAction = attacker?.Current;
            var victimAction = defender.Current;
            defender.States.CommitArmor(hit.armor);
            defender.CommitHitResources(hit);
            // Observe only contacts that passed deduplication. Capture original actions before
            // authored effects and response callbacks can replace either participant.
            if (sourceAction != null && sourceAction.Serial == hit.attackSerial) sourceAction.RecordAttackOutcome(hit.outcome);
            attacker?.RecordCommittedContact(hit, sourceAction, CombatReactionRole.Attacker);
            victimAction?.RecordDefenseOutcome(hit.outcome);
            defender.RecordCommittedContact(hit, victimAction, CombatReactionRole.Defender);
            applyEffects?.Invoke();
            if (hit.outcome == HitOutcome.Parried && attacker != null && !string.IsNullOrEmpty(hit.parrySuccessEffectId))
                defender.ApplyParrySuccessEffect(hit.parrySuccessEffectId, attacker);
            if (IsConfirmedHit(hit.outcome)) defender.Effects.ClearEffectsOnConfirmedHit();
            if (defender.Effects.GetBase(CombatAttributeKeys.Health) > 0 && defender.Current == victimAction && hit.knockbackDistance > 0)
            {
                knockbackDirection.y = 0;
                if (knockbackDirection.sqrMagnitude > .000001f)
                    knockback?.Invoke(knockbackDirection.normalized * hit.knockbackDistance);
            }
            // Poise depletion is resolved after hit effects and before ordinary responses. Knockback and
            // effect callbacks may change actions, but a lethal result still takes precedence.
            bool defenderBrokePoise = defender.TryStartPoiseBreakReaction();
            if (defender.Effects.GetBase(CombatAttributeKeys.Health) <= 0) defender.Stop("生命耗尽");
            else if (!defenderBrokePoise && defender.Current == victimAction) defender.ApplyResponse(CombatReactionRole.Defender, hit);
            if (attacker != null)
            {
                if (!attacker.TryStartPoiseBreakReaction() && attacker.Current == sourceAction)
                    attacker.ApplyResponse(CombatReactionRole.Attacker, hit);
                else if (hit.outcome == HitOutcome.Parried) attacker.Stun(hit.parryAttackerStun);
            }
            if (hit.feedback != null)
            { attacker?.Hitstop(hit.feedback.attackerHitstop); defender.Hitstop(hit.feedback.victimHitstop); }
            return true;
        }
    }
}
