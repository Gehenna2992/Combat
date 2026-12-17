using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace CombatEditor
{
    // Keep the original impact direction and effect scale even when a bone twists or is scaled.
    public readonly struct CombatImpactPlacement
    {
        public readonly Transform anchor;
        public readonly Quaternion rotation;
        readonly Vector3 contact, localContact, offset;

        public CombatImpactPlacement(HitFeedbackSnapshot profile, Vector3 point, Vector3 normal,
            Transform victim, Transform[] bones)
        {
            rotation = profile.alignToNormal && normal.sqrMagnitude > .000001f
                ? Quaternion.LookRotation(normal) : Quaternion.identity;
            offset = rotation * profile.impactOffset;
            anchor = profile.impactAttachment == CombatImpactAttachment.World ? null : victim;
            contact = point;
            localContact = anchor ? anchor.InverseTransformPoint(point) : Vector3.zero;
            if (!anchor || profile.impactAttachment != CombatImpactAttachment.NearestBone || bones == null) return;

            float best = float.PositiveInfinity;
            foreach (var bone in bones)
            {
                if (!bone) continue;
                float distance = (bone.position - point).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                anchor = bone;
                localContact = Vector3.zero;
            }
        }

        public Vector3 Position => (anchor ? anchor.TransformPoint(localContact) : contact) + offset;

        // Generic rigs may have many animated clothing and accessory bones closer than the torso.
        static readonly Regex BodyBone = new Regex(
            @"(pelvis|hips|spine|chest|neck|head|clavicle|shoulder|upperarm|forearm|lowerarm|hand|thigh|calf|upperleg|lowerleg|foot|toe)[ _0-9.]*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static Transform[] CollectBones(Transform root, Animator animator)
        {
            var body = new HashSet<Transform>();
            if (animator && animator.avatar && animator.avatar.isValid && animator.isHuman)
            {
                for (int i = 0; i <= (int)HumanBodyBones.RightToes; i++)
                    body.Add(animator.GetBoneTransform((HumanBodyBones)i));
                body.Add(animator.GetBoneTransform(HumanBodyBones.UpperChest));
                body.Remove(null);
            }
            if (body.Count == 0)
            {
                var skin = new HashSet<Transform>();
                var visited = new HashSet<Transform>();
                foreach (var mesh in root.GetComponentsInChildren<SkinnedMeshRenderer>())
                    foreach (var bone in mesh.bones)
                    {
                        if (!bone || bone == root || !bone.IsChildOf(root) || !skin.Add(bone)) continue;
                        // Some joints only drive weighted child bones and are absent from mesh.bones.
                        for (var node = bone; node != root && visited.Add(node); node = node.parent)
                            if (BodyBone.IsMatch(node.name)) body.Add(node);
                    }
                if (body.Count == 0) body = skin;
            }
            var result = new Transform[body.Count];
            body.CopyTo(result);
            return result;
        }
    }
}
