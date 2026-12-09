using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatMotionSource { AuthoredCurve = 0, BakedRootMotion = 1, None = 2 }

    [Serializable]
    public sealed class CombatRootMotionSample
    {
        public float time;
        public Vector3 position;
        // Continuous degrees, so a turn larger than 180 degrees keeps its direction.
        public float yaw;
        public CombatRootMotionSample() { }
        public CombatRootMotionSample(float time, Vector3 position, float yaw)
        { this.time = time; this.position = position; this.yaw = yaw; }
        public CombatRootMotionSample Copy() => (CombatRootMotionSample)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatRootMotionData
    {
        public AnimationClip clip;
        public float clipStart;
        public float duration;
        public int sampleRate = 60;
        public List<CombatRootMotionSample> samples = new List<CombatRootMotionSample>();
        // Version zero is legacy trajectory data. Version one also records whether the
        // Generic pose still contains the same displacement applied to the actor.
        public int poseCompensationVersion;
        public string motionRootPath = "";
        public List<string> poseCompensationPaths = new List<string>();
        // Times are action-relative, but the root pose is absolute in Animator space.
        // Its first position/heading need not be zero when clipStart is nonzero.
        public List<CombatRootMotionSample> poseCompensationSamples = new List<CombatRootMotionSample>();
        public CombatRootMotionData Copy()
        {
            var copy = (CombatRootMotionData)MemberwiseClone();
            copy.samples = samples == null ? null : samples.ConvertAll(sample => sample?.Copy());
            copy.poseCompensationPaths = poseCompensationPaths == null ? null : new List<string>(poseCompensationPaths);
            copy.poseCompensationSamples = poseCompensationSamples == null ? null : poseCompensationSamples.ConvertAll(sample => sample?.Copy());
            return copy;
        }
    }

    public readonly struct CombatMotionPose
    {
        public readonly Vector3 position;
        public readonly float yaw;
        public Quaternion rotation => Quaternion.Euler(0, yaw, 0);
        public CombatMotionPose(Vector3 position, float yaw) { this.position = position; this.yaw = yaw; }
    }

    /// <summary>One trajectory sampler for runtime stepping, scrubbing and authoring previews.</summary>
    public static class CombatMotion
    {
        const float Epsilon = .0001f;
        public static CombatMotionPose Sample(CombatAction action, float time)
        {
            if (action == null || !Finite(time) || !Finite(action.duration) || action.duration <= 0)
                return default;
            time = Mathf.Clamp(time, 0, action.duration);
            if (action.motionSource == CombatMotionSource.None) return default;
            if (action.motionSource == CombatMotionSource.AuthoredCurve)
            {
                float amount = action.movementCurve == null ? time / action.duration :
                    action.movementCurve.Evaluate(time / action.duration) - action.movementCurve.Evaluate(0);
                return new CombatMotionPose(action.displacement * amount, action.turnDegrees * amount);
            }
            var data = action.rootMotion;
            if (action.motionSource != CombatMotionSource.BakedRootMotion || !Matches(action, data) ||
                data.samples == null || data.samples.Count < 2) return default;
            return SamplePoints(data.samples, time);
        }

        internal static CombatMotionPose SamplePoseCompensation(CombatRootMotionData data, float time)
            => data == null || !Finite(time) ? default : SamplePoints(data.poseCompensationSamples, time);

        internal static CombatMotionPose SampleLocomotion(CombatRootMotionData data, float time, bool looping)
        {
            if (data == null || !Finite(time) || data.duration <= 0) return default;
            if (!looping) return SamplePoints(data.samples, Mathf.Clamp(time, 0, data.duration));
            int cycles = Mathf.Max(0, Mathf.FloorToInt(time / data.duration));
            var end = SamplePoints(data.samples, data.duration);
            var pose = SamplePoints(data.samples, Mathf.Repeat(time, data.duration));
            Vector3 offset;
            float angle = end.yaw * Mathf.Deg2Rad;
            if (Mathf.Abs(Mathf.Sin(angle * .5f)) < .00001f)
                offset = end.position * cycles;
            else
            {
                float amplitude = Mathf.Sin(cycles * angle * .5f) / Mathf.Sin(angle * .5f);
                offset = Quaternion.Euler(0, (cycles - 1) * end.yaw * .5f, 0) * end.position * amplitude;
                offset.y = end.position.y * cycles;
            }
            return new CombatMotionPose(offset + Quaternion.Euler(0, cycles * end.yaw, 0) * pose.position,
                cycles * end.yaw + pose.yaw);
        }

        static CombatMotionPose SamplePoints(List<CombatRootMotionSample> samples, float time)
        {
            if (samples == null || samples.Count < 2) return default;
            if (samples[0] == null || samples[samples.Count - 1] == null) return default;
            if (time <= samples[0].time) return Pose(samples[0]);
            if (time >= samples[samples.Count - 1].time) return Pose(samples[samples.Count - 1]);
            int lo = 0, hi = samples.Count - 1;
            while (hi - lo > 1)
            {
                int middle = (hi + lo) / 2;
                if (samples[middle] == null) return default;
                if (samples[middle].time <= time) lo = middle; else hi = middle;
            }
            var left = samples[lo]; var right = samples[hi];
            if (left == null || right == null || right.time <= left.time) return default;
            float t = Mathf.Clamp01((time - left.time) / (right.time - left.time));
            return new CombatMotionPose(Vector3.LerpUnclamped(left.position, right.position, t),
                Mathf.LerpUnclamped(left.yaw, right.yaw, t));
        }

        public static void SampleDelta(CombatAction action, float oldTime, float nextTime,
            out Vector3 delta, out float turn)
        {
            var oldPose = Sample(action, oldTime); var nextPose = Sample(action, nextTime);
            // The actor will apply its current world heading. Undo the trajectory heading
            // already accumulated at oldTime, otherwise a turn bends the path twice.
            delta = Quaternion.Inverse(oldPose.rotation) * (nextPose.position - oldPose.position);
            turn = nextPose.yaw - oldPose.yaw;
        }

        public static CombatMotionPose[] SampleTrajectory(CombatAction action, int segments = 60)
        {
            segments = Mathf.Clamp(segments, 1, 4096);
            var result = new CombatMotionPose[segments + 1];
            for (int i = 0; i <= segments; i++) result[i] = Sample(action, (action?.duration ?? 0) * i / segments);
            return result;
        }

        public static void Validate(CombatAction action, List<string> errors, string prefix = "")
        {
            if (errors == null) throw new ArgumentNullException(nameof(errors));
            if (action == null) { errors.Add(prefix + "动作不存在"); return; }
            if (!Enum.IsDefined(typeof(CombatMotionSource), action.motionSource))
            { errors.Add(prefix + "位移来源无效"); return; }
            if (action.motionSource != CombatMotionSource.BakedRootMotion) return;
            var data = action.rootMotion;
            if (data == null) { errors.Add(prefix + "尚未烘焙动画根运动"); return; }
            if (!action.clip || !Matches(action, data)) errors.Add(prefix + "根运动数据已过期，请按当前动画与裁剪范围重新烘焙");
            if (data.sampleRate < 1 || data.sampleRate > 240) errors.Add(prefix + "根运动采样率应在 1～240 之间");
            if (data.samples == null || data.samples.Count < 2)
            { errors.Add(prefix + "根运动至少需要两个采样点"); return; }
            float previous = -1;
            bool invalid = false;
            foreach (var sample in data.samples)
            {
                if (sample == null || !Finite(sample.time) || !Finite(sample.position) || !Finite(sample.yaw) ||
                    sample.time < 0 || sample.time > action.duration + Epsilon || sample.time <= previous)
                { invalid = true; break; }
                previous = sample.time;
            }
            if (invalid) errors.Add(prefix + "根运动采样存在非有限数值、越界或时间顺序错误");
            var first = data.samples[0]; var last = data.samples[data.samples.Count - 1];
            if (first == null || last == null || Mathf.Abs(first.time) > Epsilon ||
                Mathf.Abs(last.time - action.duration) > Epsilon || first.position.sqrMagnitude > Epsilon * Epsilon ||
                Mathf.Abs(first.yaw) > Epsilon)
                errors.Add(prefix + "根运动必须从零位移与零转向开始，并覆盖动作完整时长");
            if (data.poseCompensationVersion != 0 && !TryValidatePoseCompensation(action, out string reason))
                errors.Add(prefix + reason);
        }

        /// <summary>Checks optional Generic pose metadata; legacy trajectories remain valid.</summary>
        public static bool TryValidatePoseCompensation(CombatAction action, out string reason)
        {
            reason = "";
            var data = action?.rootMotion;
            if (!Matches(action, data)) { reason = "根运动姿态校正数据已过期，请重新烘焙"; return false; }
            if (data.poseCompensationVersion == 0) return true;
            if (data.poseCompensationVersion != 1) { reason = "根运动姿态校正数据版本不受支持，请重新烘焙"; return false; }
            if (!action.clip || action.clip.humanMotion) { reason = "根运动姿态校正仅适用于 Generic 动画"; return false; }
            bool hasPaths = data.poseCompensationPaths != null && data.poseCompensationPaths.Count > 0;
            bool hasSamples = data.poseCompensationSamples != null && data.poseCompensationSamples.Count > 0;
            // An explicitly reviewed clip may already be in place and need no correction.
            if (!hasPaths && !hasSamples) return true;
            if (!hasPaths || !hasSamples) { reason = "根运动姿态校正路径与采样不完整，请重新烘焙"; return false; }
            if (string.IsNullOrEmpty(data.motionRootPath)) { reason = "根运动姿态校正缺少运动根路径，请重新烘焙"; return false; }
            var unique = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in data.poseCompensationPaths)
                if (string.IsNullOrEmpty(path) || path.IndexOf('/') >= 0 || !unique.Add(path))
                { reason = "根运动姿态校正路径必须是不重复的骨架顶层分支，请重新烘焙"; return false; }
            var points = data.poseCompensationSamples;
            if (points.Count < 2) { reason = "根运动姿态校正至少需要两个采样点"; return false; }
            float previous = -1;
            foreach (var point in points)
            {
                if (point == null || !Finite(point.time) || !Finite(point.position) || !Finite(point.yaw) ||
                    Mathf.Abs(point.position.y) > Epsilon || point.time < 0 || point.time > action.duration + Epsilon || point.time <= previous)
                { reason = "根运动姿态校正采样存在非有限数值、越界、非平面位移或时间顺序错误"; return false; }
                previous = point.time;
            }
            if (Mathf.Abs(points[0].time) > Epsilon || Mathf.Abs(points[points.Count - 1].time - action.duration) > Epsilon)
            { reason = "根运动姿态校正必须覆盖动作完整时长"; return false; }
            return true;
        }

        public static bool Matches(CombatAction action, CombatRootMotionData data) => action != null && data != null &&
            data.clip == action.clip && Finite(data.clipStart) && Finite(data.duration) &&
            Mathf.Abs(data.clipStart - action.clipStart) <= Epsilon && Mathf.Abs(data.duration - action.duration) <= Epsilon;
        static CombatMotionPose Pose(CombatRootMotionSample sample) => new CombatMotionPose(sample.position, sample.yaw);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
