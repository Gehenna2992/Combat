using System;
using UnityEngine;

namespace CombatEditor
{
    /// <summary>Schedules clip events in the Controller's absolute normalized clock.</summary>
    public static class CombatLocomotionDeparture
    {
        const float Epsilon = .000001f;

        // Strictly after the request: releasing on a marker waits for its next occurrence.
        // Multiple occurrences of the same event are supported and need not be sorted.
        public static bool TryGetNextEvent(CombatFootstepProfile profile, CombatFootstepEvent kind,
            float currentNormalizedTime, out float absoluteNormalizedTime, out string reason)
        {
            absoluteNormalizedTime = -1;
            reason = "";
            if (!profile || !profile.clip || !CombatValidation.Finite(profile.Duration) || profile.Duration <= 0 ||
                !CombatValidation.Finite(currentNormalizedTime) || currentNormalizedTime < 0 ||
                !Enum.IsDefined(typeof(CombatFootstepEvent), kind))
            { reason = "等待脚步事件需要有效的来源动画、素材长度与当前相位"; return false; }
            double next = double.PositiveInfinity;
            bool hasEvent = false;
            foreach (var marker in profile.markers ?? new System.Collections.Generic.List<CombatFootstepMarker>())
            {
                if (marker == null || marker.kind != kind) continue;
                if (!CombatValidation.Finite(marker.time) || marker.time < 0 || marker.time > profile.Duration)
                { reason = "来源脚步事件的时间必须位于动画素材范围内"; return false; }
                hasEvent = true;
                double phase = marker.time / profile.Duration;
                double candidate;
                if (profile.looping)
                {
                    // A marker at the clip end is the next cycle's start event.
                    phase %= 1;
                    candidate = Math.Floor(currentNormalizedTime) + phase;
                    if (candidate <= currentNormalizedTime + Epsilon) candidate += 1;
                }
                else
                {
                    candidate = phase;
                    if (candidate <= currentNormalizedTime + Epsilon) continue;
                }
                if (candidate < next) next = candidate;
            }
            if (!hasEvent)
            { reason = "来源动画未配置所需的脚步事件：" + EventName(kind); return false; }
            if (double.IsInfinity(next) || next > float.MaxValue)
            { reason = "非循环来源在当前相位之后已没有所需的脚步事件"; return false; }
            absoluteNormalizedTime = (float)next;
            return true;
        }

        // Once due, it remains due while the caller retries a temporarily busy Controller.
        // An unset previous phase (-1) is valid for a request scheduled explicitly by its caller.
        public static bool HasReached(float previousNormalizedTime, float currentNormalizedTime, float departureNormalizedTime)
            => CombatValidation.Finite(previousNormalizedTime) && previousNormalizedTime >= -1 &&
               CombatValidation.Finite(currentNormalizedTime) && currentNormalizedTime >= 0 &&
               CombatValidation.Finite(departureNormalizedTime) && departureNormalizedTime >= 0 &&
               (previousNormalizedTime < 0 || currentNormalizedTime + Epsilon >= previousNormalizedTime) &&
               currentNormalizedTime + Epsilon >= departureNormalizedTime;

        public static bool HasCrossed(float previousNormalizedTime, float currentNormalizedTime, float departureNormalizedTime)
            => previousNormalizedTime >= 0 && HasReached(previousNormalizedTime, currentNormalizedTime, departureNormalizedTime) &&
               previousNormalizedTime < departureNormalizedTime - Epsilon;

        public static string EventName(CombatFootstepEvent kind)
        {
            switch (kind)
            {
                case CombatFootstepEvent.LeftDown: return "左脚落地";
                case CombatFootstepEvent.LeftUp: return "左脚抬起";
                case CombatFootstepEvent.RightDown: return "右脚落地";
                case CombatFootstepEvent.RightUp: return "右脚抬起";
                default: return "未知脚步事件";
            }
        }
    }
}
