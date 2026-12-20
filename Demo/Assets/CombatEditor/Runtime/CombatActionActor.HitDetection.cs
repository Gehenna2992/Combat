using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionActor
    {
        readonly struct HitContact
        {
            public readonly Vector3 point, normal;
            public readonly bool actual;
            public HitContact(Vector3 point, Vector3 normal, bool actual)
            { this.point = point; this.normal = normal; this.actual = actual; }
        }
        const int MaximumHitQueryCapacity = 2048;
        Collider[] hitOverlaps = new Collider[128];
        RaycastHit[] hitCasts = new RaycastHit[128];
        readonly CombatImpactMotion impactMotion = new CombatImpactMotion();
        readonly CombatHitHistory hitHistory = new CombatHitHistory();

        void QueryHit(CombatActionInstance instance, CombatWindow window)
        {
            var sourceRunner = Runner;
            if (sourceRunner?.Current != instance || health <= 0 || !IsDeployed) return;
            // Sample the current clip time before resolving bone/weapon mounts. Zero delta does not
            // advance the controller or the frame's blend clock, which Update evaluates normally.
            if (window.detection != null && window.detection.attachment != CombatEffectAttachment.ActorRoot)
                animationDriver?.Evaluate(0, instance);
            if (!CombatHitGeometry.TryResolve(transform, animator, window, out var pose, out var reason))
            {
                hitHistory.Reject(instance, window.id);
                if (hitHistory.WarnOnce(instance, window.id + ":mount"))
                {
                    sourceRunner.Log("命中检测已跳过：「" + window.displayName + "」；" + reason + "。");
                    sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Hit, instance, window.id,
                        "命中挂点解析失败：" + reason + "；该窗口本次采样未执行命中检测。", CombatRuntimeDiagnosticSeverity.Warning);
                }
                return;
            }
            Physics.SyncTransforms();
            var impactTravel = impactMotion.Sample(instance, window, pose, transform.position, transform.rotation);
            var poses = hitHistory.SamplePoses(instance, window, pose);
            var contacts = new Dictionary<CombatActionActor, HitContact>();
            float threatPadding = 0;
            foreach (var actor in activeActors)
                if (actor && actor != this && actor.IsDeployed && CombatOpponent(actor)) threatPadding = Mathf.Max(threatPadding, CombatHitResolver.ThreatRadius(actor.Runner));
            CollectHitContacts(poses, 0, true, contacts, instance, window);
            if (threatPadding > 0) CollectHitContacts(poses, threatPadding, false, contacts, instance, window);
            // Resolve all shapes before callbacks: a multi-collider actor is hit once, and actual
            // contact always takes precedence over its expanded perfect-dodge threat range.
            foreach (var entry in contacts)
            {
                if (Runner != sourceRunner || sourceRunner.Current != instance || health <= 0 || !IsDeployed) break;
                var victim = entry.Key; var contact = entry.Value;
                if (!victim || !victim.isActiveAndEnabled || !victim.IsDeployed || !CombatOpponent(victim) || victim.Runner == null || victim.health <= 0) continue;
                if (!contact.actual)
                {
                    if (!CombatHitResolver.CanPerfectDodgeThreat(victim.Runner)) continue;
                    var verified = new Dictionary<CombatActionActor, HitContact>();
                    CollectHitContacts(poses, CombatHitResolver.ThreatRadius(victim.Runner), false, verified, instance, window, victim);
                    if (!verified.TryGetValue(victim, out contact)) continue;
                }
                int id = victim.GetInstanceID();
                if (!instance.RegisterHit(window.id, id, window.detection?.repeatInterval ?? 0)) continue;
                Vector3 towardVictim = victim.transform.position - transform.position;
                float incomingAngle = CombatHitResolver.IncomingAngle(victim.transform.rotation, -towardVictim);
                float attackerAngle = CombatHitResolver.IncomingAngle(transform.rotation, towardVictim);
                Vector3 knockbackDirection = CombatHitResolver.KnockbackDirection(towardVictim, transform.forward);
                float multiplier = sourceRunner.AbilityDamageMultiplier(instance, window, victim);
                if (Runner != sourceRunner || sourceRunner.Current != instance || health <= 0) break;
                var result = CombatHitResolver.Resolve(window, sourceRunner, victim.Runner, incomingAngle, contact.point, contact.normal,
                    instance.Serial, sourceRunner.InputTime, multiplier, !contact.actual, attackerAngle, instance.HitIndex(window.id, id), impactTravel);
                // Capture the contact before Receive can move the victim or start a reaction.
                var placement = victim.ResolveImpact(result);
                if (!victim.Receive(result, sourceRunner, knockbackDirection, () => sourceRunner.ApplyHitEffects(instance, window, victim, result),
                    SimulationTime)) continue;
                sourceRunner.Log("命中判定：" + CombatText.Outcome(result.outcome) + "，伤害 " + result.damage + "；" + result.reason);
                ApplyFeedback(victim, result, placement, sourceRunner, instance);
            }
        }

        void CollectHitContacts(List<CombatHitPose> poses, float padding, bool actual,
            Dictionary<CombatActionActor, HitContact> contacts, CombatActionInstance instance, CombatWindow window, CombatActionActor only = null)
        {
            for (int sample = 0; sample < poses.Count; sample++)
            {
                var pose = poses[sample];
                int count = QueryHitOverlap(pose, padding, instance, window);
                for (int i = 0; i < count; i++)
                {
                    var collider = hitOverlaps[i]; if (!collider) continue;
                    var victim = collider.GetComponentInParent<CombatActionActor>();
                    if (!AcceptHitCandidate(victim, only)) continue;
                    if (!actual && pose.shape == CombatHitShape.Box)
                    {
                        if (CombatHitGeometry.TryContactCollider(pose, collider, padding, out var threatPoint, out var threatNormal))
                            StoreHitContact(contacts, victim, new HitContact(threatPoint, threatNormal, false));
                        continue;
                    }
                    Vector3 surface = CombatHitGeometry.ClosestPoint(pose, collider.ClosestPoint(pose.center));
                    Vector3 point = collider.ClosestPoint(surface), normal = surface - point;
                    if (normal.sqrMagnitude < .000001f) normal = pose.center - point;
                    if (normal.sqrMagnitude < .000001f) normal = -transform.forward;
                    StoreHitContact(contacts, victim, new HitContact(point, normal.normalized, actual));
                }
                if (sample == 0) continue;
                count = QueryHitCast(poses[sample - 1], pose, padding, instance, window);
                for (int i = 0; i < count; i++)
                {
                    var hit = hitCasts[i]; if (!hit.collider) continue;
                    var victim = hit.collider.GetComponentInParent<CombatActionActor>();
                    if (!AcceptHitCandidate(victim, only)) continue;
                    if (!actual && pose.shape == CombatHitShape.Box) continue;
                    var normal = hit.normal.sqrMagnitude > .000001f ? hit.normal : -transform.forward;
                    StoreHitContact(contacts, victim, new HitContact(hit.point, normal, actual));
                }
            }
        }
        bool AcceptHitCandidate(CombatActionActor victim, CombatActionActor only)
            => victim && victim != this && (!only || victim == only) && victim.isActiveAndEnabled && victim.IsDeployed && CombatOpponent(victim) && victim.Runner != null && victim.health > 0;
        static void StoreHitContact(Dictionary<CombatActionActor, HitContact> contacts, CombatActionActor victim, HitContact contact)
        { if (!contacts.TryGetValue(victim, out var old) || !old.actual && contact.actual) contacts[victim] = contact; }
        int QueryHitOverlap(CombatHitPose pose, float padding, CombatActionInstance instance, CombatWindow window)
        {
            int count;
            while ((count = CombatHitGeometry.Query(pose, hitOverlaps, hitLayers, padding)) == hitOverlaps.Length && hitOverlaps.Length < MaximumHitQueryCapacity)
                Array.Resize(ref hitOverlaps, Math.Min(MaximumHitQueryCapacity, hitOverlaps.Length * 2));
            if (count == hitOverlaps.Length) ReportHitCapacity(instance, window);
            return count;
        }
        int QueryHitCast(CombatHitPose previous, CombatHitPose current, float padding, CombatActionInstance instance, CombatWindow window)
        {
            int count;
            while ((count = CombatHitGeometry.Cast(previous, current, hitCasts, hitLayers, padding)) == hitCasts.Length && hitCasts.Length < MaximumHitQueryCapacity)
                Array.Resize(ref hitCasts, Math.Min(MaximumHitQueryCapacity, hitCasts.Length * 2));
            if (count == hitCasts.Length) ReportHitCapacity(instance, window);
            return count;
        }
        void ReportHitCapacity(CombatActionInstance instance, CombatWindow window)
        {
            if (hitHistory.WarnOnce(instance, window.id + ":capacity"))
            {
                Runner?.Log("命中查询达到 " + MaximumHitQueryCapacity + " 个碰撞体上限，部分目标可能未被检测；请缩小命中检测层或范围。");
                Runner?.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Hit, instance, window.id,
                    "命中查询达到碰撞体容量上限：" + MaximumHitQueryCapacity + "；请缩小检测层或范围。", CombatRuntimeDiagnosticSeverity.Warning);
            }
        }

        static void DrawHitGizmo(CombatHitPose pose)
        {
            var matrix = Gizmos.matrix; var color = Gizmos.color;
            Gizmos.color = new Color(1, .3f, .2f);
            if (pose.shape == CombatHitShape.Box)
            { Gizmos.matrix = Matrix4x4.TRS(pose.center, pose.rotation, Vector3.one); Gizmos.DrawWireCube(Vector3.zero, pose.size); }
            else if (pose.shape == CombatHitShape.Capsule)
            {
                Gizmos.DrawWireSphere(pose.PointA, pose.radius); Gizmos.DrawWireSphere(pose.PointB, pose.radius);
                foreach (var direction in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
                { var offset = pose.rotation * direction * pose.radius; Gizmos.DrawLine(pose.PointA + offset, pose.PointB + offset); }
            }
            else Gizmos.DrawWireSphere(pose.center, pose.radius);
            Gizmos.matrix = matrix; Gizmos.color = color;
        }
    }
}
