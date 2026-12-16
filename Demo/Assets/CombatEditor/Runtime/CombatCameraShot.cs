using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatCameraKeyInterpolation { Smooth, Linear, Hold, Orbit }

    [Serializable]
    public sealed class CombatCameraKeyframe
    {
        public string id = Guid.NewGuid().ToString("N");
        public float normalizedTime;
        public bool useGameplayCamera;
        public Vector3 offset = CombatCameraShot.DefaultOffset;
        public Vector3 lookAtOffset = CombatCameraShot.DefaultLookAt;
        public float fieldOfView = 40;
        public CombatCameraKeyInterpolation interpolation;

        public CombatCameraKeyframe Copy() => (CombatCameraKeyframe)MemberwiseClone();

        internal bool HasValidTime() => CombatValidation.Finite(normalizedTime) && normalizedTime >= 0 && normalizedTime <= 1;
        internal bool HasValidInterpolation() => (int)interpolation >= 0 && (int)interpolation <= (int)CombatCameraKeyInterpolation.Orbit;
        internal bool HasValidFraming() => useGameplayCamera || CombatCameraShot.IsValidFraming(offset, lookAtOffset, fieldOfView);
    }

    [Serializable]
    public sealed class CombatCameraShot
    {
        public const float KeyTimeTolerance = .00001f;
        const float MinimumLookDistanceSquared = .0001f;
        internal static readonly Vector3 DefaultOffset = new Vector3(.4f, 1.6f, 2.5f);
        internal static readonly Vector3 DefaultLookAt = new Vector3(0, 1.3f, 0);

        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "演出镜头";
        public float startTime;
        public float endTime = .8f;
        public float blendIn = .25f;
        public float blendOut = .3f;
        public float fieldOfView = 40;
        public bool useGameplayCamera;
        public Vector3 offset = DefaultOffset;
        public Vector3 lookAtOffset = DefaultLookAt;
        public List<CombatCameraKeyframe> keyframes = new List<CombatCameraKeyframe>();

        // Runtime supplies the follow camera before shot composition and shake. The editor
        // can sample the same track from the profile without a running camera controller.
        public readonly struct GameplayView
        {
            public readonly Vector3 Offset, LookAt;
            public readonly float FieldOfView;

            public GameplayView(Vector3 offset, Vector3 lookAt, float fieldOfView)
            {
                Offset = offset;
                LookAt = lookAt;
                FieldOfView = fieldOfView;
            }

            public static GameplayView Preview(CombatCameraProfile profile)
            {
                var pivot = Vector3.up * (profile ? profile.targetHeight : 1.2f)
                    + Vector3.right * (profile ? profile.shoulderOffset : 0);
                var forward = Quaternion.Euler(profile ? profile.initialPitch : 22, 0, 0) * Vector3.forward;
                return new GameplayView(pivot - forward * (profile ? profile.distance : 5.5f),
                    pivot, profile ? profile.fieldOfView : 50);
            }
        }

        public CombatCameraShot Copy()
        {
            var copy = (CombatCameraShot)MemberwiseClone();
            copy.keyframes = keyframes?.ConvertAll(key => key?.Copy()) ?? new List<CombatCameraKeyframe>();
            return copy;
        }

        public static CombatCameraShot FindAt(CombatAction action, float time)
        {
            if (action?.cameraShots == null) return null;
            CombatCameraShot selected = null;
            foreach (var shot in action.cameraShots)
            {
                if (shot == null || !(shot.startTime <= time && time < shot.endTime)
                    || !CombatValidation.Finite(shot.blendIn) || shot.blendIn < 0
                    || !CombatValidation.Finite(shot.blendOut) || shot.blendOut < 0 || !shot.HasValidFraming()) continue;
                if (selected == null || shot.startTime > selected.startTime) selected = shot;
            }
            return selected;
        }

        public bool TryGetPose(Transform anchor, out Vector3 position, out Quaternion rotation)
            => TryGetPose(anchor, startTime, out position, out rotation, out _);

        public bool TryGetPose(Transform anchor, float actionTime, out Vector3 position, out Quaternion rotation, out float sampledFieldOfView)
            => TryGetPose(anchor, actionTime, out position, out rotation, out sampledFieldOfView, null);

        public bool TryGetPose(Transform anchor, float actionTime, out Vector3 position, out Quaternion rotation, out float sampledFieldOfView,
            GameplayView? gameplay, GameplayView? entry = null)
        {
            position = default;
            rotation = Quaternion.identity;
            sampledFieldOfView = fieldOfView;
            if (!anchor || !TrySample(actionTime, out var sampledOffset, out var sampledLookAt, out sampledFieldOfView, gameplay, entry)) return false;

            Quaternion facing = AnchorFacing(anchor);
            position = anchor.position + facing * sampledOffset;
            // Compute direction locally to avoid cancellation when the actor is far from the origin.
            rotation = facing * Quaternion.LookRotation(sampledLookAt - sampledOffset, Vector3.up);
            return true;
        }

        public static Quaternion AnchorFacing(Transform anchor)
        {
            if (!anchor) return Quaternion.identity;
            Vector3 forward = Vector3.ProjectOnPlane(anchor.forward, Vector3.up);
            return forward.sqrMagnitude > .000001f
                ? Quaternion.LookRotation(forward, Vector3.up)
                : Quaternion.Euler(0, anchor.eulerAngles.y, 0);
        }

        /// <summary>按动作秒数采样镜头。首帧默认使用区间的原构图，显式零帧可覆盖它。</summary>
        public bool TrySample(float actionTime, out Vector3 sampledOffset, out Vector3 sampledLookAt, out float sampledFieldOfView)
            => TrySample(actionTime, out sampledOffset, out sampledLookAt, out sampledFieldOfView, null);

        public bool TrySample(float actionTime, out Vector3 sampledOffset, out Vector3 sampledLookAt, out float sampledFieldOfView,
            GameplayView? gameplay, GameplayView? entry = null)
        {
            var start = useGameplayCamera ? entry ?? gameplay ?? GameplayView.Preview(null)
                : new GameplayView(offset, lookAtOffset, fieldOfView);
            sampledOffset = start.Offset;
            sampledLookAt = start.LookAt;
            sampledFieldOfView = start.FieldOfView;
            if (!CombatValidation.Finite(actionTime)) return false;
            if (keyframes == null || keyframes.Count == 0) return IsValidFraming(sampledOffset, sampledLookAt, sampledFieldOfView);
            if (!CombatValidation.Finite(startTime) || !CombatValidation.Finite(endTime) || endTime <= startTime) return false;

            float time = Mathf.Clamp(actionTime, startTime, endTime);
            float previousTime = startTime, nextTime = endTime;
            CombatCameraKeyframe previous = null, next = null;
            foreach (var key in keyframes)
            {
                if (key == null || !key.HasValidTime() || !key.HasValidInterpolation() || !key.HasValidFraming()) continue;
                float keyTime = Mathf.Lerp(startTime, endTime, key.normalizedTime);
                if (keyTime <= time)
                {
                    if (previous == null || key.normalizedTime > previous.normalizedTime)
                    {
                        previous = key;
                        previousTime = keyTime;
                    }
                }
                else if (next == null || key.normalizedTime < next.normalizedTime)
                {
                    next = key;
                    nextTime = keyTime;
                }
            }

            if (previous != null)
            {
                var source = ResolveFrame(previous, gameplay, entry);
                sampledOffset = source.Offset;
                sampledLookAt = source.LookAt;
                sampledFieldOfView = source.FieldOfView;
            }
            if (!IsValidFraming(sampledOffset, sampledLookAt, sampledFieldOfView)) return false;
            if (next == null || time <= previousTime || next.interpolation == CombatCameraKeyInterpolation.Hold) return true;

            var destination = ResolveFrame(next, gameplay, entry);
            if (!IsValidFraming(destination.Offset, destination.LookAt, destination.FieldOfView)) return false;
            float progress = Mathf.InverseLerp(previousTime, nextTime, time);
            if (next.interpolation != CombatCameraKeyInterpolation.Linear) progress = Mathf.SmoothStep(0, 1, progress);
            Vector3 originalDirection = sampledLookAt - sampledOffset;
            Vector3 destinationDirection = destination.LookAt - destination.Offset;
            bool orbit = next.interpolation == CombatCameraKeyInterpolation.Orbit;
            if (orbit)
            {
                float? arc = null;
                sampledOffset = InterpolateOrbit(sampledOffset, destination.Offset, progress, ref arc);
            }
            else sampledOffset = Vector3.Lerp(sampledOffset, destination.Offset, progress);
            sampledLookAt = Vector3.Lerp(sampledLookAt, destination.LookAt, progress);
            sampledFieldOfView = Mathf.Lerp(sampledFieldOfView, destination.FieldOfView, progress);
            // If the linear path crosses its moving focus, interpolate its direction throughout the segment.
            if ((!orbit && CrossesFocus(originalDirection, destinationDirection))
                || (sampledLookAt - sampledOffset).sqrMagnitude < MinimumLookDistanceSquared)
            {
                var direction = Quaternion.Slerp(Quaternion.LookRotation(originalDirection), Quaternion.LookRotation(destinationDirection), progress) * Vector3.forward;
                float depth = Mathf.Max(.011f, Mathf.Lerp(originalDirection.magnitude, destinationDirection.magnitude, progress));
                sampledLookAt = sampledOffset + direction * depth;
            }
            return IsValidFraming(sampledOffset, sampledLookAt, sampledFieldOfView);
        }

        internal bool EndsAtGameplayCamera()
        {
            CombatCameraKeyframe last = null;
            if (keyframes != null)
                foreach (var key in keyframes)
                    if (key != null && key.HasValidTime() && key.HasValidInterpolation() && key.HasValidFraming()
                        && (last == null || key.normalizedTime > last.normalizedTime)) last = key;
            return last != null && last.normalizedTime > 0 && last.useGameplayCamera;
        }

        static GameplayView ResolveFrame(CombatCameraKeyframe key, GameplayView? gameplay, GameplayView? entry)
        {
            if (!key.useGameplayCamera) return new GameplayView(key.offset, key.lookAtOffset, key.fieldOfView);
            if (key.normalizedTime == 0 && entry.HasValue) return entry.Value;
            return gameplay ?? GameplayView.Preview(null);
        }

        static bool CrossesFocus(Vector3 fromDirection, Vector3 toDirection)
        {
            Vector3 movement = toDirection - fromDirection;
            float lengthSquared = movement.sqrMagnitude;
            if (lengthSquared <= 0) return false;
            float closest = Mathf.Clamp01(-Vector3.Dot(fromDirection, movement) / lengthSquared);
            return (fromDirection + movement * closest).sqrMagnitude < MinimumLookDistanceSquared;
        }

        internal static Vector3 InterpolateOrbit(Vector3 from, Vector3 to, float progress, ref float? previousArc)
        {
            float fromRadius = new Vector2(from.x, from.z).magnitude;
            float toRadius = new Vector2(to.x, to.z).magnitude;
            float fromAngle = Mathf.Atan2(from.x, from.z) * Mathf.Rad2Deg;
            float toAngle = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            if (fromRadius < .0001f) fromAngle = toAngle;
            if (toRadius < .0001f) toAngle = fromAngle;
            // Preserve a continuous blend when a moving actor crosses the opposing angle.
            float arc = Mathf.DeltaAngle(fromAngle, toAngle);
            if (previousArc.HasValue) arc = previousArc.Value + Mathf.DeltaAngle(previousArc.Value, arc);
            previousArc = arc;
            float angle = (fromAngle + arc * progress) * Mathf.Deg2Rad;
            float radius = Mathf.Lerp(fromRadius, toRadius, progress);
            return new Vector3(Mathf.Sin(angle) * radius, Mathf.Lerp(from.y, to.y, progress), Mathf.Cos(angle) * radius);
        }

        internal bool HasValidFraming()
        {
            if (useGameplayCamera || IsValidFraming(offset, lookAtOffset, fieldOfView)) return true;
            return keyframes?.Exists(key => key != null && key.normalizedTime == 0 && key.HasValidInterpolation() && key.HasValidFraming()) == true;
        }

        internal static bool IsValidFraming(Vector3 offset, Vector3 lookAtOffset, float fieldOfView)
        {
            float distanceSquared = (lookAtOffset - offset).sqrMagnitude;
            return CombatValidation.Finite(offset.sqrMagnitude) && CombatValidation.Finite(lookAtOffset.sqrMagnitude)
                && CombatValidation.Finite(distanceSquared) && distanceSquared >= MinimumLookDistanceSquared
                && CombatValidation.Finite(fieldOfView) && fieldOfView >= 1 && fieldOfView <= 179;
        }
    }
}
