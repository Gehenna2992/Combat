using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatCameraController
    {
        readonly struct CameraPose
        {
            internal readonly Vector3 Position;
            internal readonly Quaternion Rotation;
            internal readonly float FieldOfView;

            internal CameraPose(Vector3 position, Quaternion rotation, float fieldOfView)
            {
                Position = position;
                Rotation = rotation;
                FieldOfView = fieldOfView;
            }

            internal CameraPose OffsetBy(Vector3 offset) => new CameraPose(Position + offset, Rotation, FieldOfView);
        }

        CombatActionInstance shotAction;
        CombatCameraShot currentShot;
        // Store the last pose and transition source relative to the actor's position so they follow its displacement.
        CameraPose? shownShotPose, shotSourcePose;
        Vector3 shotAnchor;
        float shotEntryProgress, shotReturnDuration, shotReturnElapsed;
        float? shotArcAngle;

        static CombatCameraShot FindShot(CombatActionInstance action)
            => action == null ? null : CombatCameraShot.FindAt(action.Definition, action.Time);

        bool ShotControlsView => !FreeObserve && (currentShot != null || shownShotPose.HasValue
            || (target && FindShot(target.Runner?.Current) != null));

        void ClearShot()
        {
            shotAction = null;
            currentShot = null;
            shownShotPose = shotSourcePose = null;
            shotEntryProgress = shotReturnDuration = shotReturnElapsed = 0;
            shotArcAngle = null;
        }

        void RebaseShotAnchor(Vector3 newAnchor)
        {
            if (!shownShotPose.HasValue) return;
            Vector3 displacement = shotAnchor - newAnchor;
            shownShotPose = shownShotPose.Value.OffsetBy(displacement);
            shotAnchor = newAnchor;
            shotAction = null;
            if (currentShot == null)
            {
                shotSourcePose = shownShotPose;
                shotReturnDuration -= shotReturnElapsed;
                shotReturnElapsed = 0;
                shotArcAngle = null;
            }
        }

        CombatCameraShot.GameplayView ActorView(CameraPose pose, Vector3 anchor)
        {
            var inverse = Quaternion.Inverse(CombatCameraShot.AnchorFacing(target.transform));
            var offset = inverse * (pose.Position - anchor);
            var forward = inverse * (pose.Rotation * Vector3.forward);
            float depth = Mathf.Max(.1f, Vector3.Dot(Vector3.up * Settings.targetHeight - offset, forward));
            return new CombatCameraShot.GameplayView(offset, offset + forward * depth, pose.FieldOfView);
        }

        CameraPose EvaluateShot(CameraPose gameplay, CombatActionInstance action, CombatCameraShot shot, float delta)
        {
            if (shot == null && currentShot == null && !shownShotPose.HasValue) return gameplay;
            // A live final key already performed the return. Do not freeze it for a second
            // blend-out, which would delay camera input after the shot has finished.
            if (shot == null && currentShot != null && shotAction?.Time >= currentShot.endTime && currentShot.EndsAtGameplayCamera())
            {
                ClearShot();
                return gameplay;
            }
            Vector3 anchor = target.transform.position;
            Vector3 focus = anchor + Vector3.up * Settings.targetHeight;
            var live = ActorView(gameplay, anchor);
            bool entering = currentShot != shot || (shot != null && shotAction != action);
            var sourcePose = entering ? ResolveExitSource(anchor, live) : shotSourcePose;
            // A chained shot starts from the previous shot's view. Later live keys always
            // target the current follow camera, never last frame's interpolated output.
            var entry = sourcePose.HasValue ? ActorView(sourcePose.Value.OffsetBy(anchor), anchor) : live;
            if (shot != null && shot.TryGetPose(target.transform, action.Time, out var position, out var rotation, out var fieldOfView, live, entry))
            {
                if (entering)
                {
                    shotSourcePose = sourcePose;
                    currentShot = shot;
                    shotAction = action;
                    shotEntryProgress = 0;
                    shotArcAngle = null;
                }
                // A sustain loop contained in the same shot cannot restart its entry blend.
                float blendIn = Mathf.Min(shot.blendIn, shot.endTime - shot.startTime);
                float progress = blendIn > 0 ? Mathf.Clamp01((action.Time - shot.startTime) / blendIn) : 1;
                shotEntryProgress = Mathf.Max(shotEntryProgress, progress);
                if (shotEntryProgress <= 0 && !shotSourcePose.HasValue) return gameplay;
                var destination = new CameraPose(position, rotation, fieldOfView);
                var source = shotSourcePose?.OffsetBy(anchor) ?? gameplay;
                return RememberShotPose(BlendShotPoses(source, destination, focus, shotEntryProgress), anchor);
            }

            if (currentShot != null)
            {
                shotSourcePose = entering ? sourcePose : ResolveExitSource(anchor, live);
                shotReturnDuration = currentShot.blendOut;
                shotReturnElapsed = 0;
                currentShot = null;
                shotAction = null;
                shotArcAngle = null;
            }
            else shotReturnElapsed += delta;

            if (shotSourcePose.HasValue && shotReturnElapsed < shotReturnDuration)
            {
                var source = shotSourcePose.Value.OffsetBy(anchor);
                return RememberShotPose(BlendShotPoses(source, gameplay, focus, shotReturnElapsed / shotReturnDuration), anchor);
            }
            ClearShot();
            return gameplay;
        }

        CameraPose? ResolveExitSource(Vector3 anchor, CombatCameraShot.GameplayView live)
        {
            // The half-open range releases the shot at its end. Sample its terminal key for the return
            // source only on natural passage through that boundary, not when interrupted or retargeted.
            if (shownShotPose.HasValue && currentShot?.keyframes?.Count > 0 && shotAction?.Time >= currentShot.endTime
                && currentShot.TryGetPose(target.transform, currentShot.endTime, out var position, out var rotation, out var fieldOfView,
                    live, shotSourcePose.HasValue ? ActorView(shotSourcePose.Value.OffsetBy(anchor), anchor) : live))
                return new CameraPose(position, rotation, fieldOfView).OffsetBy(-anchor);
            return shownShotPose;
        }

        CameraPose RememberShotPose(CameraPose pose, Vector3 anchor)
        {
            shownShotPose = pose.OffsetBy(-anchor);
            shotAnchor = anchor;
            return pose;
        }

        CameraPose BlendShotPoses(CameraPose from, CameraPose to, Vector3 focus, float progress)
        {
            if (progress <= 0) return from;
            if (progress >= 1) return to;
            float t = Mathf.SmoothStep(0, 1, progress);
            Vector3 position = focus + CombatCameraShot.InterpolateOrbit(from.Position - focus, to.Position - focus, t, ref shotArcAngle);
            Vector3 direction = Vector3.Lerp(ProjectFocus(from, focus), ProjectFocus(to, focus), t) - position;
            var rotation = direction.sqrMagnitude > .000001f
                ? Quaternion.LookRotation(direction, Vector3.up)
                : Quaternion.Slerp(from.Rotation, to.Rotation, t);
            return new CameraPose(position, rotation, Mathf.Lerp(from.FieldOfView, to.FieldOfView, t));
        }

        static Vector3 ProjectFocus(CameraPose pose, Vector3 focus)
        {
            Vector3 forward = pose.Rotation * Vector3.forward;
            float depth = Mathf.Max(.01f, Vector3.Dot(focus - pose.Position, forward));
            return pose.Position + forward * depth;
        }

        CameraPose ResolveShotObstruction(CameraPose pose, Vector3 anchor)
        {
            Vector3 position = obstacles.ConstrainShot(anchor, pose.Position, target, Settings);
            if (position == pose.Position) return pose;
            Vector3 direction = ProjectFocus(pose, anchor) - position;
            Quaternion rotation = direction.sqrMagnitude > .000001f && Vector3.Dot(direction, pose.Rotation * Vector3.forward) > 0
                ? Quaternion.LookRotation(direction, Vector3.up)
                : pose.Rotation;
            return new CameraPose(position, rotation, pose.FieldOfView);
        }
    }
}
