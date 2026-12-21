using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace CombatEditor
{
    // A manually evaluated graph retains the locomotion controller beneath directly mixed combat clips.
    public sealed partial class CombatAnimationDriver : IDisposable
    {
        public const int MaximumClipSlots = 16;
        readonly Animator animator;
        readonly RuntimeAnimatorController previousController;
        readonly bool previousRootMotion;
        readonly AnimatorCullingMode previousCulling;
        readonly Dictionary<int, AnimatorControllerParameterType> parameters = new Dictionary<int, AnimatorControllerParameterType>();
        PlayableGraph graph;
        AnimationMixerPlayable mixer;
        AnimationLayerMixerPlayable layers;
        AnimatorControllerPlayable controller;
        readonly List<AnimationClipPlayable> clips = new List<AnimationClipPlayable>();
        readonly List<float> weights = new List<float>();
        readonly List<float> initial = new List<float>();
        readonly List<CombatAction> definitions = new List<CombatAction>();
        int incoming = -1;
        long incomingSerial;
        float blend, elapsed, layerWeight, initialLayerWeight, fadeStartWeight, fadeSeconds = .15f;
        AnimationCurve blendCurve;
        bool hasOutgoing, fadingOut, disposed;
        CombatActionInstance deathPose;
        AvatarMask fullMask;
        bool locomotionCoordinating;
        int locomotionLayer, locomotionTargetHash, locomotionSpeedHash;
        float locomotionSavedMultiplier, locomotionElapsed;
        CombatLocomotionTransitionPlan locomotionPlan;
        public bool IsCoordinatingLocomotion => locomotionCoordinating;
        public string LastLocomotionReason { get; private set; } = "";
        public CombatLocomotionTransitionPlan ActiveLocomotionPlan => locomotionPlan;
        public int PlayableCount => graph.IsValid() ? graph.GetPlayableCount() : 0;
        public int ActiveClipCount { get { int count = 0; foreach (var clip in clips) if (clip.IsValid()) count++; return count; } }
        public float CombatLayerWeight => layerWeight;
        public float IncomingWeight => incoming >= 0 && incoming < weights.Count ? weights[incoming] : 0;
        public bool HasController => controller.IsValid();
        public int ControllerParameterCount => HasController ? controller.GetParameterCount() : 0;
        public int ControllerLayerCount => HasController ? controller.GetLayerCount() : 0;
        public int DiscardedClipCount { get; private set; }

        public CombatAnimationDriver(Animator animator)
        {
            this.animator = animator;
            if (!animator) return;
            previousRootMotion = animator.applyRootMotion;
            previousCulling = animator.cullingMode;
            previousController = animator.runtimeAnimatorController;
            animator.runtimeAnimatorController = null;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            graph = PlayableGraph.Create("战斗动作混合");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            mixer = AnimationMixerPlayable.Create(graph, 0);
            layers = AnimationLayerMixerPlayable.Create(graph, 2);
            graph.Connect(mixer, 0, layers, 1);
            layers.SetInputWeight(1, 0);
            if (previousController)
            {
                controller = AnimatorControllerPlayable.Create(graph, previousController);
                graph.Connect(controller, 0, layers, 0);
                layers.SetInputWeight(0, 1);
                for (int i = 0; i < controller.GetParameterCount(); i++)
                {
                    var parameter = controller.GetParameter(i);
                    parameters[parameter.nameHash] = parameter.type;
                }
            }
            var output = AnimationPlayableOutput.Create(graph, "动作姿态", animator);
            output.SetSourcePlayable(layers);
            graph.Play();
            Evaluate(0);
        }

        public void Play(CombatActionStart start)
        {
            if (!graph.IsValid() || start.instance == null)
            { if (RuntimeDiagnostics.Enabled) AnimationFailure("战斗动画未播放：" + (!graph.IsValid() ? "播放图未就绪或已释放" : "动作实例为空")); return; }
            var action = start.instance.Definition;
            if (action == null || !action.clip)
            { if (RuntimeDiagnostics.Enabled) AnimationFailure("战斗动画未播放：动作「" + (action?.displayName ?? "未命名") + "」没有绑定动画片段；已有战斗姿态将淡出"); BeginFade(); return; }
            fadingOut = false;
            initialLayerWeight = layerWeight;
            for (int i = 0; i < clips.Count; i++)
                if (clips[i].IsValid() && weights[i] <= .00001f) Remove(i);
            int slot = -1;
            for (int i = 0; i < clips.Count; i++) if (!clips[i].IsValid()) { slot = i; break; }
            if (slot < 0 && clips.Count >= MaximumClipSlots)
            {
                // Bound pathological interruption streams. Only at the cap discard the least influential pose.
                slot = 0;
                for (int i = 1; i < weights.Count; i++) if (weights[i] < weights[slot]) slot = i;
                Remove(slot);
                DiscardedClipCount++;
                if (RuntimeDiagnostics.Enabled) RuntimeDiagnostics.Record(diagnosticTime, CombatRuntimeDiagnosticSeverity.Warning, "连续动画打断达到片段上限，已移除权重最低的混合来源", "片段上限：" + MaximumClipSlots);
            }
            if (slot < 0)
            {
                // Preserve weighted outgoing poses during rapid interruptions, instead of evicting a live clip.
                slot = clips.Count;
                clips.Add(default); weights.Add(0); initial.Add(0); definitions.Add(null);
                mixer.SetInputCount(clips.Count);
            }
            float total = 0;
            for (int i = 0; i < weights.Count; i++) total += weights[i];
            hasOutgoing = total > .000001f;
            for (int i = 0; i < weights.Count; i++) initial[i] = hasOutgoing ? weights[i] / total : 0;
            incoming = slot;
            incomingSerial = start.instance.Serial;
            definitions[slot] = action;
            clips[slot] = AnimationClipPlayable.Create(graph, action.clip);
            clips[slot].SetApplyFootIK(true);
            clips[slot].SetSpeed(0);
            clips[slot].SetTime(action.clipStart + Mathf.Clamp(start.instance.Time, 0, action.duration));
            ConnectRootMotionPose(slot, action);
            elapsed = 0;
            blend = hasOutgoing || HasController ? Mathf.Max(0, start.blendSeconds) : 0;
            blendCurve = CombatBlend.Copy(start.blendCurve);
            diagnosticBlendPending = blend > 0;
            layers.SetLayerMaskFromAvatarMask(1, action.mask ? action.mask : FullMask());
            if (RuntimeDiagnostics.Enabled) RecordAnimation("播放战斗动画「" + action.displayName + "」→「" + action.clip.name + "」",
                "动作标识：" + action.id + " · 执行编号：" + incomingSerial + " · 混合 " + Number(blend) + " 秒 · 素材切入 " + Number(clips[slot].GetTime()) + " 秒 · 遮罩：" + (action.mask ? action.mask.name : "全身"));
            Evaluate(0, start.instance);
        }

        AvatarMask FullMask()
        {
            if (!fullMask)
            {
                fullMask = new AvatarMask { hideFlags = HideFlags.HideAndDontSave };
                for (int i = 0; i < (int)AvatarMaskBodyPart.LastBodyPart; i++) fullMask.SetHumanoidBodyPartActive((AvatarMaskBodyPart)i, true);
                // Clip bindings are relative to the Animator, including when the character is nested.
                // AddTransformPath includes the Animator's name under a parent and would mask out generic bones.
                var transforms = animator.GetComponentsInChildren<Transform>(true);
                fullMask.transformCount = transforms.Length;
                for (int i = 0; i < transforms.Length; i++)
                {
                    var segments = new List<string>();
                    for (var item = transforms[i]; item && item != animator.transform; item = item.parent) segments.Add(item.name);
                    segments.Reverse();
                    fullMask.SetTransformPath(i, string.Join("/", segments));
                    fullMask.SetTransformActive(i, true);
                }
            }
            return fullMask;
        }

        public void Evaluate(float delta, CombatActionInstance current = null)
        {
            ResetLocomotionMotionDelta();
            if (!graph.IsValid() || !CombatValidation.Finite(delta) || delta < 0) return;
            diagnosticTime += delta;
            elapsed += delta;
            float t = CombatBlend.Evaluate(blendCurve, blend <= 0 ? 1 : elapsed / blend);
            layerWeight = fadingOut ? fadeStartWeight * (1 - (fadeSeconds <= 0 ? 1 : Mathf.Clamp01(elapsed / fadeSeconds))) : Mathf.Lerp(initialLayerWeight, 1, t);
            if (incoming < 0 && !fadingOut) layerWeight = 0;
            layers.SetInputWeight(1, layerWeight);
            for (int i = 0; i < clips.Count; i++)
            {
                if (!clips[i].IsValid()) continue;
                var definition = definitions[i];
                double nextTime = clips[i].GetTime() + delta * definition.playbackSpeed;
                if (i == incoming && current != null && current.Serial == incomingSerial)
                    nextTime = definition.clipStart + current.Time;
                clips[i].SetTime(Math.Max(definition.clipStart, Math.Min(definition.clipStart + definition.duration, nextTime)));
                UpdateRootMotionPose(i);
                if (!fadingOut)
                {
                    weights[i] = i == incoming ? (hasOutgoing ? t : 1) : initial[i] * (1 - t);
                    mixer.SetInputWeight(i, weights[i]);
                    if (t >= 1 && i != incoming) Remove(i);
                }
            }
            if (fadingOut && layerWeight <= 0)
            { RecordAnimation("战斗动画淡出完成，战斗层权重归零"); ClearClips(); }
            else if (!fadingOut && diagnosticBlendPending && t >= 1)
            { diagnosticBlendPending = false; if (RuntimeDiagnostics.Enabled) RecordAnimation("战斗动画混合完成", "当前战斗层权重：" + Number(layerWeight)); }
            AdvanceGraph(delta);
            ObserveAnimationState();
        }

        /// <summary>Advances locomotion only; combat clip times, blend clock and weights stay unchanged.</summary>
        public void AdvanceControllerClock(float delta)
        {
            ResetLocomotionMotionDelta();
            if (!graph.IsValid() || !CombatValidation.Finite(delta) || delta <= 0) return;
            diagnosticTime += delta;
            // Combat clip playables have speed zero and are explicitly timed by Evaluate.
            // Advancing the graph here therefore advances only the retained Controller.
            if (HasController) AdvanceGraph(delta);
            ObserveAnimationState();
        }

        void EvaluatePoseGraph(float delta)
        {
            // Imported clips can animate the Animator object's own transform even with
            // applyRootMotion disabled. The actor owns this carrier pose; motion is
            // applied separately from the baked trajectory, while the graph owns bones.
            var model = animator.transform;
            var position = model.localPosition;
            var rotation = model.localRotation;
            var scale = model.localScale;
            try { graph.Evaluate(delta); }
            finally
            {
                if (model)
                {
                    model.SetLocalPositionAndRotation(position, rotation);
                    model.localScale = scale;
                }
            }
        }

        /// <summary>Evaluates the configured death pose instead of the normal combat animation.</summary>
        public bool EvaluateDeath(CombatActionRunner runner, float delta)
        {
            if (!graph.IsValid()) return false;
            if (runner.Effects.GetBase(CombatAttributeKeys.Health) > 0)
            {
                if (deathPose != null)
                {
                    End(deathPose, "生命恢复");
                    deathPose = null;
                }
                return false;
            }

            var definition = runner.Responses.deathAnimation;
            if (definition == null) return false;
            if (runner.FreezeRemaining > 0) return true;

            if (deathPose?.Definition != definition || deathPose.Serial != incomingSerial)
            {
                deathPose = new CombatActionInstance { Definition = definition, Serial = long.MinValue };
                Play(new CombatActionStart(deathPose, runner.Responses.deathBlendSeconds));
            }
            deathPose.Time = Mathf.Min(definition.duration, deathPose.Time + delta);
            Evaluate(delta, deathPose);
            return true;
        }

        public void Seek(CombatAction action, float time)
        {
            ClearClips();
            Play(new CombatActionStart(new CombatActionInstance { Definition = action, Time = time, Serial = -1 }, 0));
        }

        public void SeekBlend(CombatAction source, float sourceCut, CombatAction target, float targetStart,
            float blendElapsed, float blendSeconds, AnimationCurve curve)
        {
            if (!CombatValidation.Finite(blendElapsed) || blendElapsed < 0 || source == null || target == null) return;
            Seek(source, sourceCut);
            var targetInstance = new CombatActionInstance { Definition = target, Time = targetStart, Serial = -2 };
            Play(new CombatActionStart(targetInstance, blendSeconds, curve));
            targetInstance.Time = Mathf.Min(target.duration, targetStart + blendElapsed * target.playbackSpeed);
            Evaluate(blendElapsed, targetInstance);
        }

        public void End(CombatActionInstance instance, string reason)
        {
            if (instance == null || instance.Serial != incomingSerial) return;
            if (RuntimeDiagnostics.Enabled) RecordAnimation("结束战斗动画「" + instance.Definition.displayName + "」：" + reason,
                "执行编号：" + instance.Serial + " · 淡出 " + Number(instance.InterruptedBlendSeconds ?? .15f) + " 秒");
            BeginFade(instance.InterruptedBlendSeconds ?? .15f);
        }
        void BeginFade(float seconds = .15f)
        { fadingOut = true; fadeStartWeight = layerWeight; elapsed = 0; fadeSeconds = CombatValidation.Finite(seconds) ? Mathf.Max(0, seconds) : .15f; }
        void ClearClips()
        {
            for (int i = 0; i < clips.Count; i++) Remove(i);
            incoming = -1; incomingSerial = 0; hasOutgoing = false; fadingOut = false;
            deathPose = null;
            diagnosticBlendPending = false;
            layerWeight = 0; initialLayerWeight = 0;
            if (layers.IsValid()) layers.SetInputWeight(1, 0);
        }
        void Remove(int slot)
        {
            if (clips[slot].IsValid()) { mixer.DisconnectInput(slot); RemoveRootMotionPose(slot); graph.DestroyPlayable(clips[slot]); }
            clips[slot] = default; weights[slot] = 0; initial[slot] = 0; definitions[slot] = null;
        }

        bool Parameter(int hash, AnimatorControllerParameterType type) => HasController && parameters.TryGetValue(hash, out var actual) && actual == type;
        static int Hash(string name) => string.IsNullOrEmpty(name) ? 0 : Animator.StringToHash(name);
        public bool TrySetFloat(string name, float value) => TrySetFloat(Hash(name), value);
        public bool TrySetFloat(int hash, float value)
        {
            if (!Parameter(hash, AnimatorControllerParameterType.Float) || !CombatValidation.Finite(value))
                return ParameterFailure(hash, "设置浮点动画参数", true);
            if (locomotionCoordinating && hash == locomotionSpeedHash) { LastLocomotionReason = "目标状态速度参数正在由脚步相位协调，请先取消移动衔接"; return AnimationFailure(LastLocomotionReason, CombatRuntimeDiagnosticCategory.Movement); }
            controller.SetFloat(hash, value);
            if (RuntimeDiagnostics.Enabled) RecordParameter(hash, value.ToString("G9", System.Globalization.CultureInfo.InvariantCulture));
            return true;
        }
        public bool TrySetInteger(string name, int value) => TrySetInteger(Hash(name), value);
        public bool TrySetInteger(int hash, int value)
        {
            if (!Parameter(hash, AnimatorControllerParameterType.Int)) return ParameterFailure(hash, "设置整数动画参数");
            controller.SetInteger(hash, value);
            if (RuntimeDiagnostics.Enabled) RecordParameter(hash, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return true;
        }
        public bool TrySetBool(string name, bool value) => TrySetBool(Hash(name), value);
        public bool TrySetBool(int hash, bool value)
        {
            if (!Parameter(hash, AnimatorControllerParameterType.Bool)) return ParameterFailure(hash, "设置开关动画参数");
            controller.SetBool(hash, value);
            if (RuntimeDiagnostics.Enabled) RecordParameter(hash, value ? "开启" : "关闭");
            return true;
        }
        public bool TrySetTrigger(string name) => TrySetTrigger(Hash(name));
        public bool TrySetTrigger(int hash)
        {
            if (!Parameter(hash, AnimatorControllerParameterType.Trigger)) return ParameterFailure(hash, "设置动画触发器");
            controller.SetTrigger(hash);
            if (RuntimeDiagnostics.Enabled) RecordParameter(hash, "触发", true);
            return true;
        }
        public bool TryResetTrigger(string name) => TryResetTrigger(Hash(name));
        public bool TryResetTrigger(int hash)
        {
            if (!Parameter(hash, AnimatorControllerParameterType.Trigger)) return ParameterFailure(hash, "重置动画触发器");
            controller.ResetTrigger(hash);
            if (RuntimeDiagnostics.Enabled) RecordParameter(hash, "重置触发器", true);
            return true;
        }
        public bool TryGetFloat(string name, out float value) => TryGetFloat(Hash(name), out value);
        public bool TryGetFloat(int hash, out float value)
        { value = 0; if (!Parameter(hash, AnimatorControllerParameterType.Float)) return false; value = controller.GetFloat(hash); return true; }
        public bool TryGetInteger(string name, out int value) => TryGetInteger(Hash(name), out value);
        public bool TryGetInteger(int hash, out int value)
        { value = 0; if (!Parameter(hash, AnimatorControllerParameterType.Int)) return false; value = controller.GetInteger(hash); return true; }
        public bool TryGetBool(string name, out bool value) => TryGetBool(Hash(name), out value);
        public bool TryGetBool(int hash, out bool value)
        { value = false; if (!Parameter(hash, AnimatorControllerParameterType.Bool)) return false; value = controller.GetBool(hash); return true; }
        public bool TryGetCurrentState(int layer, out AnimatorStateInfo state)
        { state = default; if (!HasController || layer < 0 || layer >= ControllerLayerCount) return false; state = controller.GetCurrentAnimatorStateInfo(layer); return true; }
        public bool TryGetNextState(int layer, out AnimatorStateInfo state)
        { state = default; if (!HasController || layer < 0 || layer >= ControllerLayerCount) return false; state = controller.GetNextAnimatorStateInfo(layer); return true; }
        public bool TryGetTransitionState(int layer, out bool transitioning)
        { transitioning = false; if (!HasController || layer < 0 || layer >= ControllerLayerCount) return false; transitioning = controller.IsInTransition(layer); return true; }

        public bool TryPlayLocomotionState(CombatLocomotionProfile profile, string bindingId, float normalizedPhase, out string reason)
        {
            if (!ValidateLocomotionProfile(profile, out reason, prepareMotion: false)) return LocomotionFailure(reason);
            var binding = profile.Find(bindingId);
            if (!ValidateLocomotionBinding(profile, binding, out reason, false)) return LocomotionFailure(reason);
            if (!CombatValidation.Finite(normalizedPhase) || normalizedPhase < 0 || !binding.footstepProfile.looping && normalizedPhase > 1)
            { reason = "状态起播相位无效；非循环素材只接受零至一，循环素材允许多周期相位"; return LocomotionFailure(reason); }
            var previous = controller.GetCurrentAnimatorStateInfo(binding.layer);
            CancelLocomotionTransition();
            controller.Play(binding.StateHash, binding.layer, normalizedPhase);
            EvaluateControllerGraph(0);
            if (!ActualLocomotionState(binding, false, out _, out reason))
            {
                if (previous.fullPathHash != 0)
                {
                    controller.Play(previous.fullPathHash, binding.layer, previous.normalizedTime);
                    EvaluateControllerGraph(0);
                }
                return LocomotionFailure(reason);
            }
            PrepareLocomotionMotion(profile);
            LastLocomotionReason = reason = "移动状态已按指定相位起播";
            if (RuntimeDiagnostics.Enabled) RecordAnimation("移动动画起播「" + binding.displayName + "」", "状态标识：" + binding.StateHash + " · 起播相位 " + Number(normalizedPhase), CombatRuntimeDiagnosticCategory.Movement);
            ObserveAnimationState();
            return true;
        }

        public bool TryTransitionLocomotion(CombatLocomotionProfile profile, string targetBindingId, float blendSeconds,
            bool synchronizeRate, out CombatLocomotionTransitionPlan plan, out string reason,
            float targetAnchorTime = -1, CombatFoot anchorFoot = CombatFoot.Left)
        {
            plan = null;
            if (!ValidateLocomotionProfile(profile, out reason)) return LocomotionFailure(reason);
            var target = profile.Find(targetBindingId);
            if (!ValidateLocomotionBinding(profile, target, out reason)) return LocomotionFailure(reason);
            if (!CombatValidation.Finite(blendSeconds) || blendSeconds < 0)
            { reason = "移动衔接混合秒数必须是有限非负数"; return LocomotionFailure(reason); }
            if (!CombatValidation.Finite(targetAnchorTime) || targetAnchorTime < 0 && targetAnchorTime != -1)
            { reason = "目标脚步锚点时间无效；未指定锚点时使用负一"; return LocomotionFailure(reason); }
            if (controller.IsInTransition(target.layer) || locomotionCoordinating)
            { reason = "控制器已有过渡，请等待结束或显式取消后再规划脚步衔接"; return LocomotionFailure(reason); }
            var currentState = controller.GetCurrentAnimatorStateInfo(target.layer);
            var source = profile.states.Find(item => item != null && item.layer == target.layer && item.StateHash == currentState.fullPathHash);
            if (!ValidateLocomotionBinding(profile, source, out reason)) return LocomotionFailure(reason);
            if (!ActualLocomotionState(source, false, out currentState, out reason)) return LocomotionFailure(reason);
            if (source == target) { reason = "来源与目标是同一个移动状态，无需执行相位衔接"; return LocomotionFailure(reason); }
            float sourceTime = currentState.normalizedTime * source.footstepProfile.Duration;
            CombatFootstepMatch match;
            bool matched = targetAnchorTime < 0
                ? CombatFootstepPlanner.TryMatch(source.footstepProfile, sourceTime, target.footstepProfile, out match, out reason)
                : CombatFootstepPlanner.TryMatch(source.footstepProfile, sourceTime, target.footstepProfile, anchorFoot, targetAnchorTime, out match, out reason);
            if (!matched) return LocomotionFailure(reason);
            float sourceSpeed = currentState.speed * currentState.speedMultiplier;
            if (!CombatValidation.Finite(sourceSpeed) || sourceSpeed <= 0)
            { reason = "来源状态的实际播放速度不是有限正数，无法按脚步阶段协调"; return LocomotionFailure(reason); }
            bool coordinate = synchronizeRate && blendSeconds > 0;
            int speedHash = Hash(target.speedParameter);
            float saved = 1, multiplier = 1;
            if (!string.IsNullOrWhiteSpace(target.speedParameter))
            {
                if (!TryGetFloat(speedHash, out saved) || !CombatValidation.Finite(saved) || saved <= 0)
                { reason = "目标状态速度参数必须具有有限正值"; return LocomotionFailure(reason); }
                multiplier = saved;
            }
            if (coordinate)
            {
                if (string.IsNullOrWhiteSpace(target.speedParameter) || !target.validation.dedicatedSpeedParameter)
                { reason = "速度协调需要只用于目标状态的专属浮点 Speed 参数；当前可关闭速度协调，仅按相位切入"; return LocomotionFailure(reason); }
                multiplier = sourceSpeed * match.targetRateRatio / target.baselineSpeed;
                float scale = multiplier / saved;
                if (!CombatValidation.Finite(scale) || scale < profile.minimumRateScale || scale > profile.maximumRateScale)
                { reason = "所需目标状态速度倍率超出配置的协调范围，请调整素材、范围或关闭速度协调"; return LocomotionFailure(reason); }
                float targetSpeed = target.baselineSpeed * multiplier;
                if (!RemainingContactSeconds(source.footstepProfile, sourceTime, sourceSpeed, out float sourceRemaining) ||
                    !RemainingContactSeconds(target.footstepProfile, match.targetTime, targetSpeed, out float targetRemaining))
                { reason = "来源或目标左右脚阶段的剩余播放时间无效，无法协调混合"; return LocomotionFailure(reason); }
                // One anchored phase does not imply the opposite foot's events align. Conservatively
                // end coordination before any of the four active source/target foot phases changes.
                if (blendSeconds > Mathf.Min(sourceRemaining, targetRemaining) + .00001f)
                { reason = "混合跨越左右脚接触事件，当前速度协调无法保证事件之后的双脚相位；请缩短混合或关闭速度协调"; return LocomotionFailure(reason); }
            }
            float targetPlaybackSpeed = target.baselineSpeed * multiplier;
            float targetPlaybackOffset = match.targetTime / targetPlaybackSpeed;
            if (!CombatValidation.Finite(targetPlaybackSpeed) || targetPlaybackSpeed <= 0 || !CombatValidation.Finite(targetPlaybackOffset))
            { reason = "目标状态的实际播放速度或切入时间无效，无法执行移动衔接"; return LocomotionFailure(reason); }
            if (coordinate) controller.SetFloat(speedHash, multiplier);
            plan = new CombatLocomotionTransitionPlan
            {
                Source = source, Target = target, Match = match, TargetTime = match.targetTime,
                TargetSpeedMultiplier = multiplier, SynchronizesRate = coordinate, BlendSeconds = blendSeconds
            };
            locomotionPlan = plan;
            locomotionLayer = target.layer; locomotionTargetHash = target.StateHash;
            locomotionSpeedHash = speedHash; locomotionSavedMultiplier = saved; locomotionElapsed = 0;
            locomotionCoordinating = coordinate;
            // A fixed-time offset uses seconds on the target state's playback clock. Footstep
            // markers use clip-local seconds, so divide by the effective target state speed,
            // including its temporary multiplier. The blend duration remains in real seconds.
            controller.CrossFadeInFixedTime(target.StateHash, blendSeconds, target.layer, targetPlaybackOffset);
            EvaluateControllerGraph(0);
            bool next = controller.IsInTransition(target.layer);
            if (!ActualLocomotionState(target, next, out _, out reason))
            {
                RestoreLocomotionSpeed();
                controller.Play(source.StateHash, source.layer, currentState.normalizedTime); EvaluateControllerGraph(0);
                plan = null; locomotionPlan = null; return LocomotionFailure(reason);
            }
            LastLocomotionReason = reason = coordinate ? "已按脚步相位切入，并在混合期间协调目标状态速度" : "已按脚步相位切入；未协调播放速度，混合期间可能发生相位漂移";
            if (RuntimeDiagnostics.Enabled) RecordAnimation("开始移动动画衔接", LocomotionDescription(), CombatRuntimeDiagnosticCategory.Movement);
            ObserveAnimationState();
            return true;
        }

        bool ValidateLocomotionProfile(CombatLocomotionProfile profile, out string reason, bool prepareMotion = true)
        {
            reason = "";
            if (!HasController) { reason = "角色尚未绑定基础 Animator Controller"; return false; }
            if (!profile || profile.controller != previousController) { reason = "移动状态绑定与实际 Controller 不一致"; return false; }
#if UNITY_EDITOR
            if (CombatLocomotionProfile.EditorValidate == null) { reason = "移动状态验证工具尚未初始化"; return false; }
            var errors = CombatLocomotionProfile.EditorValidate(profile);
            if (errors.Count != 0) { reason = string.Join("；", errors); return false; }
#endif
            if (profile.states == null || !CombatValidation.Finite(profile.minimumRateScale) || !CombatValidation.Finite(profile.maximumRateScale) ||
                profile.minimumRateScale <= 0 || profile.maximumRateScale < profile.minimumRateScale)
            { reason = "移动状态列表或速度协调范围无效"; return false; }
            if (prepareMotion) PrepareLocomotionMotion(profile);
            return true;
        }
        bool ValidateLocomotionBinding(CombatLocomotionProfile profile, CombatLocomotionStateBinding binding, out string reason, bool requireFootsteps = true)
        {
            reason = "";
            if (binding == null) { reason = "当前或目标控制器状态没有对应的移动绑定"; return false; }
            if (!binding.IsValidated(profile)) { reason = "移动状态绑定尚未通过控制器校验，或配置已变更，请重新验证"; return false; }
            if (binding.layer < 0 || binding.layer >= ControllerLayerCount || !controller.HasState(binding.layer, binding.StateHash))
            { reason = "实际控制器层或完整状态路径无效"; return false; }
            if (binding.layer > 0 && controller.GetLayerWeight(binding.layer) <= 0)
            { reason = "目标控制器层权重为零，移动姿态不可见"; return false; }
            if (!binding.footstepProfile || !binding.footstepProfile.clip || !CombatValidation.Finite(binding.footstepProfile.Duration) || binding.footstepProfile.Duration <= 0 ||
                binding.footstepProfile.looping != binding.footstepProfile.clip.isLooping)
            { reason = "移动绑定的动画片段、素材长度或循环方式无效"; return false; }
            var errors = new List<string>();
            if (requireFootsteps) CombatFootstepPlanner.Validate(binding.footstepProfile, errors);
            if (errors.Count != 0) { reason = string.Join("；", errors); return false; }
            return true;
        }
        bool ActualLocomotionState(CombatLocomotionStateBinding binding, bool next, out AnimatorStateInfo state, out string reason)
        {
            state = next ? controller.GetNextAnimatorStateInfo(binding.layer) : controller.GetCurrentAnimatorStateInfo(binding.layer);
            var info = next ? controller.GetNextAnimatorClipInfo(binding.layer) : controller.GetCurrentAnimatorClipInfo(binding.layer);
            reason = "";
            if (state.fullPathHash != binding.StateHash || info.Length != 1 || info[0].clip != binding.footstepProfile.clip ||
                Mathf.Abs(state.speed - binding.baselineSpeed) > .0001f || state.loop != binding.footstepProfile.looping)
            { reason = "实际控制器状态、动画片段、固定速度或循环方式与脚步绑定不一致"; return false; }
            return true;
        }
        bool LocomotionFailure(string reason)
        {
            LastLocomotionReason = reason;
            if (RuntimeDiagnostics.Enabled) {
                lastDiagnosticLocomotionReason = reason;
                return AnimationFailure("移动动画衔接未执行：" + reason, CombatRuntimeDiagnosticCategory.Movement);
            }
            return false;
        }
        static bool RemainingContactSeconds(CombatFootstepProfile profile, float time, float speed, out float seconds)
        {
            seconds = 0;
            if (!CombatValidation.Finite(speed) || speed <= 0 ||
                !CombatFootstepPlanner.TryGetPhase(profile, CombatFoot.Left, time, out var left) ||
                !CombatFootstepPlanner.TryGetPhase(profile, CombatFoot.Right, time, out var right)) return false;
            seconds = Mathf.Min(left.Duration * (1 - left.progress), right.Duration * (1 - right.progress)) / speed;
            return CombatValidation.Finite(seconds) && seconds >= 0;
        }
        public void CancelLocomotionTransition()
        {
            if (!HasController) { locomotionCoordinating = false; locomotionPlan = null; return; }
            if (locomotionPlan != null && controller.IsInTransition(locomotionLayer))
            {
                var state = controller.GetCurrentAnimatorStateInfo(locomotionLayer);
                RestoreLocomotionSpeed();
                controller.Play(state.fullPathHash, locomotionLayer, state.normalizedTime); EvaluateControllerGraph(0);
            }
            else RestoreLocomotionSpeed();
            locomotionPlan = null;
            LastLocomotionReason = "移动衔接已取消，目标状态速度参数已恢复";
            ObserveAnimationState();
        }
        void UpdateLocomotionCoordination(float delta)
        {
            if (locomotionPlan == null || !HasController) return;
            locomotionElapsed += delta;
            if (controller.IsInTransition(locomotionLayer))
            {
                if (controller.GetNextAnimatorStateInfo(locomotionLayer).fullPathHash != locomotionTargetHash)
                { RestoreLocomotionSpeed(); locomotionPlan = null; LastLocomotionReason = "移动过渡被其他状态替换，速度参数已恢复"; }
                else if (locomotionCoordinating && locomotionElapsed >= locomotionPlan.BlendSeconds - .000001f)
                {
                    // The state can still report a zero-weight outgoing transition at the exact endpoint.
                    // Restore before advancing any remainder, rather than slowing the whole crossing frame.
                    RestoreLocomotionSpeed(); locomotionPlan = null;
                    LastLocomotionReason = "移动衔接完成，目标状态速度参数已恢复";
                }
                return;
            }
            var state = controller.GetCurrentAnimatorStateInfo(locomotionLayer);
            bool completed = state.fullPathHash == locomotionTargetHash;
            RestoreLocomotionSpeed(); locomotionPlan = null;
            LastLocomotionReason = completed ? "移动衔接完成，目标状态速度参数已恢复" : "移动状态被其他系统改变，速度参数已恢复";
        }
        void AdvanceGraph(float delta)
        {
            if (locomotionCoordinating && locomotionPlan != null)
            {
                float remaining = Mathf.Max(0, locomotionPlan.BlendSeconds - locomotionElapsed);
                if (delta > remaining && remaining > 0)
                {
                    EvaluateControllerGraph(remaining); UpdateLocomotionCoordination(remaining);
                    if (locomotionCoordinating)
                    {
                        RestoreLocomotionSpeed(); locomotionPlan = null;
                        LastLocomotionReason = "移动衔接完成，目标状态速度参数已恢复";
                    }
                    EvaluateControllerGraph(delta - remaining); UpdateLocomotionCoordination(delta - remaining);
                    return;
                }
            }
            EvaluateControllerGraph(delta); UpdateLocomotionCoordination(delta);
        }
        void RestoreLocomotionSpeed()
        {
            if (locomotionCoordinating && Parameter(locomotionSpeedHash, AnimatorControllerParameterType.Float))
                controller.SetFloat(locomotionSpeedHash, locomotionSavedMultiplier);
            locomotionCoordinating = false;
        }

        public void Dispose()
        {
            if (disposed) return;
            RecordAnimation("动画播放驱动已释放，已恢复 Animator 原有控制器和设置");
            disposed = true;
            RestoreLocomotionSpeed(); locomotionPlan = null;
            ReleaseMovementAnimationRate();
            if (graph.IsValid()) graph.Destroy();
            DisposeRootMotionPoses();
            DisposeLocomotionMotion();
            // Unity can reuse native handles when the preview immediately creates another graph.
            // Drop every old handle so this driver cannot observe or affect the replacement.
            graph = default; mixer = default; layers = default; controller = default;
            clips.Clear(); weights.Clear(); initial.Clear(); definitions.Clear(); parameters.Clear();
            incoming = -1; incomingSerial = 0; hasOutgoing = false; fadingOut = false;
            layerWeight = 0; initialLayerWeight = 0;
            if (fullMask) { if (Application.isPlaying) UnityEngine.Object.Destroy(fullMask); else UnityEngine.Object.DestroyImmediate(fullMask); }
            fullMask = null;
            if (animator) { animator.runtimeAnimatorController = previousController; animator.applyRootMotion = previousRootMotion; animator.cullingMode = previousCulling; }
        }
    }
}
