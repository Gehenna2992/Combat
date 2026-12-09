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

        void ConnectRootMotionPose(int slot, CombatAction action)
        {
            while (rootMotionPoses.Count <= slot) rootMotionPoses.Add(null);
            var data = action.rootMotion;
            bool eligible = action.motionSource == CombatMotionSource.BakedRootMotion &&
                !action.clip.humanMotion && (!animator.avatar || !animator.avatar.isHuman) &&
                data != null && data.poseCompensationVersion != 0;
            if (!eligible)
            { graph.Connect(clips[slot], 0, mixer, slot); return; }
            if (!CombatMotion.TryValidatePoseCompensation(action, out string reason))
            { PoseCompensationFailure(action, reason); graph.Connect(clips[slot], 0, mixer, slot); return; }
            if (data.poseCompensationPaths == null || data.poseCompensationPaths.Count == 0)
            { graph.Connect(clips[slot], 0, mixer, slot); return; }
            if (!animator.transform.Find(data.motionRootPath))
            { PoseCompensationFailure(action, "运动根路径「" + data.motionRootPath + "」与当前模型不匹配"); graph.Connect(clips[slot], 0, mixer, slot); return; }
            var branches = new Transform[data.poseCompensationPaths.Count];
            for (int i = 0; i < branches.Length; i++)
            {
                branches[i] = animator.transform.Find(data.poseCompensationPaths[i]);
                if (!branches[i] || branches[i].parent != animator.transform)
                { PoseCompensationFailure(action, "骨架顶层分支「" + data.poseCompensationPaths[i] + "」与当前模型不匹配"); graph.Connect(clips[slot], 0, mixer, slot); return; }
            }
            var item = CreateRootMotionPose(clips[slot], data, branches, clips[slot].GetTime() - action.clipStart);
            graph.Connect(item.playable, 0, mixer, slot);
            rootMotionPoses[slot] = item;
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
            item.playable.SetJobData(PoseJob(item, clips[slot].GetTime() - definitions[slot].clipStart));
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
        }

        void PoseCompensationFailure(CombatAction action, string reason)
            => AnimationFailure("动作「" + action.displayName + "」未启用根运动姿态校正：" + reason + "；请按当前模型重新烘焙");
    }
}
