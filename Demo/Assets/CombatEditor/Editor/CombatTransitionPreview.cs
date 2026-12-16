using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor.Authoring
{
    // A pose comparison, independent of input, conditions and damage. All timing is shared with runtime.
    public sealed class CombatTransitionPreview
    {
        public CombatAction Source { get; private set; }
        public CombatAction Target { get; private set; }
        public ActionTransition Transition { get; private set; }
        public float SourceCut { get; private set; }
        public float TargetStart { get; private set; }
        public float CutSeconds => SourceCut / Source.playbackSpeed;
        public float Duration => CutSeconds + (Target.duration - TargetStart) / Target.playbackSpeed;
        public float SourceTime(float seconds) => Mathf.Min(Source.duration, Mathf.Max(0, seconds) * Source.playbackSpeed);
        public float TargetTime(float seconds) => Mathf.Clamp(TargetStart + Mathf.Max(0, seconds - CutSeconds) * Target.playbackSpeed, TargetStart, Target.duration);
        public float TargetWeight(float seconds) => seconds < CutSeconds ? 0 : CombatBlend.Evaluate(Transition.blendCurve, Transition.blendSeconds <= 0 ? 1 : (seconds - CutSeconds) / Transition.blendSeconds);

        internal static bool TryCreateInterrupt(CombatAction source, CombatAction target, CombatInterruptWindow window,
            ActionTransition entry, float cut, out CombatTransitionPreview result, out string reason)
        {
            // The window supplies the cut range and blend duration. The entry supplies how the target starts.
            var transition = new ActionTransition
            {
                targetId = target?.id,
                start = window.start,
                end = window.end,
                blendSeconds = window.blendSeconds,
                blendCurve = entry?.blendCurve,
                targetStart = entry?.targetStart ?? 0,
                syncMode = entry?.syncMode ?? CombatTransitionSyncMode.None,
                syncMarker = entry?.syncMarker
            };
            return TryCreate(source, target, transition, cut, out result, out reason);
        }

        public static bool TryCreate(CombatAction source, CombatAction target, ActionTransition transition, float cut,
            out CombatTransitionPreview result, out string reason)
        {
            result = null; reason = "";
            if (source == null || target == null || transition == null) { reason = "源动作、目标动作或派生不存在"; return false; }
            if (!source.clip || !target.clip) { reason = "源动作和目标动作都需要指定动画片段"; return false; }
            if (!CombatValidation.Finite(source.playbackSpeed) || source.playbackSpeed <= 0 ||
                !CombatValidation.Finite(target.playbackSpeed) || target.playbackSpeed <= 0 ||
                !CombatValidation.Finite(source.duration) || source.duration <= 0 ||
                !CombatValidation.Finite(target.duration) || target.duration <= 0 ||
                !CombatValidation.Finite(transition.blendSeconds) || transition.blendSeconds < 0)
            { reason = "动作时长、播放速度或混合时间无效"; return false; }
            if (transition.IsAutomatic)
            {
                cut = transition.start;
                if (!CombatValidation.Finite(cut) || cut < 0 || cut > source.duration)
                { reason = "自动跳转时间点越界"; return false; }
            }
            else if (!CombatValidation.Finite(transition.start)||!CombatValidation.Finite(transition.end)||transition.start<0||
                transition.end<=transition.start||transition.end>source.duration||
                !CombatValidation.Finite(cut)||cut < transition.start||cut > transition.end)
            { reason = "预览切点需要位于派生窗口内"; return false; }
            if (!CombatTransitionTiming.TryResolve(source, target, transition, cut, out float entry, out reason)) return false;
            if (!CombatBlend.IsValid(transition.blendCurve,out reason)) return false;
            var errors = new List<string>();
            CombatMotion.Validate(source, errors, "源动作："); CombatMotion.Validate(target, errors, "目标动作：");
            ValidatePose(source,errors,"源动作：");ValidatePose(target,errors,"目标动作：");
            if (errors.Count > 0) { reason = string.Join("\n", errors); return false; }
            result = new CombatTransitionPreview { Source = source.Copy(), Target = target.Copy(), Transition = transition.Copy(), SourceCut = cut, TargetStart = entry };
            return true;
        }
        static void ValidatePose(CombatAction action,List<string> errors,string prefix)
        {
            if(!CombatValidation.Finite(action.clipStart)||action.clipStart<0||action.clipStart>=action.clip.length)
                errors.Add(prefix+"动画起点无效");
            if(action.motionSource!=CombatMotionSource.AuthoredCurve)return;
            var d=action.displacement;
            if(!CombatValidation.Finite(d.x)||!CombatValidation.Finite(d.y)||!CombatValidation.Finite(d.z)||!CombatValidation.Finite(action.turnDegrees))errors.Add(prefix+"位移或转向数值无效");
            if(action.movementCurve==null){errors.Add(prefix+"缺少位移曲线");return;}
            foreach(var key in action.movementCurve.keys)
                if(!CombatValidation.Finite(key.time)||!CombatValidation.Finite(key.value)||!CombatValidation.Finite(key.inTangent)||!CombatValidation.Finite(key.outTangent))
                {errors.Add(prefix+"位移曲线数值无效");break;}
        }

        public CombatMotionPose Motion(float seconds)
        {
            if (seconds < CutSeconds) return CombatMotion.Sample(Source, SourceTime(seconds));
            var cut = CombatMotion.Sample(Source, SourceCut);
            var entry = CombatMotion.Sample(Target, TargetStart);
            var current = CombatMotion.Sample(Target, TargetTime(seconds));
            var delta = Quaternion.Inverse(entry.rotation) * (current.position - entry.position);
            return new CombatMotionPose(cut.position + cut.rotation * delta, cut.yaw + current.yaw - entry.yaw);
        }
    }
}
