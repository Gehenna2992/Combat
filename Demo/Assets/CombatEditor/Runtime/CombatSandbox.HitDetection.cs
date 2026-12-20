using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatSandbox
    {
        void SampleHit(Actor source, Actor victim, int victimId, CombatActionInstance instance, CombatWindow window, CombatHitHistory history)
        {
            if (source.runner.Current != instance || victim.health <= 0 || source.health <= 0) return;
            CombatHitPose? resolved;
            string resolveReason = "未能解析命中挂点，请绑定可预览的角色模型与挂点";
            if (source.hitPoseProvider != null) resolved = source.hitPoseProvider(window);
            else if (window.detection == null || window.detection.attachment == CombatEffectAttachment.ActorRoot)
                resolved = CombatHitGeometry.TryPose(window, source.position, source.rotation, out var rootPose, out resolveReason) ? rootPose : (CombatHitPose?)null;
            else resolved = null;
            if (resolved.HasValue && !CombatHitGeometry.IsValidPose(resolved.Value, out resolveReason)) resolved = null;
            if (!resolved.HasValue)
            {
                history.Reject(instance, window.id);
                if (history.WarnOnce(instance, window.id + ":mount"))
                {
                    source.runner.Log("试打命中检测已跳过：「" + window.displayName + "」；" + resolveReason + "。");
                    source.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Hit, instance, window.id,
                        "试打命中检测失败：" + resolveReason + "；该窗口本次采样未执行命中检测。", CombatRuntimeDiagnosticSeverity.Warning);
                }
                return;
            }
            var impactTravel = source.impactMotion.Sample(instance, window, resolved.Value, source.position, source.rotation);
            var poses = history.SamplePoses(instance, window, resolved.Value);
            bool actual = false, threat = false;
            Vector3 point = default, normal = default;
            float padding = CombatHitResolver.ThreatRadius(victim.runner);
            foreach (var pose in poses)
            {
                if (CombatHitGeometry.TryContactCapsule(pose, victim.position, 0, out var hitPoint, out var hitNormal))
                { actual = true; point = hitPoint; normal = hitNormal; break; }
                if (padding > 0 && !threat && CombatHitGeometry.TryContactCapsule(pose, victim.position, padding, out hitPoint, out hitNormal))
                { threat = true; point = hitPoint; normal = hitNormal; }
            }
            if (!actual && !threat) return;
            if (!instance.RegisterHit(window.id, victimId, window.detection?.repeatInterval ?? 0)) return;
            Vector3 towardVictim = victim.position - source.position;
            float incomingAngle = CombatHitResolver.IncomingAngle(victim.rotation, -towardVictim);
            float attackerAngle = CombatHitResolver.IncomingAngle(source.rotation, towardVictim);
            Vector3 knockbackDirection = CombatHitResolver.KnockbackDirection(towardVictim, source.rotation * Vector3.forward);
            float multiplier = source.runner.AbilityDamageMultiplier(instance, window, victim);
            if (source.runner.Current != instance || source.health <= 0) return;
            var result = CombatHitResolver.Resolve(window, source.runner, victim.runner, incomingAngle, point, normal,
                instance.Serial, source.runner.InputTime, multiplier, !actual, attackerAngle, instance.HitIndex(window.id, victimId), impactTravel);
            if (!CombatHitResolver.Commit(result, source.runner, victim.runner, knockbackDirection,
                () => source.runner.ApplyHitEffects(instance, window, victim, result),
                displacement => victim.knockback.Apply(result, displacement, result.contactTime, delta => victim.position += delta))) return;
            if (victim.health <= 0) victim.knockback.Clear();
            LastHit = result; contacts.Add(result); if (contacts.Count > 200) contacts.RemoveAt(0);
            source.runner.Log(CombatText.Outcome(result.outcome) + "：伤害 " + result.damage + "，窗口 " + window.displayName + "；" + result.reason);
            Contact?.Invoke(result);
            ResolvedContact?.Invoke(source, victim, result);
        }
    }
}
