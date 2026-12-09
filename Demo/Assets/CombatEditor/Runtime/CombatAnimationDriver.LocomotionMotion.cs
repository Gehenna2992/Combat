using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CombatEditor
{
    public sealed partial class CombatAnimationDriver
    {
        struct LocomotionCorrection
        {
            public Vector3 position;
            public Quaternion inverseHeading;

            public void Apply(AnimationStream stream, TransformStreamHandle handle)
            {
                handle.SetLocalPosition(stream, inverseHeading * (handle.GetLocalPosition(stream) - position));
                handle.SetLocalRotation(stream, inverseHeading * handle.GetLocalRotation(stream));
            }
        }

        static bool TryReadLocomotionRoot(AnimationStream stream, NativeArray<TransformStreamHandle> chain, out LocomotionCorrection correction)
        {
            correction = default;
            if (!chain.IsCreated || chain.Length == 0) return false;
            Vector3 position = Vector3.zero;
            Quaternion rotation = Quaternion.identity;
            // Compose in Animator-local space. The carrier can itself be animated until
            // graph evaluation returns, so reading its world matrix here would be incorrect.
            for (int i = 0; i < chain.Length; i++)
            {
                var handle = chain[i];
                if (!handle.IsValid(stream)) return false;
                var localRotation = handle.GetLocalRotation(stream);
                position = handle.GetLocalPosition(stream) + localRotation * Vector3.Scale(handle.GetLocalScale(stream), position);
                rotation = localRotation * rotation;
            }
            position.y = 0;
            var forward = rotation * Vector3.forward;
            correction.position = position;
            correction.inverseHeading = Quaternion.Inverse(Quaternion.Euler(0, Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg, 0));
            return true;
        }
        struct LocomotionPoseJob : IAnimationJob
        {
            public NativeArray<TransformStreamHandle> branches;
            public NativeArray<LocomotionCorrection> corrections;
            public NativeArray<byte> useStreamRoot;
            public NativeArray<TransformStreamHandle> rootChain;
            public void ProcessAnimation(AnimationStream stream)
            {
                for (int i = 0; i < branches.Length; i++) if (!branches[i].IsValid(stream)) return;
                // Controller clips wrap at native floating-point boundaries. Reading the
                // evaluated root avoids interpolating a loop reset from offline samples.
                bool hasRoot = TryReadLocomotionRoot(stream, rootChain, out var liveRoot);
                for (int i = 0; i < branches.Length; i++)
                    (hasRoot && useStreamRoot[i] != 0 ? liveRoot : corrections[i]).Apply(stream, branches[i]);
            }
            public void ProcessRootMotion(AnimationStream stream) { }
        }

        struct MotionBinding
        {
            public CombatLocomotionStateBinding state;
            public bool runtimeAvailable;
            public bool hasRootYaw;
            public bool hasPoseHeading;
            public bool needsPoseCorrection;
            public bool OwnsTurnYaw => hasRootYaw && state.role == CombatLocomotionStateRole.Turn;
        }

        struct LocomotionPoseClip
        {
            public AnimationClipPlayable clip;
            public RootMotionPoseSlot correction;
        }

        sealed class LocomotionBlendPose
        {
            public CombatLocomotionTransitionPlan plan;
            public AnimationLayerMixerPlayable layer;
            public AnimationMixerPlayable mixer;
            public LocomotionPoseClip source, target;
            public AvatarMask mask;
        }

        CombatLocomotionProfile motionProfile;
        int previewMotionLayer, runtimeMotionLayer;
        AnimationScriptPlayable locomotionPose;
        NativeArray<TransformStreamHandle> locomotionBranches;
        NativeArray<LocomotionCorrection> locomotionCorrections;
        NativeArray<byte> locomotionUseStreamRoot;
        readonly List<string> locomotionBranchPaths = new List<string>();
        readonly Dictionary<long, MotionBinding> motionBindings = new Dictionary<long, MotionBinding>();
        readonly Dictionary<string, NativeArray<TransformStreamHandle>> locomotionRootChains = new Dictionary<string, NativeArray<TransformStreamHandle>>();
        LocomotionBlendPose locomotionBlendPose;
        public Vector3 LocomotionDeltaPosition { get; private set; }
        public float LocomotionDeltaYaw { get; private set; }
        Vector3 runtimeRootDisplacement;
        float runtimeRootYaw, runtimeRootSeconds, runtimeRootYawSeconds;
        bool runtimeTurnOwnsYaw;
        static long MotionKey(int layer, int hash) => ((long)layer << 32) | (uint)hash;

        void PrepareLocomotionMotion(CombatLocomotionProfile profile)
        {
            if (motionProfile == profile) return;
            RemoveLocomotionMotion(); motionProfile = profile;
            previewMotionLayer = Mathf.Clamp(profile.states.Find(item => item != null)?.layer ?? 0, 0, ControllerLayerCount - 1);
            runtimeMotionLayer = Mathf.Clamp(profile.states.Find(item => item?.role == CombatLocomotionStateRole.Idle)?.layer ?? 0, 0, ControllerLayerCount - 1);
#if UNITY_EDITOR
            CombatLocomotionProfile.EditorPrepareMotion?.Invoke(profile, animator);
#endif
            foreach (var binding in profile.states)
            {
                var material = binding?.footstepProfile;
                var data = material ? material.rootMotion : null;
                if (!material || data == null || data.clip != material.clip) continue;
                var action = new CombatAction { clip = data.clip, duration = material.Duration,
                    motionSource = CombatMotionSource.BakedRootMotion, rootMotion = data };
                var errors = new List<string>(); CombatMotion.Validate(action, errors);
                if (errors.Count != 0) continue;
                bool hasRootYaw = data.samples.Exists(sample => Mathf.Abs(sample.yaw) > .001f);
                bool hasDisplacement = data.samples.Exists(sample => sample.position.sqrMagnitude > .00000001f);
                bool intentionallyStationary = binding.role == CombatLocomotionStateRole.Idle || binding.role == CombatLocomotionStateRole.Stop;
                bool needsPoseCorrection = !animator.isHuman && data.poseCompensationPaths?.Count > 0;
                bool matchingRig = animator.isHuman == data.clip.humanMotion &&
                    (!needsPoseCorrection || animator.transform.Find(data.motionRootPath));
                motionBindings[MotionKey(binding.layer, binding.StateHash)] = new MotionBinding
                {
                    state = binding,
                    runtimeAvailable = matchingRig && (hasRootYaw || hasDisplacement || intentionallyStationary),
                    hasRootYaw = hasRootYaw,
                    hasPoseHeading = needsPoseCorrection && data.poseCompensationSamples?.Exists(sample => Mathf.Abs(sample.yaw) > .001f) == true,
                    needsPoseCorrection = needsPoseCorrection
                };
                if (animator.isHuman || data.poseCompensationPaths == null) continue;
                if (!string.IsNullOrEmpty(data.motionRootPath) && !locomotionRootChains.ContainsKey(data.motionRootPath))
                {
                    var motionRoot = animator.transform.Find(data.motionRootPath);
                    if (motionRoot)
                    {
                        var chain = new List<Transform>();
                        for (var node = motionRoot; node && node != animator.transform; node = node.parent) chain.Add(node);
                        var handles = new NativeArray<TransformStreamHandle>(chain.Count, Allocator.Persistent);
                        for (int i = 0; i < chain.Count; i++) handles[i] = animator.BindStreamTransform(chain[i]);
                        locomotionRootChains[data.motionRootPath] = handles;
                    }
                }
                foreach (var path in data.poseCompensationPaths)
                    if (!locomotionBranchPaths.Contains(path)) locomotionBranchPaths.Add(path);
            }
            if (locomotionBranchPaths.Count == 0) return;
            var branches = new List<Transform>();
            foreach (var path in locomotionBranchPaths)
            {
                var node = animator.transform.Find(path);
                if (!node || node.parent != animator.transform)
                { AnimationFailure("移动素材的骨架分支与当前模型不匹配，请重新打开移动衔接预览", CombatRuntimeDiagnosticCategory.Movement); return; }
                branches.Add(node);
            }
            locomotionBranches = new NativeArray<TransformStreamHandle>(branches.Count, Allocator.Persistent);
            locomotionCorrections = new NativeArray<LocomotionCorrection>(branches.Count, Allocator.Persistent);
            locomotionUseStreamRoot = new NativeArray<byte>(branches.Count, Allocator.Persistent);
            for (int i = 0; i < branches.Count; i++) locomotionBranches[i] = animator.BindStreamTransform(branches[i]);
            var job = new LocomotionPoseJob { branches = locomotionBranches, corrections = locomotionCorrections, useStreamRoot = locomotionUseStreamRoot };
            locomotionPose = AnimationScriptPlayable.Create(graph, job, 1);
            layers.DisconnectInput(0);
            graph.Connect(controller, 0, locomotionPose, 0); locomotionPose.SetInputWeight(0, 1);
            graph.Connect(locomotionPose, 0, layers, 0); layers.SetInputWeight(0, 1);
            UpdateLocomotionPoseJob();
        }

        CombatMotionPose ControllerCorrection(AnimatorStateInfo state, int layer, string path)
        {
            if (!motionBindings.TryGetValue(MotionKey(layer, state.fullPathHash), out var binding)) return default;
            var material = binding.state.footstepProfile; var data = material.rootMotion;
            if (data.poseCompensationPaths?.Contains(path) != true) return default;
            float time = Mathf.Max(0, state.normalizedTime * material.Duration);
            time = material.looping ? Mathf.Repeat(time, material.Duration) : Mathf.Min(time, material.Duration);
            return CombatMotion.SamplePoseCompensation(data, time);
        }

        void UpdateLocomotionPoseJob()
        {
            if (!locomotionPose.IsValid()) return;
            int visibleLayers = 1;
            for (int layer = 1; layer < ControllerLayerCount; layer++) if (controller.GetLayerWeight(layer) > 0) visibleLayers++;
            motionBindings.TryGetValue(MotionKey(0, controller.GetCurrentAnimatorStateInfo(0).fullPathHash), out var sourceBinding);
            motionBindings.TryGetValue(MotionKey(0, controller.GetNextAnimatorStateInfo(0).fullPathHash), out var targetBinding);
            var sourceData = sourceBinding.state?.footstepProfile.rootMotion;
            var targetData = controller.IsInTransition(0) ? targetBinding.state?.footstepProfile.rootMotion : sourceData;
            string rootPath = sourceData?.motionRootPath;
            NativeArray<TransformStreamHandle> rootChain = default;
            bool hasRoot = rootPath != null && locomotionRootChains.TryGetValue(rootPath, out rootChain);
            bool sharedRoot = visibleLayers == 1 && hasRoot && targetData?.motionRootPath == rootPath;
            for (int i = 0; i < locomotionBranchPaths.Count; i++)
            {
                Vector3 position = Vector3.zero; Quaternion rotation = Quaternion.identity;
                for (int layer = 0; layer < ControllerLayerCount; layer++)
                {
                    float weight = layer == 0 ? 1 : controller.GetLayerWeight(layer);
                    if (weight <= 0) continue;
                    var source = ControllerCorrection(controller.GetCurrentAnimatorStateInfo(layer), layer, locomotionBranchPaths[i]);
                    var target = controller.IsInTransition(layer) ?
                        ControllerCorrection(controller.GetNextAnimatorStateInfo(layer), layer, locomotionBranchPaths[i]) : source;
                    float blendWeight = controller.IsInTransition(layer) ? Mathf.Clamp01(controller.GetAnimatorTransitionInfo(layer).normalizedTime) : 0;
                    // Each clip corrects only its verified branches. In-place targets and
                    // stationary attachments never inherit another skeleton's correction.
                    position = Vector3.Lerp(position, Vector3.Lerp(source.position, target.position, blendWeight), weight);
                    rotation = Quaternion.Slerp(rotation, Quaternion.Slerp(source.rotation, target.rotation, blendWeight), weight);
                }
                locomotionCorrections[i] = new LocomotionCorrection { position = position, inverseHeading = Quaternion.Inverse(rotation) };
                locomotionUseStreamRoot[i] = (byte)(sharedRoot && sourceData.poseCompensationPaths?.Contains(locomotionBranchPaths[i]) == true &&
                    targetData.poseCompensationPaths?.Contains(locomotionBranchPaths[i]) == true ? 1 : 0);
            }
            var job = locomotionPose.GetJobData<LocomotionPoseJob>();
            job.rootChain = rootChain;
            locomotionPose.SetJobData(job);
            UpdateLocomotionBlendPose(visibleLayers == 1);
        }

        void UpdateLocomotionBlendPose(bool onlyBaseLayerVisible)
        {
            var plan = locomotionPlan;
            if (!onlyBaseLayerVisible || plan?.Source == null || plan.Target == null || plan.Target.layer != 0 || !controller.IsInTransition(0))
            { RemoveLocomotionBlendPose(); return; }
            var motion = CurrentMotionLayer(0);
            if (motion.target.weight <= 0 || motion.target.weight >= 1 ||
                motion.source.state.fullPathHash != plan.Source.StateHash || motion.target.state.fullPathHash != plan.Target.StateHash ||
                !motionBindings.TryGetValue(MotionKey(0, plan.Source.StateHash), out var source) ||
                !motionBindings.TryGetValue(MotionKey(0, plan.Target.StateHash), out var target) ||
                !(source.hasPoseHeading || target.hasPoseHeading))
            { RemoveLocomotionBlendPose(); return; }

            if (locomotionBlendPose?.plan != plan)
            {
                RemoveLocomotionBlendPose();
                CreateLocomotionBlendPose(plan, source.state.footstepProfile.rootMotion, target.state.footstepProfile.rootMotion);
            }
            var pose = locomotionBlendPose;
            SampleLocomotionPoseClip(pose.source, source.state.footstepProfile, motion.source.state);
            SampleLocomotionPoseClip(pose.target, target.state.footstepProfile, motion.target.state);
            pose.mixer.SetInputWeight(0, motion.source.weight);
            pose.mixer.SetInputWeight(1, motion.target.weight);
        }

        void CreateLocomotionBlendPose(CombatLocomotionTransitionPlan plan, CombatRootMotionData source, CombatRootMotionData target)
        {
            // Root and skeleton rotations can take opposite interpolation arcs when one
            // clip has turned 180 degrees. Strip each clip's root before mixing its pose.
            // Only replace the affected branch transforms. The Controller still evaluates
            // its states, child bones and curves, and drives the actual motion trajectory.
            var pose = new LocomotionBlendPose
            {
                plan = plan,
                layer = AnimationLayerMixerPlayable.Create(graph, 2),
                mixer = AnimationMixerPlayable.Create(graph, 2),
                mask = new AvatarMask { hideFlags = HideFlags.HideAndDontSave }
            };
            locomotionBlendPose = pose;
            pose.source = ConnectLocomotionPoseClip(pose.mixer, 0, source);
            pose.target = ConnectLocomotionPoseClip(pose.mixer, 1, target);
            var paths = new List<string>();
            foreach (string path in locomotionBranchPaths)
                if (source.poseCompensationPaths?.Contains(path) == true || target.poseCompensationPaths?.Contains(path) == true)
                    paths.Add(path);
            pose.mask.transformCount = paths.Count;
            for (int i = 0; i < paths.Count; i++)
            {
                pose.mask.SetTransformPath(i, paths[i]);
                pose.mask.SetTransformActive(i, true);
            }
            pose.layer.SetLayerMaskFromAvatarMask(1, pose.mask);
            layers.DisconnectInput(0);
            graph.Connect(locomotionPose, 0, pose.layer, 0);
            graph.Connect(pose.mixer, 0, pose.layer, 1);
            pose.layer.SetInputWeight(0, 1);
            pose.layer.SetInputWeight(1, 1);
            graph.Connect(pose.layer, 0, layers, 0);
            layers.SetInputWeight(0, 1);
        }

        LocomotionPoseClip ConnectLocomotionPoseClip(AnimationMixerPlayable blend, int index, CombatRootMotionData data)
        {
            var item = new LocomotionPoseClip { clip = AnimationClipPlayable.Create(graph, data.clip) };
            item.clip.SetSpeed(0);
            if (data.poseCompensationPaths?.Count > 0)
            {
                var branches = data.poseCompensationPaths.ConvertAll(path => animator.transform.Find(path)).ToArray();
                locomotionRootChains.TryGetValue(data.motionRootPath, out var rootChain);
                item.correction = CreateRootMotionPose(item.clip, data, branches, 0, rootChain);
                graph.Connect(item.correction.playable, 0, blend, index);
            }
            else graph.Connect(item.clip, 0, blend, index);
            return item;
        }

        static void SampleLocomotionPoseClip(LocomotionPoseClip item, CombatFootstepProfile material, AnimatorStateInfo state)
        {
            float time = Mathf.Max(0, state.normalizedTime * material.Duration);
            if (!material.looping) time = Mathf.Min(time, material.Duration);
            item.clip.SetTime(time);
            if (item.correction != null)
            {
                float localTime = material.looping ? Mathf.Repeat(time, material.Duration) : time;
                item.correction.playable.SetJobData(PoseJob(item.correction, localTime));
            }
        }

        void RemoveLocomotionBlendPose()
        {
            var pose = locomotionBlendPose;
            if (pose == null) return;
            layers.DisconnectInput(0);
            pose.layer.DisconnectInput(0);
            graph.DestroySubgraph(pose.layer);
            graph.Connect(locomotionPose, 0, layers, 0);
            layers.SetInputWeight(0, 1);
            DisposeLocomotionBlendPose();
        }

        void DisposeLocomotionBlendPose()
        {
            var pose = locomotionBlendPose;
            if (pose == null) return;
            if (pose.source.correction is { } from && from.handles.IsCreated) from.handles.Dispose();
            if (pose.target.correction is { } to && to.handles.IsCreated) to.handles.Dispose();
            if (Application.isPlaying) Object.Destroy(pose.mask);
            else Object.DestroyImmediate(pose.mask);
            locomotionBlendPose = null;
        }

        struct MotionState
        {
            public AnimatorStateInfo state;
            public float weight;
        }
        struct MotionLayer
        {
            public MotionState source, target;
        }
        MotionLayer CurrentMotionLayer(int layer)
        {
            bool transitioning = controller.IsInTransition(layer);
            float weight = transitioning ? Mathf.Clamp01(controller.GetAnimatorTransitionInfo(layer).normalizedTime) : 0;
            return new MotionLayer
            {
                source = new MotionState { state = controller.GetCurrentAnimatorStateInfo(layer), weight = 1 - weight },
                target = transitioning ? new MotionState { state = controller.GetNextAnimatorStateInfo(layer), weight = weight } : default
            };
        }
        void EvaluateControllerGraph(float delta)
        {
            if (!motionProfile || !HasController) { EvaluatePoseGraph(delta); return; }
            bool sameLayer = previewMotionLayer == runtimeMotionLayer;
            var previewBefore = delta > 0 ? CurrentMotionLayer(previewMotionLayer) : default;
            var runtimeBefore = delta > 0 && !sameLayer ? CurrentMotionLayer(runtimeMotionLayer) : default;
            EvaluatePoseGraph(delta);
            // Read actual Controller phase after evaluation, then correct that pose without
            // advancing its clock again. This also handles zero-duration transitions.
            if (locomotionPose.IsValid()) { UpdateLocomotionPoseJob(); EvaluatePoseGraph(0); }
            if (delta <= 0) return;
            SampleMotionLayer(previewMotionLayer, previewBefore, delta, true, sameLayer);
            if (!sameLayer) SampleMotionLayer(runtimeMotionLayer, runtimeBefore, delta, false, true);
        }
        void SampleMotionLayer(int layer, MotionLayer before, float delta, bool preview, bool runtime)
        {
            var after = CurrentMotionLayer(layer);
            int targetHash = after.target.state.fullPathHash;
            bool targetContinues = targetHash != 0 && targetHash == before.target.state.fullPathHash;
            bool targetBecameSource = !targetContinues && before.target.state.fullPathHash != 0 &&
                before.target.state.fullPathHash == after.source.state.fullPathHash;
            bool sourceContinues = !targetBecameSource && before.source.state.fullPathHash == after.source.state.fullPathHash;
            // A turn owns the actor's heading from its entry frame. Fading in its pose
            // must not discard part of the authored angle or add the old clip's yaw.
            int activeHash = targetHash != 0 ? targetHash : after.source.state.fullPathHash;
            motionBindings.TryGetValue(MotionKey(layer, activeHash), out var turn);
            if (!turn.OwnsTurnYaw) turn = default;
            AccumulateLocomotionMotion(layer, after.source, targetBecameSource ? before.target : sourceContinues ? before.source : default, delta, preview, runtime, turn);
            AccumulateLocomotionMotion(layer, after.target, targetContinues ? before.target : default, delta, preview, runtime, turn);
            if (!sourceContinues) AccumulateOutgoingMotion(layer, before.source, delta, preview, runtime, turn);
            if (!targetContinues && !targetBecameSource) AccumulateOutgoingMotion(layer, before.target, delta, preview, runtime, turn);
        }
        void AccumulateLocomotionMotion(int layer, MotionState state, MotionState old, float delta, bool preview, bool runtime, MotionBinding turn)
        {
            if (state.state.fullPathHash == 0 || !motionBindings.TryGetValue(MotionKey(layer, state.state.fullPathHash), out var binding)) return;
            var material = binding.state.footstepProfile;
            float time = Mathf.Max(0, state.state.normalizedTime * material.Duration);
            bool known = old.state.fullPathHash == state.state.fullPathHash;
            float before = known ? Mathf.Max(0, old.state.normalizedTime * material.Duration) :
                Mathf.Max(0, time - delta * state.state.speed * state.state.speedMultiplier);
            if (time < before) return;
            AddLocomotionDelta(binding, before, time, (old.weight + state.weight) * .5f, delta, preview, runtime, turn);
        }
        void AccumulateOutgoingMotion(int layer, MotionState old, float delta, bool preview, bool runtime, MotionBinding turn)
        {
            if (old.weight <= 0 || !motionBindings.TryGetValue(MotionKey(layer, old.state.fullPathHash), out var binding)) return;
            var material = binding.state.footstepProfile;
            float before = Mathf.Max(0, old.state.normalizedTime * material.Duration);
            AddLocomotionDelta(binding, before, before + delta * old.state.speed * old.state.speedMultiplier, old.weight * .5f, delta, preview, runtime, turn);
        }
        void AddLocomotionDelta(MotionBinding binding, float before, float time, float weight, float delta, bool preview, bool runtime, MotionBinding turn)
        {
            bool baked = runtime && UsesRuntimeRootMotion(binding);
            bool isActiveTurn = binding.state == turn.state;
            if ((!isActiveTurn && weight <= 0) || (!preview && !baked)) return;
            var material = binding.state.footstepProfile;
            var oldPose = CombatMotion.SampleLocomotion(material.rootMotion, before, material.looping);
            var pose = CombatMotion.SampleLocomotion(material.rootMotion, time, material.looping);
            var local = Quaternion.Inverse(oldPose.rotation) * (pose.position - oldPose.position);
            var displacement = animator.transform.rotation * local * weight;
            float yaw = pose.yaw - oldPose.yaw;
            float turnWeight = turn.state == null ? weight : isActiveTurn ? 1 : 0;
            if (preview)
            {
                LocomotionDeltaPosition += displacement;
                LocomotionDeltaYaw += yaw * turnWeight;
            }
            if (baked)
            {
                bool useTurnYaw = turn.state != null && UsesRuntimeRootMotion(turn);
                runtimeRootDisplacement += displacement;
                runtimeRootYaw += yaw * (useTurnYaw ? turnWeight : weight);
                runtimeRootSeconds += weight * delta;
                if (binding.hasRootYaw) runtimeRootYawSeconds += weight * delta;
                runtimeTurnOwnsYaw |= useTurnYaw && isActiveTurn;
            }
        }
        bool UsesRuntimeRootMotion(MotionBinding binding) => binding.runtimeAvailable &&
            binding.state.motionSource == CombatLocomotionMotionSource.BakedRootMotion &&
            (!binding.needsPoseCorrection || locomotionPose.IsValid());

        internal bool HasLocomotionRootMotion(CombatLocomotionStateBinding binding) => binding != null &&
            motionBindings.TryGetValue(MotionKey(binding.layer, binding.StateHash), out var motion) && UsesRuntimeRootMotion(motion);

        internal bool HasLocomotionTurnRootYaw(CombatLocomotionStateBinding binding) => binding != null &&
            motionBindings.TryGetValue(MotionKey(binding.layer, binding.StateHash), out var motion) && motion.OwnsTurnYaw && UsesRuntimeRootMotion(motion);

        /// <summary>Mixes the manual increment with the baked movement from the preceding graph step.</summary>
        public void ApplyLocomotionRootMotion(float delta, bool scriptedTurn, ref Vector3 displacement, ref float yaw)
        {
            if (delta <= 0 || (!runtimeTurnOwnsYaw && runtimeRootSeconds <= 0)) return;
            // Only the manual share of a blend uses velocity; the baked share already has distance.
            displacement = displacement * (1 - Mathf.Clamp01(runtimeRootSeconds / delta)) + runtimeRootDisplacement;
            if (runtimeTurnOwnsYaw) yaw = 0;
            else if (scriptedTurn) yaw *= 1 - Mathf.Clamp01(runtimeRootYawSeconds / delta);
            yaw += runtimeRootYaw;
        }

        void ResetLocomotionMotionDelta()
        {
            LocomotionDeltaPosition = runtimeRootDisplacement = Vector3.zero;
            LocomotionDeltaYaw = runtimeRootYaw = runtimeRootSeconds = runtimeRootYawSeconds = 0;
            runtimeTurnOwnsYaw = false;
        }
        void RemoveLocomotionMotion()
        {
            RemoveLocomotionBlendPose();
            if (locomotionPose.IsValid())
            {
                layers.DisconnectInput(0); graph.DestroyPlayable(locomotionPose);
                graph.Connect(controller, 0, layers, 0); layers.SetInputWeight(0, 1);
            }
            DisposeLocomotionMotion();
        }
        void DisposeLocomotionMotion()
        {
            DisposeLocomotionBlendPose();
            if (locomotionBranches.IsCreated) locomotionBranches.Dispose();
            if (locomotionCorrections.IsCreated) locomotionCorrections.Dispose();
            if (locomotionUseStreamRoot.IsCreated) locomotionUseStreamRoot.Dispose();
            foreach (var chain in locomotionRootChains.Values) if (chain.IsCreated) chain.Dispose();
            locomotionBranchPaths.Clear(); motionBindings.Clear(); locomotionRootChains.Clear();
            locomotionPose = default; motionProfile = null; ResetLocomotionMotionDelta();
        }
    }
}
