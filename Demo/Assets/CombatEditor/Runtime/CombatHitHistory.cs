using System.Collections.Generic;

namespace CombatEditor
{
    // Do not join unrelated action instances, loop rewinds or inactive intervals into a weapon sweep.
    internal sealed class CombatHitHistory
    {
        readonly struct Sample
        {
            public readonly CombatHitPose pose;
            public readonly float time;
            public readonly int loops;
            public Sample(CombatActionInstance instance, CombatHitPose pose)
            { this.pose = pose; time = instance.Time; loops = instance.SustainLoops; }
        }
        CombatActionInstance owner;
        readonly Dictionary<string, Sample> samples = new Dictionary<string, Sample>();
        readonly HashSet<string> warnings = new HashSet<string>();
        public void Reset(CombatActionInstance instance)
        {
            if (ReferenceEquals(owner, instance)) return;
            owner = instance; samples.Clear(); warnings.Clear();
        }
        public bool WarnOnce(CombatActionInstance instance, string key)
        { Reset(instance); return warnings.Add(key); }
        public void Reject(CombatActionInstance instance, string windowId)
        { Reset(instance); samples.Remove(windowId); }
        public List<CombatHitPose> SamplePoses(CombatActionInstance instance, CombatWindow window, CombatHitPose current)
        {
            Reset(instance);
            var poses = new List<CombatHitPose>();
            var settings = window.detection;
            if (settings?.sweep == true && samples.TryGetValue(window.id, out var previous) &&
                previous.time >= window.start && previous.time < window.end && instance.Time >= previous.time &&
                previous.loops == instance.SustainLoops)
                poses.AddRange(CombatHitGeometry.SweepSamples(previous.pose, current, settings.maxSweepDistance));
            else poses.Add(current);
            samples[window.id] = new Sample(instance, current);
            return poses;
        }
    }
}
