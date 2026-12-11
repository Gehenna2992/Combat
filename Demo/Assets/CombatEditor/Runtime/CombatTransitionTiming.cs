using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatTransitionSyncMode { None, Marker }

    [Serializable]
    public sealed class CombatFormChange
    {
        public bool enabled;
        public bool switchModule;
        public string moduleId;
        public CombatLocomotionProfile locomotion;
        public string weaponMountPath;

        public CombatFormChange Copy() => (CombatFormChange)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatSyncMarker
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "左脚落地";
        public string aliases = "left foot";
        public float time;
        public CombatSyncMarker Copy() => (CombatSyncMarker)MemberwiseClone();
    }

    public static class CombatBlend
    {
        public static AnimationCurve Copy(AnimationCurve curve) => curve == null ? null : new AnimationCurve(curve.keys)
        { preWrapMode = curve.preWrapMode, postWrapMode = curve.postWrapMode };

        public static float Evaluate(AnimationCurve curve, float normalizedTime)
        {
            float t = Mathf.Clamp01(normalizedTime);
            if (t <= 0) return 0;
            if (t >= 1) return 1;
            return curve == null || curve.length == 0 ? t * t * (3 - 2 * t) : Mathf.Clamp01(curve.Evaluate(t));
        }

        public static bool IsValid(AnimationCurve curve, out string reason)
        {
            reason = "";
            // Unity serializes an unassigned AnimationCurve as a zero-key curve when an asset is saved.
            // An empty custom curve selects the built-in Smoothstep.
            if (curve == null || curve.length == 0) return true;
            if (curve.length < 2) { reason = "混合曲线至少需要两个关键帧"; return false; }
            var keys = curve.keys;
            if (Mathf.Abs(keys[0].time) > .0001f || Mathf.Abs(keys[0].value) > .0001f ||
                Mathf.Abs(keys[keys.Length - 1].time - 1) > .0001f || Mathf.Abs(keys[keys.Length - 1].value - 1) > .0001f)
            { reason = "混合曲线必须从（0，0）到（1，1）"; return false; }
            foreach (var key in keys)
                if (!CombatValidation.Finite(key.time) || !CombatValidation.Finite(key.value) || key.time < 0 || key.time > 1 || key.value < 0 || key.value > 1 ||
                    float.IsNaN(key.inTangent) || float.IsNaN(key.outTangent))
                { reason = "混合曲线包含无效关键帧"; return false; }
            return true;
        }
    }

    // Marker positions use action seconds (excluding clipStart). Offsets preserve real time at different playback speeds.
    public static class CombatTransitionTiming
    {
        public static bool TryResolve(CombatAction source, CombatAction target, ActionTransition edge, float sourceTime,
            out float targetStart, out string reason)
        {
            targetStart = edge?.targetStart ?? 0;
            reason = "";
            if (edge == null || target == null) { reason = "衔接或目标动作不存在"; return false; }
            if (!Enum.IsDefined(typeof(CombatTransitionSyncMode), edge.syncMode)) { reason = "衔接同步方式无效"; return false; }
            if (edge.syncMode == CombatTransitionSyncMode.Marker)
            {
                if (source == null) { reason = "入口派生没有来源动作，无法使用同步标记"; return false; }
                if (string.IsNullOrWhiteSpace(edge.syncMarker)) { reason = "请指定衔接的同步标记"; return false; }
                if (!CombatValidation.Finite(sourceTime) || sourceTime < 0 || sourceTime > source.duration ||
                    !CombatValidation.Finite(source.playbackSpeed) || source.playbackSpeed <= 0 ||
                    !CombatValidation.Finite(target.playbackSpeed) || target.playbackSpeed <= 0)
                { reason = "来源时间或动作播放速度无效"; return false; }
                if (!TryMarker(source, edge.syncMarker, out var from, out reason) || !TryMarker(target, edge.syncMarker, out var to, out reason)) return false;
                targetStart = to.time + (sourceTime - from.time) / source.playbackSpeed * target.playbackSpeed;
            }
            if (!CombatValidation.Finite(targetStart) || targetStart < 0 || targetStart >= target.duration)
            { reason = "同步起播点超出目标动作范围"; return false; }
            return true;
        }

        public static bool TryMarker(CombatAction action, string name, out CombatSyncMarker marker, out string reason)
        {
            marker = null;
            reason = "";
            if (action == null || string.IsNullOrWhiteSpace(name)) { reason = "动作或同步标记名称无效"; return false; }
            foreach (var candidate in action.syncMarkers ?? new List<CombatSyncMarker>())
            {
                if (candidate == null || !Matches(candidate, name)) continue;
                if (marker != null) { reason = action.displayName + "存在重复的同步标记：" + name; return false; }
                marker = candidate;
            }
            if (marker == null) { reason = action.displayName + "缺少同步标记：" + name; return false; }
            if (!CombatValidation.Finite(marker.time) || marker.time < 0 || marker.time > action.duration)
            { reason = action.displayName + "的同步标记超出动作范围：" + name; return false; }
            return true;
        }

        static bool Matches(CombatSyncMarker marker, string name)
        {
            var comparison = StringComparison.OrdinalIgnoreCase;
            name = name.Trim();
            if (string.Equals(marker.displayName?.Trim(), name, comparison) || string.Equals(marker.id, name, comparison) ||
                string.Equals(marker.aliases?.Trim(), name, comparison)) return true;
            foreach (var alias in (marker.aliases ?? "").Split(new[] { ',', ';', '|', '，', '；' }, StringSplitOptions.RemoveEmptyEntries))
                if (string.Equals(alias.Trim(), name, comparison)) return true;
            return false;
        }
    }
}
