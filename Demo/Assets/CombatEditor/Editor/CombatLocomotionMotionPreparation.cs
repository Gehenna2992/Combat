using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    [InitializeOnLoad]
    static class CombatLocomotionMotionPreparation
    {
        static CombatLocomotionMotionPreparation()
            => CombatLocomotionProfile.EditorPrepareMotion = Prepare;

        internal static void Prepare(CombatLocomotionProfile profile, Animator animator)
        {
            if (!profile || !animator || !animator.avatar || !animator.avatar.isValid) return;
            var model = animator.gameObject;
            var prefab = PrefabUtility.GetCorrespondingObjectFromOriginalSource(model);
            string modelPath = prefab ? AssetDatabase.GetAssetPath(prefab) : "";
            // Scene instances use the same skeleton/scale check at binding time. Imported
            // prefab dependency hashes also invalidate data after changing its Avatar or FBX.
            string modelKey = (modelPath.Length > 0 ? AssetDatabase.GetAssetDependencyHash(modelPath).ToString() : "") +
                ":" + AssetKey(animator.avatar) + ":" + string.Join("/", BonePaths(animator.transform));
            var visited = new HashSet<CombatFootstepProfile>();
            foreach (var binding in profile.states)
            {
                var material = binding?.footstepProfile;
                if (!material || !material.clip || !visited.Add(material)) continue;
                string clipPath = AssetDatabase.GetAssetPath(material.clip);
                string clipKey = clipPath.Length > 0 ? AssetDatabase.GetAssetDependencyHash(clipPath).ToString() :
                    material.clip.GetInstanceID().ToString();
                string signature = "locomotion-motion-v2:" + modelKey + ":" + clipKey + ":" +
                    AssetKey(material.clip) + ":" + model.transform.lossyScale.ToString("G9");
                if (material.rootMotionBakeSignature == signature && material.rootMotion?.clip == material.clip) continue;
                var action = new CombatAction { clip = material.clip, duration = material.Duration,
                    motionSource = CombatMotionSource.BakedRootMotion };
                if (!CombatRootMotionBaker.TryBakeLocomotion(model, action, out var data, out var reason))
                {
                    Debug.LogWarning("移动素材「" + material.displayName + "」的根运动未准备：" + reason, material);
                    continue;
                }
                material.rootMotion = data;
                material.rootMotionBakeSignature = signature;
                EditorUtility.SetDirty(material);
            }
        }

        static string AssetKey(Object asset)
        {
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId) || string.IsNullOrEmpty(guid))
                return asset.GetInstanceID().ToString();
            string path = AssetDatabase.GetAssetPath(asset);
            return guid + ":" + localId + ":" + AssetDatabase.GetAssetDependencyHash(path);
        }

        static IEnumerable<string> BonePaths(Transform root)
        {
            foreach (var bone in root.GetComponentsInChildren<Transform>(true))
                yield return AnimationUtility.CalculateTransformPath(bone, root);
        }
    }
}
