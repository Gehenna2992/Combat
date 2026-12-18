using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatImpactDirection { Automatic, Horizontal, Vertical, Custom, Prefab }

    // Track the centre in actor space so locomotion and target tracking do not tilt
    // the slash. These samples never participate in collision or sweep queries.
    public sealed class CombatImpactMotion
    {
        readonly Dictionary<(string windowId, string branchId), (float time, Vector3 center)> samples =
            new Dictionary<(string windowId, string branchId), (float time, Vector3 center)>();
        CombatActionInstance owner;
        int loops;

        void Begin(CombatActionInstance instance)
        {
            if (owner == instance && loops == instance.SustainLoops) return;
            owner = instance;
            loops = instance.SustainLoops;
            samples.Clear();
        }

        static bool Tracks(CombatWindow window) =>
            window.impactDirection == CombatImpactDirection.Automatic &&
            window.detection != null && window.detection.attachment != CombatEffectAttachment.ActorRoot;

        // Called before advancing the animation. A window may hit on its very first
        // sample, even with sweep disabled. Keep a short lead-in for split frames.
        public void BeforeMotion(CombatActionInstance instance, float previous, Transform root, Animator animator)
        {
            Begin(instance);
            foreach (var window in instance.Definition.windows)
            {
                if (window.kind != CombatWindowKind.Hit || previous >= window.end || instance.Time < window.start - 1f / 60f) continue;
                if (instance.resolvedHitWindows.TryGetValue(window.id, out var resolved))
                {
                    if (resolved != null) Capture(resolved);
                    continue;
                }
                if (!window.requireBuffBranch) Capture(window);
                // Branch selection occurs after motion and presentation. Save each possible lead-in pose.
                if (window.buffBranches != null)
                    foreach (var branch in window.buffBranches)
                        if (branch?.enabled == true) Capture(window.ApplyBranch(branch));
            }

            void Capture(CombatWindow window)
            {
                if (!Tracks(window)) return;
                var key = (window.id, window.resolvedBuffBranchId);
                // Normal playback already saved the previous pose in Sample. A transition
                // can also enter midway through the hit window with no previous pose.
                if (samples.TryGetValue(key, out var last) &&
                    (last.time == previous || (instance.Time - previous < .003f &&
                        last.time < previous && instance.Time - last.time <= .035f))) return;
                if (CombatHitGeometry.TryResolve(root, animator, window, out var pose, out _))
                    samples[key] = (previous, Quaternion.Inverse(root.rotation) * (pose.center - root.position));
                else samples.Remove(key);
            }
        }

        public Vector3 Sample(CombatActionInstance instance, CombatWindow window, CombatHitPose pose,
            Vector3 position, Quaternion rotation)
        {
            if (!Tracks(window)) return default;
            Begin(instance);
            var center = Quaternion.Inverse(rotation) * (pose.center - position);
            var key = (window.id, window.resolvedBuffBranchId);
            bool found = samples.TryGetValue(key, out var last);
            samples[key] = (instance.Time, center);
            return found && instance.Time > last.time ? center - last.center : default;
        }

        public static float? Angle(CombatWindow window, Vector3 travel)
        {
            switch (window.impactDirection)
            {
                case CombatImpactDirection.Horizontal: return 0;
                case CombatImpactDirection.Vertical: return 90;
                case CombatImpactDirection.Custom:
                    return CombatValidation.Finite(window.impactAngle) ? Mathf.Clamp(window.impactAngle, -90, 90) : (float?)null;
                case CombatImpactDirection.Automatic: break;
                default: return null;
            }

            // Use the attacker's lateral/vertical plane. A streak is an axis, so
            // moving along it in reverse must give exactly the same screen angle.
            float x = Mathf.Abs(travel.x), y = Mathf.Abs(travel.y);
            if (!CombatValidation.Finite(x + y) || x * x + y * y < .000001f) return null;
            const float snap = .41421356f; // tan(22.5 degrees)
            if (y <= x * snap) return 0;
            if (x <= y * snap) return 90;
            return Mathf.Atan2(y, x) * Mathf.Rad2Deg * Mathf.Sign(travel.x * travel.y);
        }
    }
}
