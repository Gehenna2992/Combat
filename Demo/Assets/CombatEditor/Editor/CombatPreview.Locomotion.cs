using System;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview
    {
        CombatLocomotionProfile locomotion;
        double locomotionCursor;
        public CombatLocomotionTransitionPlan LocomotionPlan { get; private set; }
        public float LocomotionCursor => (float)locomotionCursor;
        public float LocomotionDuration { get; private set; }
        public bool LocomotionPlaying { get; private set; }
        internal bool LocomotionConfigurationInvalid { get; private set; }
        public string LocomotionReason { get; private set; } = "";
        public float LocomotionCutTime { get; private set; }
        public float LocomotionSourceCut { get; private set; }
        Func<bool> locomotionPendingTransition;

        public void ConfigureFootstep(GameObject model)
        {
            Configure(null, model, 0);
            target.SetActive(false);
            player.name = "脚步素材预览";
            FocusActors();
        }

        public void ConfigureLocomotion(GameObject model, CombatLocomotionProfile profile)
        {
            Configure(null, model, 0);
            locomotion = profile;
            target.SetActive(false);
            player.name = "移动衔接预览";
            RebuildLocomotionDriver();
            FocusActors();
        }

        void RebuildLocomotionDriver()
        {
            RebuildLocomotionDriver(player, ref playerAnimation);
        }

        void RebuildLocomotionDriver(GameObject actor, ref CombatAnimationDriver animation)
        {
            animation?.Dispose();
            animation = null;
            var animator = actor ? actor.GetComponentInChildren<Animator>() : null;
            if (!animator || !locomotion || !locomotion.controller) return;
            animator.runtimeAnimatorController = locomotion.controller;
            animation = new CombatAnimationDriver(animator);
        }

        // Recreate the controller graph for each seek: traversing back through a state machine
        // must not depend on a preceding preview frame's transition or parameter history.
        public bool SeekLocomotion(string sourceId, string targetId, float sourceTime, float blendSeconds,
            float elapsed, bool synchronizeRate, out string reason, float targetAnchorTime = -1,
            CombatFoot anchorFoot = CombatFoot.Left, bool fromSourceStart = false)
        {
            LocomotionPlaying = false;
            LocomotionPlan = null;
            locomotionCursor = 0;
            LocomotionDuration = 0;
            LocomotionCutTime = LocomotionSourceCut = 0; locomotionPendingTransition = null;
            LocomotionConfigurationInvalid = false;
            reason = "";
            if (renderer == null || !locomotion || !locomotion.controller)
                return LocomotionFailed("请指定移动状态绑定与动画控制器。", out reason);
            if (!CombatValidation.Finite(elapsed) || elapsed < 0 ||
                !CombatValidation.Finite(sourceTime) || sourceTime < 0)
                return LocomotionFailed("预览切换时间与播放时间必须是大于等于零的有限数值。", out reason);
            var errors = CombatLocomotionControllerValidation.Validate(locomotion);
            if (errors.Count != 0)
            {
                LocomotionConfigurationInvalid = true;
                return LocomotionFailed(string.Join("\n", errors), out reason);
            }
            var source = locomotion.Find(sourceId);
            if (source == null || !source.footstepProfile || source.footstepProfile.Duration <= 0)
                return LocomotionFailed("来源状态没有有效的脚步配置。", out reason);
            if (!source.footstepProfile.looping && sourceTime > source.footstepProfile.Duration)
                return LocomotionFailed("非循环来源的切点必须位于动画素材范围内。", out reason);
            RebuildLocomotionDriver();
            if (playerAnimation == null)
                return LocomotionFailed("预览模型缺少动画组件，请选择带骨骼的导入模型。", out reason);
            transition = null;
            TransitionPlaying = false;
            Simulating = false;
            pose = null;
            World?.Dispose(); World = null;
            sourcePath.SetActive(false); targetPath.SetActive(false);
            HideHitRanges(); contactSphere.SetActive(false);
            player.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            if (!playerAnimation.TryPlayLocomotionState(locomotion, sourceId,
                    sourceTime / source.footstepProfile.Duration, out reason))
                return LocomotionFailed(reason, out reason);
            float sourceSpeed = LocomotionPlaybackSpeed(source);
            float targetSpeed = LocomotionPlaybackSpeed(locomotion.Find(targetId));
            if (!playerAnimation.TryTransitionLocomotion(locomotion, targetId, blendSeconds, synchronizeRate,
                    out var plan, out reason, targetAnchorTime, anchorFoot))
                return LocomotionFailed(reason, out reason);
            LocomotionPlan = plan;
            LocomotionDuration = Mathf.Min(10, Mathf.Max(blendSeconds + .5f, plan.Target.footstepProfile.Duration * 2));
            LocomotionReason = "";
            if (fromSourceStart)
                return SeekLocomotionSequence(sourceTime, sourceSpeed, targetSpeed, elapsed, () =>
                {
                    bool started = playerAnimation.TryTransitionLocomotion(locomotion, targetId, blendSeconds, synchronizeRate,
                        out var actualPlan, out var failure, targetAnchorTime, anchorFoot);
                    LocomotionReason = failure;
                    if (started) LocomotionPlan = actualPlan;
                    return started;
                }, out reason);
            AdvanceLocomotion(Mathf.Min(elapsed, LocomotionDuration));
            return true;
        }

        float LocomotionPlaybackSpeed(CombatLocomotionStateBinding binding)
        {
            if (binding == null) return 1;
            float multiplier = 1;
            if (!string.IsNullOrWhiteSpace(binding.speedParameter)) playerAnimation.TryGetFloat(binding.speedParameter, out multiplier);
            return binding.baselineSpeed * multiplier;
        }

        // Plan at the cut first, then replay the source from zero. This keeps seeking and
        // forward playback on the same Controller path without firing a transition early.
        bool SeekLocomotionSequence(float sourceTime, float sourceSpeed, float originalTargetSpeed,
            float elapsed, Func<bool> startTransition, out string reason)
        {
            reason = "";
            var plan = LocomotionPlan;
            LocomotionSourceCut = sourceTime;
            LocomotionCutTime = sourceTime / sourceSpeed;
            float remaining = plan.Target.footstepProfile.looping ? plan.Target.footstepProfile.Duration :
                Mathf.Max(0, plan.Target.footstepProfile.Duration - plan.TargetTime);
            float coordinatedSpeed = plan.Target.baselineSpeed * plan.TargetSpeedMultiplier;
            float blendPlayback = plan.SynchronizesRate ? Mathf.Min(plan.BlendSeconds, remaining / coordinatedSpeed) : 0;
            float targetSeconds = blendPlayback + Mathf.Max(0, remaining - coordinatedSpeed * blendPlayback) / originalTargetSpeed;
            LocomotionDuration = LocomotionCutTime + Mathf.Max(plan.BlendSeconds, targetSeconds);
            if (!CombatValidation.Finite(LocomotionDuration) || !CombatValidation.Finite(LocomotionCutTime))
                return LocomotionFailed("来源或目标动画的实际播放速度无效。", out reason);
            if (LocomotionCutTime > 0)
            {
                RebuildLocomotionDriver();
                player.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                if (!playerAnimation.TryPlayLocomotionState(locomotion, plan.Source.id, 0, out reason))
                    return LocomotionFailed(reason, out reason);
                locomotionPendingTransition = startTransition;
            }
            AdvanceLocomotion(Mathf.Min(elapsed, LocomotionDuration));
            if (LocomotionPlan == null) { reason = LocomotionReason; return false; }
            return true;
        }

        bool LocomotionFailed(string value, out string reason)
        {
            reason = value;
            LocomotionReason = value;
            LocomotionPlaying = false; LocomotionPlan = null; locomotionPendingTransition = null;
            return false;
        }

        // A bounded step gives the same controller evaluation path for scrub and playback.
        void AdvanceLocomotion(float seconds)
        {
            seconds = Mathf.Max(0, seconds);
            if (locomotionPendingTransition != null)
            {
                double timeToCut = Math.Max(0, LocomotionCutTime - locomotionCursor);
                EvaluateLocomotion((float)Math.Min(seconds, timeToCut));
                if (seconds < timeToCut) return;
                locomotionCursor = LocomotionCutTime;
                seconds = (float)(seconds - timeToCut);
                var start = locomotionPendingTransition; locomotionPendingTransition = null;
                // The stepped Animator clock can drift off an exact window boundary or foot marker.
                // Sample the authored cut pose at zero delta, preserving the world motion already applied.
                var source = LocomotionPlan.Source;
                float phase = LocomotionSourceCut / source.footstepProfile.Duration;
                if (TryGetLocomotionState(source.layer, out var state, out _, out bool blending) && !blending &&
                    state.fullPathHash == source.StateHash && state.normalizedTime != phase &&
                    !playerAnimation.TryPlayLocomotionState(locomotion, source.id, phase, out var reason))
                { LocomotionFailed(reason, out _); return; }
                if (!start()) { LocomotionPlan = null; LocomotionPlaying = false; return; }
            }
            EvaluateLocomotion(seconds);
        }

        void EvaluateLocomotion(float seconds)
        {
            const float step = 1f / 120;
            int steps = Mathf.FloorToInt(seconds / step);
            for (int i = 0; i < steps; i++) EvaluateLocomotionStep(step);
            float remainder = Mathf.Max(0, seconds - steps * step);
            if (remainder > .000001f) EvaluateLocomotionStep(remainder);
            locomotionCursor += seconds;
        }

        void EvaluateLocomotionStep(float delta)
        {
            playerAnimation.Evaluate(delta);
            player.transform.position += playerAnimation.LocomotionDeltaPosition;
            player.transform.Rotate(0, playerAnimation.LocomotionDeltaYaw, 0, Space.World);
        }

        public void PlayLocomotion()
        {
            if (LocomotionPlan != null && (locomotionCursor < LocomotionDuration || locomotionPendingTransition != null))
                LocomotionPlaying = true;
        }
        public void PauseLocomotion() => LocomotionPlaying = false;
        public void TickLocomotion(float delta)
        {
            if (!LocomotionPlaying || LocomotionPlan == null || !CombatValidation.Finite(delta) || delta < 0) return;
            AdvanceLocomotion((float)Math.Min(delta, Math.Max(0, LocomotionDuration - locomotionCursor)));
            if (locomotionPendingTransition == null && locomotionCursor >= LocomotionDuration - .00001f) LocomotionPlaying = false;
        }
        public bool TryGetLocomotionState(int layer, out AnimatorStateInfo state, out AnimatorStateInfo next,
            out bool transitioning)
        {
            state = default; next = default; transitioning = false;
            return playerAnimation != null && playerAnimation.TryGetCurrentState(layer, out state) &&
                playerAnimation.TryGetNextState(layer, out next) &&
                playerAnimation.TryGetTransitionState(layer, out transitioning);
        }
        void ResetLocomotion()
        {
            locomotion = null;
            LocomotionPlan = null;
            LocomotionPlaying = false;
            locomotionCursor = 0;
            LocomotionDuration = 0;
            LocomotionReason = "";
            LocomotionCutTime = LocomotionSourceCut = 0; locomotionPendingTransition = null;
        }
    }
}
