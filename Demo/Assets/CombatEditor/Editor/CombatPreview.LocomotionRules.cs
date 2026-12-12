using System;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview
    {
        CombatAction movementExitSource;
        CombatInterruptWindow movementExitWindow;
        CombatLocomotionStateBinding movementExitTarget;
        float movementExitCut, movementExitStart, movementExitSpeed;
        bool movementExitStarted;
        GameObject MovementExitActor => enemyDefinition ? target : player;
        CombatAnimationDriver MovementExitAnimation => enemyDefinition ? targetAnimation : playerAnimation;
        internal bool HasMovementExitPreview => movementExitTarget != null;
        internal string MovementExitTargetName => movementExitTarget?.displayName;
        internal float MovementExitTargetStart => movementExitStart;
        internal float MovementExitCutSeconds => movementExitCut / movementExitSource.playbackSpeed;
        internal float MovementExitBlendSeconds => movementExitWindow.blendSeconds;
        internal float MovementExitTargetWeight => !movementExitStarted ? 0 : MovementExitBlendSeconds <= 0 ? 1 :
            Mathf.Clamp01((transitionCursor - MovementExitCutSeconds) / MovementExitBlendSeconds);
        internal float MovementExitTargetTime
        {
            get
            {
                if (!movementExitStarted || !MovementExitAnimation.TryGetCurrentState(movementExitTarget.layer, out var state))
                    return movementExitStart;
                var material = movementExitTarget.footstepProfile;
                float phase = material.looping ? Mathf.Repeat(state.normalizedTime, 1) : Mathf.Clamp01(state.normalizedTime);
                return phase * material.Duration;
            }
        }
        internal float MovementExitDuration { get; private set; }

        internal bool SetMovementExitPreview(CombatLocomotionProfile profile, CombatAction source,
            CombatInterruptWindow window, float cut, float time, out string reason)
        {
            reason = "请为来源动作和目标状态绑定动画。";
            if (renderer == null || !profile || !profile.controller || source == null || !source.clip ||
                !CombatValidation.Finite(source.playbackSpeed) || source.playbackSpeed <= 0 || window?.movementExit == null) return false;
            if (!MovementExitActor || !MovementExitActor.GetComponentInChildren<Animator>())
            { reason = "预览模型缺少动画组件。"; return false; }
            if (!CombatValidation.Finite(cut) || !CombatValidation.Finite(window.start) || !CombatValidation.Finite(window.end) ||
                !CombatValidation.Finite(source.duration) || window.start < 0 || window.start > Mathf.Min(window.end, source.duration))
            { reason = "请选择有效的打断窗口和切换时刻。"; return false; }
            if (!window.movementExit.TryResolveTarget(profile, out var state, out float start, out reason)) return false;
            if (!window.movementExit.TryResolveEntrySpeed(0, out _, out reason)) return false;
            float sourceCut = Mathf.Clamp(cut, window.start, Mathf.Min(window.end, source.duration));
            float duration = state.footstepProfile.Duration;
            float remaining = state.footstepProfile.looping ? duration : Mathf.Max(0, duration - start);
            float targetDuration = Mathf.Max(1f / 60, Mathf.Max(window.blendSeconds, remaining / Mathf.Max(.01f, state.baselineSpeed)));
            float previewDuration = sourceCut / source.playbackSpeed + targetDuration;
            if (!CombatValidation.Finite(previewDuration))
            { reason = "衔接预览时长无效，请检查动画播放速度和混合时长。"; return false; }
            ClearPresentation();
            EndCameraShotPlacement();
            ResetEnemyPlayerPose();
            StopEnemyBrain();
            World?.Dispose(); World = null;
            Simulating = false;
            transition = null;
            TransitionPlaying = false;
            pose = null;
            locomotion = profile;
            movementExitSource = source;
            movementExitWindow = window.Copy();
            movementExitTarget = state;
            movementExitCut = sourceCut;
            movementExitStart = start;
            MovementExitDuration = previewDuration;
            if (!SeekMovementExitPreview(MovementExitCutSeconds, out reason)) return false;
            SetPath(sourcePath, ref sourcePathMesh, fraction => EnemyPreviewMotion(CombatMotion.Sample(source, fraction * movementExitCut)));
            SetPath(targetPath, ref targetPathMesh, fraction =>
            {
                AdvanceMovementExitPreview(MovementExitCutSeconds + fraction * targetDuration, out _);
                var actor = MovementExitActor.transform;
                return new CombatMotionPose(actor.position - actorOffset, actor.eulerAngles.y);
            });
            HideHitRanges();
            contactSphere.SetActive(false);
            return SeekMovementExitPreview(time, out reason);
        }

        bool SeekMovementExitPreview(float time, out string reason)
        {
            if (enemyDefinition) RebuildLocomotionDriver(target, ref targetAnimation);
            else RebuildLocomotionDriver();
            reason = "预览模型缺少动画组件。";
            if (MovementExitAnimation == null) { ClearMovementExitPreview(); return false; }
            if (enemyDefinition) player.transform.SetPositionAndRotation(actorOffset, Quaternion.identity);
            else target.transform.SetPositionAndRotation(PreviewTargetBase + actorOffset, Quaternion.Euler(0, targetFacing, 0));
            movementExitStarted = false;
            transitionCursor = 0;
            float cursor = CombatValidation.Finite(time) ? Mathf.Clamp(time, 0, MovementExitDuration) : 0;
            return AdvanceMovementExitPreview(cursor, out reason);
        }

        bool AdvanceMovementExitPreview(float time, out string reason)
        {
            reason = "";
            var animation = MovementExitAnimation;
            var actor = MovementExitActor.transform;
            if (!movementExitStarted)
            {
                float actionTime = Mathf.Min(time * movementExitSource.playbackSpeed, movementExitCut);
                var motion = EnemyPreviewMotion(CombatMotion.Sample(movementExitSource, actionTime));
                actor.SetPositionAndRotation(motion.position + actorOffset, motion.rotation);
                animation.Seek(movementExitSource, actionTime);
                transitionCursor = Mathf.Min(time, MovementExitCutSeconds);
                Cursor = actionTime;
                if (time < MovementExitCutSeconds) return true;
                var exit = movementExitWindow.movementExit;
                if (!animation.TryBeginMovementInterruptExit(locomotion, exit, movementExitWindow.blendSeconds,
                        out _, out _, out reason))
                { ClearMovementExitPreview(); return false; }
                exit.TryResolveEntrySpeed(MovementExitTargetSpeed, out movementExitSpeed, out _);
                animation.TryAdaptMovementAnimation(locomotion, movementExitTarget, movementExitSpeed, out _);
                movementExitStarted = true;
            }
            float remaining = time - transitionCursor;
            bool firstMovementStep = transitionCursor == MovementExitCutSeconds;
            const float step = 1f / 60;
            while (remaining > .000001f)
            {
                float delta = Mathf.Min(step, remaining);
                animation.Evaluate(delta);
                if (!firstMovementStep)
                    movementExitSpeed = CombatLocomotionSpeed.Approach(movementExitSpeed, MovementExitTargetSpeed, locomotion.control, delta);
                var displacement = actor.forward * (movementExitSpeed * delta);
                float yaw = 0;
                animation.ApplyLocomotionRootMotion(delta, false, ref displacement, ref yaw);
                actor.position += displacement;
                actor.Rotate(0, yaw, 0, Space.World);
                animation.TryAdaptMovementAnimation(locomotion, movementExitTarget, movementExitSpeed, out _);
                firstMovementStep = false;
                remaining -= delta;
            }
            transitionCursor = time;
            return true;
        }

        float MovementExitTargetSpeed => movementExitTarget.role == CombatLocomotionStateRole.Idle || movementExitTarget.role == CombatLocomotionStateRole.Stop
            ? 0 : CombatLocomotionSpeed.Target(locomotion.control, movementExitTarget);

        void ClearMovementExitPreview()
        {
            if (!HasMovementExitPreview) return;
            movementExitTarget = null;
            movementExitWindow = null;
            movementExitSource = null;
            locomotion = null;
            TransitionPlaying = false;
        }

        /// <summary>Deterministic pose preview for an explicitly selected saved rule.
        /// It validates the actual source/window, but does not invent an input or satisfy conditions.
        /// </summary>
        public bool SeekLocomotionRule(string ruleId, float sourceTime, float elapsed, out string reason, bool fromSourceStart = false)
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
            if (!CombatValidation.Finite(elapsed) || elapsed < 0 || !CombatValidation.Finite(sourceTime) || sourceTime < 0)
                return LocomotionFailed("预览请求／切换时间与播放时间必须是大于等于零的有限数值。", out reason);
            var errors = CombatLocomotionControllerValidation.Validate(locomotion);
            if (errors.Count > 0)
            {
                LocomotionConfigurationInvalid = true;
                return LocomotionFailed(string.Join("\n", errors), out reason);
            }
            var rule = locomotion.FindTransition(ruleId);
            if (rule == null) return LocomotionFailed("所选衔接规则不存在。", out reason);
            var source = locomotion.Find(rule.sourceId);
            if (source == null || !source.footstepProfile || source.footstepProfile.Duration <= 0)
                return LocomotionFailed("规则来源没有有效的脚步素材。", out reason);
            if (!source.footstepProfile.looping && sourceTime > source.footstepProfile.Duration)
                return LocomotionFailed("非循环来源的切点必须位于动画素材范围内。", out reason);
            if (fromSourceStart && rule.departureMode == CombatLocomotionDepartureMode.NextFootstep)
            {
                if (!CombatLocomotionDeparture.TryGetNextEvent(source.footstepProfile, rule.departureEvent,
                        sourceTime / source.footstepProfile.Duration, out float departure, out reason))
                    return LocomotionFailed(reason, out reason);
                sourceTime = departure * source.footstepProfile.Duration;
            }
            RebuildLocomotionDriver();
            if (playerAnimation == null)
                return LocomotionFailed("预览模型缺少动画组件，请选择带骨骼的导入模型。", out reason);
            transition = null;
            TransitionPlaying = false;
            Simulating = false;
            pose = null;
            World?.Dispose(); World = null;
            sourcePath.SetActive(false); targetPath.SetActive(false);
            hitSphere.SetActive(false); contactSphere.SetActive(false);
            player.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            if (!playerAnimation.TryPlayLocomotionState(locomotion, rule.sourceId, sourceTime / source.footstepProfile.Duration, out reason))
                return LocomotionFailed(reason, out reason);
            float sourceSpeed = LocomotionPlaybackSpeed(source);
            float targetSpeed = LocomotionPlaybackSpeed(locomotion.Find(rule.targetId));
            if (!playerAnimation.TryTransitionLocomotionRule(locomotion, ruleId, out var plan, out reason))
                return LocomotionFailed(reason, out reason);
            LocomotionPlan = plan;
            LocomotionDuration = Mathf.Min(10, Mathf.Max(rule.EffectiveSettings.blendSeconds + .5f, plan.Target.footstepProfile.Duration * 2));
            LocomotionReason = "";
            if (fromSourceStart)
                return SeekLocomotionSequence(sourceTime, sourceSpeed, targetSpeed, elapsed, () =>
                {
                    bool started = playerAnimation.TryTransitionLocomotionRule(locomotion, ruleId, out var actualPlan, out var failure);
                    LocomotionReason = failure;
                    if (started) LocomotionPlan = actualPlan;
                    return started;
                }, out reason);
            AdvanceLocomotion(Mathf.Min(elapsed, LocomotionDuration));
            return true;
        }
    }
}
