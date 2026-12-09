using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatHitShape { Sphere, Capsule, Box }

    [Serializable]
    public sealed class CombatHitDetection
    {
        public CombatHitShape shape;
        public CombatEffectAttachment attachment;
        public HumanBodyBones bone = HumanBodyBones.RightHand;
        public string transformPath = "";
        public float height = 1.2f;
        public Vector3 size = Vector3.one;
        public Vector3 rotationOffset;
        public bool sweep;
        public float maxSweepDistance = 3;
        // Zero preserves the original once-per-window/target behavior.
        public float repeatInterval;
        public CombatHitDetection Copy() => (CombatHitDetection)MemberwiseClone();
    }

    public readonly struct CombatHitPose
    {
        public readonly CombatHitShape shape;
        public readonly Vector3 center, size;
        public readonly Quaternion rotation;
        public readonly float radius, height;
        public CombatHitPose(CombatHitShape shape, Vector3 center, Quaternion rotation, float radius, float height, Vector3 size)
        { this.shape = shape; this.center = center; this.rotation = rotation; this.radius = radius; this.height = height; this.size = size; }
        public Vector3 PointA => center + rotation * Vector3.up * Mathf.Max(0, height * .5f - radius);
        public Vector3 PointB => center - rotation * Vector3.up * Mathf.Max(0, height * .5f - radius);
        public float BoundsRadius => shape == CombatHitShape.Sphere ? radius : shape == CombatHitShape.Capsule ? Mathf.Max(radius, height * .5f) : size.magnitude * .5f;
        public CombatHitPose WithCenter(Vector3 value) => new CombatHitPose(shape, value, rotation, radius, height, size);
    }

    /// <summary>World geometry shared by runtime physics, isolated trial and authoring overlays.</summary>
    public static class CombatHitGeometry
    {
        public static CombatHitPose Pose(CombatWindow window, Vector3 anchorPosition, Quaternion anchorRotation)
        {
            var settings = window.detection;
            return new CombatHitPose(settings?.shape ?? CombatHitShape.Sphere,
                anchorPosition + anchorRotation * window.center, anchorRotation * Quaternion.Euler(settings?.rotationOffset ?? Vector3.zero),
                window.radius, settings?.height ?? 1.2f, settings?.size ?? Vector3.one);
        }

        public static bool TryPose(CombatWindow window, Vector3 anchorPosition, Quaternion anchorRotation, out CombatHitPose pose, out string reason)
        {
            pose = default; reason = "";
            if (window == null) { reason = "缺少命中窗口"; return false; }
            if (!Finite(window.center)) { reason = "命中范围中心存在非法数值"; return false; }
            if (!Finite(window.detection?.rotationOffset ?? Vector3.zero)) { reason = "命中范围朝向存在非法数值"; return false; }
            if (!Finite(anchorPosition) || !ValidRotation(anchorRotation)) { reason = "命中挂点位置或朝向存在非法数值"; return false; }
            var result = Pose(window, anchorPosition, anchorRotation);
            if (!IsValidPose(result, out reason)) return false;
            pose = result; return true;
        }

        public static bool IsValidPose(CombatHitPose pose, out string reason)
        {
            reason = "";
            if (pose.shape < CombatHitShape.Sphere || pose.shape > CombatHitShape.Box) { reason = "命中检测形状无效"; return false; }
            if (!Finite(pose.center) || !CombatValidation.Finite(pose.center.sqrMagnitude) || !ValidRotation(pose.rotation)) { reason = "命中范围中心或朝向存在非法数值"; return false; }
            if (pose.shape == CombatHitShape.Box)
            {
                if (!Finite(pose.size) || pose.size.x <= 0 || pose.size.y <= 0 || pose.size.z <= 0)
                { reason = "盒体三个尺寸必须为有限正数"; return false; }
            }
            else if (!Positive(pose.radius)) { reason = "命中半径必须为有限正数"; return false; }
            if (pose.shape == CombatHitShape.Capsule && (!Positive(pose.height) || pose.height < pose.radius * 2))
            { reason = "胶囊总高度必须为有限正数，且不能小于直径"; return false; }
            float bound = pose.BoundsRadius;
            if (!Positive(bound) || !CombatValidation.Finite(bound * bound) || !Finite(pose.center + Vector3.one * bound) || !Finite(pose.center - Vector3.one * bound))
            { reason = "命中范围过大或存在非法数值"; return false; }
            return true;
        }

        public static bool TryResolve(Transform root, Animator animator, CombatWindow window, out CombatHitPose pose, out string reason)
        {
            pose = default; reason = "";
            if (!root || window == null) { reason = "缺少角色或命中窗口"; return false; }
            var settings = window.detection;
            Transform anchor;
            if (settings == null || settings.attachment == CombatEffectAttachment.ActorRoot) anchor = root;
            else
            {
                var cue = new CombatEffectCue { attachment = settings.attachment, bone = settings.bone, transformPath = settings.transformPath };
                if (!CombatEffectPlacement.TryResolveAnchor(root, animator, cue, out anchor, out reason))
                { reason = reason.Replace("特效", "命中"); return false; }
            }
            if (!TryPose(window, anchor.position, anchor.rotation, out var unscaled, out reason)) return false;
            // Keep the existing center transformation and meter-based radius for old assets.
            var result = unscaled.WithCenter(anchor.TransformPoint(window.center));
            if (!IsValidPose(result, out reason)) return false;
            pose = result; return true;
        }

        public static void Validate(CombatWindow window, List<string> errors, string prefix)
        {
            if (window.kind != CombatWindowKind.Hit || window.detection == null) return;
            var settings = window.detection;
            if (!Enum.IsDefined(typeof(CombatHitShape), settings.shape)) errors.Add(prefix + "检测形状无效");
            if (!Enum.IsDefined(typeof(CombatEffectAttachment), settings.attachment)) errors.Add(prefix + "命中挂点类型无效");
            if (settings.attachment == CombatEffectAttachment.Bone && (!Enum.IsDefined(typeof(HumanBodyBones), settings.bone) || settings.bone == HumanBodyBones.LastBone))
                errors.Add(prefix + "命中骨骼挂点无效");
            if (settings.attachment == CombatEffectAttachment.TransformPath && string.IsNullOrWhiteSpace(settings.transformPath)) errors.Add(prefix + "未填写命中挂点路径");
            if (!Finite(settings.rotationOffset)) errors.Add(prefix + "检测范围朝向存在非法数值");
            if (settings.shape == CombatHitShape.Capsule && (!Positive(settings.height) || settings.height < window.radius * 2)) errors.Add(prefix + "胶囊总高度不能小于直径");
            if (settings.shape == CombatHitShape.Box && (!Finite(settings.size) || settings.size.x <= 0 || settings.size.y <= 0 || settings.size.z <= 0)) errors.Add(prefix + "盒体三个尺寸必须为有限正数");
            if (settings.sweep && !Positive(settings.maxSweepDistance)) errors.Add(prefix + "最大扫掠距离必须为有限正数");
            if (!CombatValidation.Finite(settings.repeatInterval) || settings.repeatInterval < 0) errors.Add(prefix + "重复命中间隔必须为有限非负数");
        }

        static bool Positive(float value) => CombatValidation.Finite(value) && value > 0;
        static bool Finite(Vector3 value) => CombatValidation.Finite(value.x) && CombatValidation.Finite(value.y) && CombatValidation.Finite(value.z);
        static bool ValidRotation(Quaternion value)
            => CombatValidation.Finite(value.x) && CombatValidation.Finite(value.y) && CombatValidation.Finite(value.z) && CombatValidation.Finite(value.w) &&
                Mathf.Abs(Quaternion.Dot(value, value) - 1) < .01f;

        static bool ValidPadding(CombatHitPose pose, float padding)
        {
            if (!CombatValidation.Finite(padding) || padding < 0) return false;
            float bound = pose.shape == CombatHitShape.Box ? (pose.size * .5f + Vector3.one * padding).magnitude : pose.BoundsRadius + padding;
            return Positive(bound) && CombatValidation.Finite(bound * bound) &&
                Finite(pose.center + Vector3.one * bound) && Finite(pose.center - Vector3.one * bound);
        }

        public static bool CanSweep(CombatHitPose previous, CombatHitPose current, float maxDistance)
            => IsValidPose(previous, out _) && IsValidPose(current, out _) && Positive(maxDistance) && previous.shape == current.shape && Vector3.Distance(previous.center, current.center) <= maxDistance;

        public static IEnumerable<CombatHitPose> SweepSamples(CombatHitPose previous, CombatHitPose current, float maxDistance)
        {
            if (!IsValidPose(current, out _)) yield break;
            if (!CanSweep(previous, current, maxDistance)) { yield return current; yield break; }
            float distance = Vector3.Distance(previous.center, current.center);
            float angularTravel = Quaternion.Angle(previous.rotation, current.rotation) * Mathf.Deg2Rad * Mathf.Max(previous.BoundsRadius, current.BoundsRadius);
            float feature = current.shape == CombatHitShape.Box ? Mathf.Min(current.size.x, Mathf.Min(current.size.y, current.size.z)) * .25f : current.radius * .5f;
            int count = Mathf.CeilToInt(Mathf.Clamp((distance + angularTravel) / Mathf.Max(.005f, feature), 1, 128));
            for (int i = 0; i <= count; i++)
            {
                float t = (float)i / count;
                yield return new CombatHitPose(current.shape, Vector3.Lerp(previous.center, current.center, t), Quaternion.Slerp(previous.rotation, current.rotation, t),
                    Mathf.Lerp(previous.radius, current.radius, t), Mathf.Lerp(previous.height, current.height, t), Vector3.Lerp(previous.size, current.size, t));
            }
        }

        public static int Query(CombatHitPose pose, Collider[] results, int layers, float padding = 0)
        {
            if (results == null || results.Length == 0 || !IsValidPose(pose, out _) || !ValidPadding(pose, padding)) return 0;
            if (pose.shape == CombatHitShape.Capsule)
                return Physics.OverlapCapsuleNonAlloc(pose.PointA, pose.PointB, pose.radius + padding, results, layers, QueryTriggerInteraction.Collide);
            if (pose.shape == CombatHitShape.Box)
                return Physics.OverlapBoxNonAlloc(pose.center, pose.size * .5f + Vector3.one * padding, results, pose.rotation, layers, QueryTriggerInteraction.Collide);
            return Physics.OverlapSphereNonAlloc(pose.center, pose.radius + padding, results, layers, QueryTriggerInteraction.Collide);
        }

        public static int Cast(CombatHitPose previous, CombatHitPose current, RaycastHit[] results, int layers, float padding = 0)
        {
            if (results == null || results.Length == 0 || !IsValidPose(previous, out _) || !IsValidPose(current, out _) || previous.shape != current.shape || !ValidPadding(previous, padding)) return 0;
            var delta = current.center - previous.center;
            float length = delta.magnitude;
            if (!CombatValidation.Finite(length) || length <= .000001f) return 0;
            var direction = delta / length;
            if (previous.shape == CombatHitShape.Capsule)
                return Physics.CapsuleCastNonAlloc(previous.PointA, previous.PointB, previous.radius + padding, direction, results, length, layers, QueryTriggerInteraction.Collide);
            if (previous.shape == CombatHitShape.Box)
                return Physics.BoxCastNonAlloc(previous.center, previous.size * .5f + Vector3.one * padding, direction, results, previous.rotation, length, layers, QueryTriggerInteraction.Collide);
            return Physics.SphereCastNonAlloc(previous.center, previous.radius + padding, direction, results, length, layers, QueryTriggerInteraction.Collide);
        }

        public static Vector3 ClosestPoint(CombatHitPose pose, Vector3 point)
        {
            if (pose.shape == CombatHitShape.Box)
            {
                var local = Quaternion.Inverse(pose.rotation) * (point - pose.center); var half = pose.size * .5f;
                return pose.center + pose.rotation * new Vector3(Mathf.Clamp(local.x, -half.x, half.x), Mathf.Clamp(local.y, -half.y, half.y), Mathf.Clamp(local.z, -half.z, half.z));
            }
            var axis = pose.shape == CombatHitShape.Capsule ? SegmentPoint(pose.PointA, pose.PointB, point) : pose.center;
            var delta = point - axis;
            return axis + Vector3.ClampMagnitude(delta, pose.radius);
        }

        // Expanded box overlap is a conservative broad phase: its corners exceed the requested
        // world-space padding. Alternating convex projections recover the actual separation.
        public static bool TryContactCollider(CombatHitPose pose, Collider collider, float padding, out Vector3 point, out Vector3 normal)
        {
            point = pose.center; normal = -(pose.rotation * Vector3.forward);
            if (!collider || !IsValidPose(pose, out _) || !ValidPadding(pose, padding)) return false;
            Vector3 source = pose.center;
            for (int i = 0; i < 32; i++)
            {
                point = collider.ClosestPoint(source);
                var next = ClosestPoint(pose, point);
                if ((next - source).sqrMagnitude < .0000000001f) { source = next; break; }
                source = next;
            }
            point = collider.ClosestPoint(source);
            var difference = source - point;
            if (difference.sqrMagnitude > .0000001f) normal = difference.normalized;
            else if ((pose.center - point).sqrMagnitude > .0000001f) normal = (pose.center - point).normalized;
            return difference.sqrMagnitude <= padding * padding + .0000001f;
        }

        public static bool TryContactCapsule(CombatHitPose pose, Vector3 victimPosition, float padding, out Vector3 point, out Vector3 normal)
        {
            point = Vector3.zero; normal = Vector3.back;
            if (!IsValidPose(pose, out _) || !Finite(victimPosition) || !CombatValidation.Finite(victimPosition.sqrMagnitude) || !ValidPadding(pose, padding)) return false;
            Vector3 victimA = victimPosition + Vector3.up * .35f, victimB = victimPosition + Vector3.up * 1.45f;
            Vector3 sourceAxis, victimAxis;
            float ownRadius;
            if (pose.shape == CombatHitShape.Box)
            {
                // Squared distance from a segment to a convex box is convex in the segment parameter.
                float lo = 0, hi = 1;
                for (int i = 0; i < 40; i++)
                {
                    float left = lo + (hi - lo) / 3, right = hi - (hi - lo) / 3;
                    var p = Vector3.Lerp(victimA, victimB, left); var q = Vector3.Lerp(victimA, victimB, right);
                    if ((p - ClosestPoint(pose, p)).sqrMagnitude <= (q - ClosestPoint(pose, q)).sqrMagnitude) hi = right; else lo = left;
                }
                victimAxis = Vector3.Lerp(victimA, victimB, (lo + hi) * .5f); sourceAxis = ClosestPoint(pose, victimAxis); ownRadius = 0;
            }
            else
            {
                var a = pose.shape == CombatHitShape.Capsule ? pose.PointA : pose.center;
                var b = pose.shape == CombatHitShape.Capsule ? pose.PointB : pose.center;
                ClosestSegments(a, b, victimA, victimB, out sourceAxis, out victimAxis); ownRadius = pose.radius;
            }
            var difference = sourceAxis - victimAxis;
            normal = difference.sqrMagnitude > .0000001f ? difference.normalized : -(pose.rotation * Vector3.forward);
            point = victimAxis + normal * .35f;
            float contactRadius = ownRadius + .35f + padding;
            return difference.sqrMagnitude <= contactRadius * contactRadius + .0000001f;
        }

        static Vector3 SegmentPoint(Vector3 a, Vector3 b, Vector3 point)
        { var axis = b - a; return a + axis * (axis.sqrMagnitude > .0000001f ? Mathf.Clamp01(Vector3.Dot(point - a, axis) / axis.sqrMagnitude) : 0); }

        static void ClosestSegments(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 first, out Vector3 second)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = d1.sqrMagnitude, e = d2.sqrMagnitude, f = Vector3.Dot(d2, r), s, t;
            if (a <= .0000001f && e <= .0000001f) { first = p1; second = p2; return; }
            if (a <= .0000001f) { s = 0; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= .0000001f) { t = 0; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float b = Vector3.Dot(d1, d2), denominator = a * e - b * b;
                    s = Mathf.Abs(denominator) > .0000001f ? Mathf.Clamp01((b * f - c * e) / denominator) : 0;
                    t = (b * s + f) / e;
                    if (t < 0) { t = 0; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1) { t = 1; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            first = p1 + d1 * s; second = p2 + d2 * t;
        }
    }
}
