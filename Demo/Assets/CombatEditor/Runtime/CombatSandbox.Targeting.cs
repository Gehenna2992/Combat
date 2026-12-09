using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatSandbox
    {
        void ConfigureTargeting(Actor source, Actor victim, CombatActionSet set, int victimId)
        {
            source.victimId = victimId;
            source.targetSelection = set.targetSelection?.Copy() ?? new CombatTargetSelectionSettings();
            source.targetingAvailable = source.targetSelection.enabled;
            source.runner.Started += start => BeginSandboxTracking(source, victim, start.instance);
            RefreshSandboxTarget(source, victim);
        }

        static void SelectSandboxTarget(Actor source, Actor victim)
        {
            if (!source.targetSelection.enabled)
            { source.currentTarget = null; source.targetSelectionReason = "自动选敌未启用，保持原动作轨迹"; return; }
            var candidate = new CombatTargetCandidate(source.victimId, victim.position, victim.health > 0,
                source.targetVisibility?.Invoke(victim) ?? true);
            var result = CombatTargeting.Select(source.targetSelection, source.position, source.rotation,
                source.rotation * CombatTargeting.Direction(source.runner.Inputs.Direction), new[] { candidate },
                source.currentTarget == victim ? source.victimId : 0, out var reason);
            source.currentTarget = result.HasValue ? victim : null;
            source.targetSelectionReason = reason;
            source.runner.Context.Target = source.currentTarget;
        }

        static void RefreshSandboxTarget(Actor source, Actor victim)
        {
            if (!source.targetingAvailable || source.runner.Current != null) return;
            SelectSandboxTarget(source, victim);
        }

        static void BeginSandboxTracking(Actor source, Actor victim, CombatActionInstance instance)
        {
            source.trackingInstance = instance;
            source.trackingDiagnosticReason = null;
            source.trackingSession.Reset(instance.Time);
            if (instance.IsReaction) return;
            if (source.targetSelection.enabled || instance.Definition.tracking?.enabled == true) SelectSandboxTarget(source, victim);
            if (instance.Definition.tracking?.enabled != true) return;
            source.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Movement, instance, "tracking",
                "攻击追踪：" + source.targetSelectionReason + (source.currentTarget != null ? "；追踪试打目标" : "；保持原动作轨迹"));
        }

        static void ApplyMotionWithTracking(Actor source, Actor victim, CombatActionInstance instance, Vector3 delta, float turn)
        {
            Vector3 world = source.rotation * delta;
            var settings = instance.Definition.tracking;
            if (settings?.enabled == true && !instance.IsReaction)
            {
                if (source.trackingInstance != instance) BeginSandboxTracking(source, victim, instance);
                float previous = source.runner.MotionSampleStart;
                source.trackingSession.SetSampleTime(previous);
                float seconds = source.runner.MotionSampleDelta;
                Vector3? targetPosition = null;
                var chosen = source.currentTarget;
                if (chosen != null && chosen.health > 0)
                {
                    Vector3 offset = chosen.position - source.position;
                    float height = Mathf.Abs(offset.y); offset.y = 0;
                    if (height <= source.targetSelection.height && offset.sqrMagnitude <= source.targetSelection.distance * source.targetSelection.distance &&
                        (!source.targetSelection.requireLineOfSight || (source.targetVisibility?.Invoke(chosen) ?? true))) targetPosition = chosen.position;
                }
                source.targetSelectionReason = targetPosition.HasValue ? "保持本动作选定的目标" :
                    chosen == null ? "没有符合选敌限制的目标，保持原动作轨迹" :
                    chosen.health <= 0 ? "本动作目标已死亡，停止追踪" : "本动作目标已越距、越高或被遮挡，停止追踪";
                bool active = seconds > 0 && instance.Time > settings.start && previous < settings.end;
                if (targetPosition.HasValue && active)
                    world = CombatTrackingSession.ClampApproach(settings, source.position, targetPosition.Value, world);
                source.trackingSession.Update(settings, instance.Time, seconds, source.position + world,
                    source.rotation * Quaternion.Euler(0, turn, 0), targetPosition, out var correction, out float yaw);
                world += correction; turn += yaw;
                string reason = source.targetSelectionReason + "；" + source.trackingSession.Reason;
                if (source.trackingDiagnosticReason != reason)
                {
                    source.trackingDiagnosticReason = reason;
                    source.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Movement, instance, "tracking", "攻击追踪：" + reason);
                }
            }
            source.position += world;
            source.rotation *= Quaternion.Euler(0, turn, 0);
        }
    }
}
