using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CombatEditor
{
    public sealed partial class CombatAnimationDriver
    {
        sealed class RootMotionPoseSlot
        {
            public AnimationScriptPlayable playable;
            public NativeArray<TransformStreamHandle> handles;
            public NativeArray<TransformStreamHandle> rootChain;
            public CombatRootMotionData data;
        }

        struct RootMotionPoseJob : IAnimationJob
        {
            public NativeArray<TransformStreamHandle> handles;
            public NativeArray<TransformStreamHandle> rootChain;
            public Vector3 position;
            public Quaternion inverseHeading;

            public void ProcessAnimation(AnimationStream stream)
            {
                // Do not partially correct a hierarchy when one binding is unavailable.
                for (int i = 0; i < handles.Length; i++)
                    if (!handles[i].IsValid(stream)) return;
                var correction = new LocomotionCorrection { position = position, inverseHeading = inverseHeading };
                if (TryReadLocomotionRoot(stream, rootChain, out var liveRoot)) correction = liveRoot;
                for (int i = 0; i < handles.Length; i++)
                    correction.Apply(stream, handles[i]);
            }

            // Actor displacement is applied by CombatMotion. Keep this branch's root
            // stream unchanged: applyRootMotion is disabled and the Controller is separate.
            public void ProcessRootMotion(AnimationStream stream) { }
        }

        readonly List<RootMotionPoseSlot> rootMotionPoses = new List<RootMotionPoseSlot>();
        readonly Dictionary<Transform, NativeArray<TransformStreamHandle>> actionRootChains = new Dictionary<Transform, NativeArray<TransformStreamHandle>>();
#if UNITY_EDITOR
        public static System.Func<Animator, AnimationClip, CombatRootMotionData> EditorPrepareActionPose;
        readonly Dictionary<AnimationClip, CombatRootMotionData> preparedActionPoses = new Dictionary<AnimationClip, CombatRootMotionData>();
#endif

        void ConnectRootMotionPose(int slot, CombatAction action)
        {
            while (rootMotionPoses.Count <= slot) rootMotionPoses.Add(null);
            var item = GetActionRootMotionPose(clips[slot], action);
            if (item == null) graph.Connect(clips[slot], 0, mixer, slot);
            else graph.Connect(item.playable, 0, mixer, slot);
            rootMotionPoses[slot] = item;
        }

        RootMotionPoseSlot GetActionRootMotionPose(AnimationClipPlayable clip, CombatAction action)
        {
            bool authored = action.motionSource == CombatMotionSource.AuthoredCurve;
            if (action.clip.humanMotion || animator.isHuman || !authored && action.motionSource != CombatMotionSource.BakedRootMotion)
                return null;
            var data = action.rootMotion;
            if (!CombatMotion.TryValidatePoseCompensation(action, out string reason))
            {
                if (!authored) { PoseCompensationFailure(action, reason); return null; }
#if UNITY_EDITOR
                if (!preparedActionPoses.TryGetValue(action.clip, out data))
                {
                    data = EditorPrepareActionPose?.Invoke(animator, action.clip);
                    preparedActionPoses[action.clip] = data;
                }
#else
                return null;
#endif
            }
            if (data?.poseCompensationPaths == null || data.poseCompensationPaths.Count == 0) return null;
            var motionRoot = animator.transform.Find(data.motionRootPath);
            if (!motionRoot)
            { PoseCompensationFailure(action, "运动根路径「" + data.motionRootPath + "」与当前模型不匹配"); return null; }
            var branches = new Transform[data.poseCompensationPaths.Count];
            for (int i = 0; i < branches.Length; i++)
            {
                branches[i] = animator.transform.Find(data.poseCompensationPaths[i]);
                if (!branches[i] || branches[i].parent != animator.transform)
                { PoseCompensationFailure(action, "骨架顶层分支「" + data.poseCompensationPaths[i] + "」与当前模型不匹配"); return null; }
            }
            NativeArray<TransformStreamHandle> rootChain = default;
            // Authored movement strips the evaluated root. Its pose can differ from
            // saved samples after an FBX scale change, even with the same clip and trim.
            if (authored && !actionRootChains.TryGetValue(motionRoot, out rootChain))
            {
                rootChain = BindMotionRootChain(motionRoot);
                actionRootChains.Add(motionRoot, rootChain);
            }
            return CreateRootMotionPose(clip, data, branches, clip.GetTime() - data.clipStart, rootChain);
        }

        NativeArray<TransformStreamHandle> BindMotionRootChain(Transform motionRoot)
        {
            var chain = new List<Transform>();
            for (var node = motionRoot; node && node != animator.transform; node = node.parent) chain.Add(node);
            var handles = new NativeArray<TransformStreamHandle>(chain.Count, Allocator.Persistent);
            for (int i = 0; i < chain.Count; i++) handles[i] = animator.BindStreamTransform(chain[i]);
            return handles;
        }

        RootMotionPoseSlot CreateRootMotionPose(AnimationClipPlayable clip, CombatRootMotionData data,
            Transform[] branches, double time, NativeArray<TransformStreamHandle> rootChain = default)
        {
            var item = new RootMotionPoseSlot
            {
                data = data,
                rootChain = rootChain,
                handles = new NativeArray<TransformStreamHandle>(branches.Length, Allocator.Persistent)
            };
            try
            {
                for (int i = 0; i < branches.Length; i++) item.handles[i] = animator.BindStreamTransform(branches[i]);
                item.playable = AnimationScriptPlayable.Create(graph, PoseJob(item, time), 1);
                graph.Connect(clip, 0, item.playable, 0);
                item.playable.SetInputWeight(0, 1);
                return item;
            }
            catch
            {
                if (item.playable.IsValid()) graph.DestroyPlayable(item.playable);
                if (item.handles.IsCreated) item.handles.Dispose();
                throw;
            }
        }

        static RootMotionPoseJob PoseJob(RootMotionPoseSlot item, double time)
        {
            var pose = CombatMotion.SamplePoseCompensation(item.data, Mathf.Clamp((float)time, 0, item.data.duration));
            return new RootMotionPoseJob
            {
                handles = item.handles,
                rootChain = item.rootChain,
                position = new Vector3(pose.position.x, 0, pose.position.z),
                inverseHeading = Quaternion.Inverse(pose.rotation)
            };
        }

        void UpdateRootMotionPose(int slot)
        {
            if (slot >= rootMotionPoses.Count) return;
            var item = rootMotionPoses[slot];
            if (item == null || !item.playable.IsValid()) return;
            item.playable.SetJobData(PoseJob(item, clips[slot].GetTime() - item.data.clipStart));
        }

        void RemoveRootMotionPose(int slot)
        {
            if (slot >= rootMotionPoses.Count) return;
            var item = rootMotionPoses[slot];
            if (item == null) return;
            if (item.playable.IsValid()) graph.DestroyPlayable(item.playable);
            if (item.handles.IsCreated) item.handles.Dispose();
            rootMotionPoses[slot] = null;
        }

        void DisposeRootMotionPoses()
        {
            // Destroying the graph first completes its jobs before releasing their handles.
            foreach (var item in rootMotionPoses)
                if (item != null && item.handles.IsCreated) item.handles.Dispose();
            rootMotionPoses.Clear();
            foreach (var chain in actionRootChains.Values) if (chain.IsCreated) chain.Dispose();
            actionRootChains.Clear();
#if UNITY_EDITOR
            preparedActionPoses.Clear();
#endif
        }

        void PoseCompensationFailure(CombatAction action, string reason)
            => AnimationFailure("动作「" + action.displayName + "」未启用根运动姿态校正：" + reason + "；请按当前模型重新烘焙");
    }
}
