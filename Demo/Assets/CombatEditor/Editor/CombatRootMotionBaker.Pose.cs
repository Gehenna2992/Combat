using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CombatEditor.Authoring
{
    public static partial class CombatRootMotionBaker
    {
        // Imported Generic clips can retain the motion both on the selected root
        // and on a sibling skeleton. Record the absolute pose, not the actor's
        // relative trajectory: a cropped action may start halfway through a lunge.
        static void BakePoseCompensation(Animator animator, CombatAction action,
            CombatRootMotionData data, ref PlayableGraph graph)
        {
            data.poseCompensationVersion = 1;
            var branches = new List<Transform>();
            for (int i = 0; i < animator.transform.childCount; i++) branches.Add(animator.transform.GetChild(i));
            if (branches.Count == 0) return;
            var motionRoot = FindImportedMotionRoot(animator, action.clip);
            var fallbackNodes = motionRoot ? null : animator.GetComponentsInChildren<Transform>(true);
            var fallbackPositions = new List<Vector3[]>();
            var fallbackRotations = new List<Quaternion[]>();
            var positions = new List<Vector3[]>();
            var rotations = new List<Quaternion[]>();
            var rootPositions = new List<Vector3>();
            var rootHeadings = new List<float>();

            graph = PlayableGraph.Create("根运动原姿态采样");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var playable = AnimationClipPlayable.Create(graph, action.clip);
            playable.SetApplyFootIK(false); playable.SetApplyPlayableIK(false); playable.SetSpeed(0);
            var output = AnimationPlayableOutput.Create(graph, "原姿态", animator);
            output.SetSourcePlayable(playable); graph.Play();
            foreach (var point in data.samples)
            {
                playable.SetTime(action.clipStart + point.time); graph.Evaluate(0);
                var p = new Vector3[branches.Count]; var r = new Quaternion[branches.Count];
                for (int i = 0; i < branches.Count; i++)
                { p[i] = branches[i].localPosition; r[i] = branches[i].localRotation; }
                positions.Add(p); rotations.Add(r);
                if (fallbackNodes != null)
                {
                    var fp = new Vector3[fallbackNodes.Length]; var fr = new Quaternion[fallbackNodes.Length];
                    var inverseRotation = Quaternion.Inverse(animator.transform.rotation);
                    for (int i = 0; i < fallbackNodes.Length; i++)
                    {
                        fp[i] = animator.transform.InverseTransformPoint(fallbackNodes[i].position);
                        fr[i] = inverseRotation * fallbackNodes[i].rotation;
                    }
                    fallbackPositions.Add(fp); fallbackRotations.Add(fr);
                }
                if (motionRoot)
                {
                    rootPositions.Add(Planar(animator.transform.InverseTransformPoint(motionRoot.position)));
                    rootHeadings.Add(SignedYaw(Quaternion.Inverse(animator.transform.rotation) * motionRoot.rotation));
                }
            }
            if (!motionRoot)
            {
                // Standalone .anim files have no ModelImporter. Identify only a
                // node whose residual motion matches the extracted trajectory;
                // never infer a root from names such as Hips or Bip001.
                int index = FindMatchingMotionBranch(fallbackPositions, fallbackRotations, data, action.clip.isLooping, animator.transform);
                if (index < 0) return;
                motionRoot = fallbackNodes[index];
                foreach (var p in fallbackPositions) rootPositions.Add(Planar(p[index]));
                foreach (var r in fallbackRotations) rootHeadings.Add(SignedYaw(r[index]));
            }
            data.motionRootPath = AnimationUtility.CalculateTransformPath(motionRoot, animator.transform);
            float heading = rootHeadings[0];
            for (int i = 0; i < data.samples.Count; i++)
            {
                if (i > 0) heading += Mathf.DeltaAngle(rootHeadings[i - 1], rootHeadings[i]);
                if (!Finite(rootPositions[i].x) || !Finite(rootPositions[i].z) || !Finite(heading))
                    throw new InvalidOperationException("原骨架姿态包含非法根运动数值");
                data.poseCompensationSamples.Add(new CombatRootMotionSample(data.samples[i].time, rootPositions[i], heading));
            }
            // The selected node may already be in place after import. In that
            // case no branch receives a subtraction, even if MotionT is nonzero.
            if (!HasResidualMotion(data.poseCompensationSamples))
            { data.poseCompensationSamples.Clear(); return; }
            var candidates = SkeletonBranches(animator, motionRoot);
            var motionBranch = motionRoot;
            while (motionBranch.parent != animator.transform) motionBranch = motionBranch.parent;
            for (int i = 0; i < branches.Count; i++)
                if (branches[i] == motionBranch || candidates.Contains(branches[i]) &&
                    RemovingMotionReducesDrift(i, positions, rotations, data.poseCompensationSamples))
                    data.poseCompensationPaths.Add(branches[i].name);
            if (data.poseCompensationPaths.Count == 0) data.poseCompensationSamples.Clear();
        }

        static Transform FindImportedMotionRoot(Animator animator, AnimationClip clip)
        {
            var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(clip)) as ModelImporter;
            string name = importer ? importer.motionNodeName : "";
            if (string.IsNullOrEmpty(name)) return null;
            var pathMatch = animator.transform.Find(name);
            if (pathMatch) return pathMatch;
            Transform match = null;
            foreach (var node in animator.GetComponentsInChildren<Transform>(true))
                if (node != animator.transform && node.name == name)
                {
                    if (match) throw new InvalidOperationException("Root Motion Node「" + name + "」对应多个骨骼，请检查模型路径");
                    match = node;
                }
            if (!match) throw new InvalidOperationException("预览模型找不到 Root Motion Node「" + name + "」");
            return match;
        }

        static HashSet<Transform> SkeletonBranches(Animator animator, Transform motionRoot)
        {
            var result = new HashSet<Transform>();
            AddBranch(result, animator.transform, motionRoot);
            foreach (var renderer in animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                AddBranch(result, animator.transform, renderer.rootBone);
                foreach (var bone in renderer.bones) AddBranch(result, animator.transform, bone);
            }
            return result;
        }
        static void AddBranch(HashSet<Transform> result, Transform animator, Transform bone)
        {
            if (!bone || bone == animator || !bone.IsChildOf(animator)) return;
            while (bone.parent != animator) bone = bone.parent;
            result.Add(bone);
        }

        static int FindMatchingMotionBranch(List<Vector3[]> positions, List<Quaternion[]> rotations, CombatRootMotionData data, bool looping, Transform model)
        {
            int best = -1; float bestError = float.MaxValue, signal = 0;
            // Root deltas include model scale, whereas bone poses are in Animator space.
            // Compare both in that space so scaled standalone clips are recognized too.
            var trajectory = new Vector3[data.samples.Count];
            for (int i = 0; i < trajectory.Length; i++)
            {
                trajectory[i] = Planar(model.InverseTransformVector(model.rotation * data.samples[i].position));
                signal += trajectory[i].sqrMagnitude + Mathf.Pow(data.samples[i].yaw * Mathf.Deg2Rad, 2);
            }
            if (signal < .000001f) return -1;
            for (int branch = 0; branch < positions[0].Length; branch++)
            {
                float error = 0, previous = SignedYaw(rotations[0][branch]), yaw = 0;
                for (int i = 0; i < positions.Count - (looping ? 1 : 0); i++)
                {
                    float next = SignedYaw(rotations[i][branch]);
                    if (i > 0) yaw += Mathf.DeltaAngle(previous, next);
                    previous = next;
                    error += (Planar(positions[i][branch] - positions[0][branch]) - trajectory[i]).sqrMagnitude;
                    error += Mathf.Pow((yaw - data.samples[i].yaw) * Mathf.Deg2Rad, 2);
                }
                if (error < signal * .01f && error < bestError)
                { best = branch; bestError = error; }
            }
            return best;
        }
        static bool HasResidualMotion(List<CombatRootMotionSample> samples)
        {
            var first = samples[0];
            foreach (var sample in samples)
                if ((sample.position - first.position).sqrMagnitude > .000001f || Mathf.Abs(sample.yaw - first.yaw) > .1f) return true;
            return false;
        }
        static bool RemovingMotionReducesDrift(int branch, List<Vector3[]> positions,
            List<Quaternion[]> rotations, List<CombatRootMotionSample> samples)
        {
            float positionBefore = 0, positionAfter = 0, headingBefore = 0, headingAfter = 0;
            var initial = positions[0][branch]; var initialRotation = rotations[0][branch];
            var inverse = Quaternion.Inverse(Quaternion.Euler(0, samples[0].yaw, 0));
            var corrected = inverse * (initial - samples[0].position);
            float initialYaw = SignedYaw(initialRotation), correctedYaw = SignedYaw(inverse * initialRotation);
            for (int i = 1; i < positions.Count; i++)
            {
                var q = Quaternion.Inverse(Quaternion.Euler(0, samples[i].yaw, 0));
                positionBefore += Planar(positions[i][branch] - initial).sqrMagnitude;
                positionAfter += Planar(q * (positions[i][branch] - samples[i].position) - corrected).sqrMagnitude;
                headingBefore += Mathf.Pow(Mathf.DeltaAngle(initialYaw, SignedYaw(rotations[i][branch])) * Mathf.Deg2Rad, 2);
                headingAfter += Mathf.Pow(Mathf.DeltaAngle(correctedYaw, SignedYaw(q * rotations[i][branch])) * Mathf.Deg2Rad, 2);
            }
            // An already in-place sibling, body sway or unrelated prop does not
            // become appreciably more stable after removing the common motion.
            // A large turn must not hide a newly introduced positional drift (or
            // the reverse). Reject correction that worsens either channel.
            float positionTolerance = positions.Count * .000001f;
            float headingTolerance = positions.Count * Mathf.Pow(.1f * Mathf.Deg2Rad, 2);
            if (positionAfter > positionBefore * 1.05f + positionTolerance ||
                headingAfter > headingBefore * 1.05f + headingTolerance) return false;
            return positionBefore > positionTolerance && positionAfter < positionBefore * .35f ||
                headingBefore > headingTolerance && headingAfter < headingBefore * .35f;
        }
        static Vector3 Planar(Vector3 position) => new Vector3(position.x, 0, position.z);
    }
}
