using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    // Matches support progress while checking both feet. With neither foot supporting,
    // matches the shared flight interval and its upcoming landing side, rather than
    // treating two independently mapped swing feet as competing entry points.
    public static class CombatFootstepPlanner
    {
        const float Epsilon = .00001f;

        public static bool Validate(CombatFootstepProfile profile, List<string> errors)
        {
            if (errors == null) throw new ArgumentNullException(nameof(errors));
            int before = errors.Count;
            if (!ValidateBasics(profile, errors)) return false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < profile.markers.Count; i++)
            {
                var marker = profile.markers[i];
                if (marker == null) { errors.Add($"第 {i + 1} 个脚步标记为空。"); continue; }
                if (string.IsNullOrWhiteSpace(marker.id)) errors.Add($"第 {i + 1} 个脚步标记缺少标识。");
                else if (!ids.Add(marker.id)) errors.Add($"第 {i + 1} 个脚步标记的标识重复。");
                if (!Enum.IsDefined(typeof(CombatFootstepEvent), marker.kind)) errors.Add($"第 {i + 1} 个脚步标记的事件类型无效。");
                if (!ValidMarkerTime(profile, marker.time))
                    errors.Add($"第 {i + 1} 个脚步标记的时间必须位于素材范围内。");
            }
            ValidateFoot(profile, CombatFoot.Left, errors, out _);
            ValidateFoot(profile, CombatFoot.Right, errors, out _);
            return errors.Count == before;
        }

        public static bool TryGetPhase(CombatFootstepProfile profile, CombatFoot foot, float time, out CombatFootstepPhase phase)
        {
            phase = default;
            if (!ValidTime(profile, time) || !Enum.IsDefined(typeof(CombatFoot), foot)) return false;
            if (!TryBuildPhases(profile, foot, out var phases)) return false;
            return TryFindPhase(profile, phases, time, out phase);
        }

        public static List<CombatFootstepPhase> GetContacts(CombatFootstepProfile profile, CombatFoot foot)
        {
            var contacts = new List<CombatFootstepPhase>();
            if (!Enum.IsDefined(typeof(CombatFoot), foot) || !TryBuildPhases(profile, foot, out var phases)) return contacts;
            foreach (var phase in phases) if (phase.contact) contacts.Add(phase);
            return contacts;
        }

        public static bool TryMatch(CombatFootstepProfile source, float sourceTime, CombatFootstepProfile target,
            out CombatFootstepMatch match, out string reason) =>
            TryMatchInternal(source, sourceTime, target, null, 0, out match, out reason);

        // Explicitly choose a target foot phase when a multi-step clip contains equivalent stages.
        // The anchor chooses a phase; source progress still determines the actual target start time.
        public static bool TryMatch(CombatFootstepProfile source, float sourceTime, CombatFootstepProfile target,
            CombatFoot anchorFoot, float targetAnchorTime, out CombatFootstepMatch match, out string reason) =>
            TryMatchInternal(source, sourceTime, target, anchorFoot, targetAnchorTime, out match, out reason);

        static bool TryMatchInternal(CombatFootstepProfile source, float sourceTime, CombatFootstepProfile target,
            CombatFoot? anchorFoot, float targetAnchorTime, out CombatFootstepMatch match, out string reason)
        {
            match = default;
            reason = "";
            var errors = new List<string>();
            if (!Validate(source, errors)) { reason = "来源脚步配置无效：" + string.Join("；", errors); return false; }
            errors.Clear();
            if (!Validate(target, errors)) { reason = "目标脚步配置无效：" + string.Join("；", errors); return false; }
            if (!ValidTime(source, sourceTime)) { reason = "来源时间必须是素材范围内的有限数值；循环素材允许多周期时间。"; return false; }
            CombatFootstepPhase anchor = default;
            if (anchorFoot.HasValue && (!Enum.IsDefined(typeof(CombatFoot), anchorFoot.Value) ||
                !ValidTime(target, targetAnchorTime) || !TryGetPhase(target, anchorFoot.Value, targetAnchorTime, out anchor)))
            { reason = "目标锚点的脚或时间无效，请选择素材内的有效脚步阶段。"; return false; }

            if (!TryGetPhase(source, CombatFoot.Left, sourceTime, out var left) ||
                !TryGetPhase(source, CombatFoot.Right, sourceTime, out var right))
            { reason = "来源切点缺少完整的左右脚阶段，请补全落地与离地标记。"; return false; }
            bool supported = left.contact || right.contact;
            if (!supported)
                return TryMatchFlight(source, sourceTime, target, anchorFoot, anchor, out match, out reason);
            var candidates = new List<CombatFootstepMatch>();
            var sourcePhases = new[] { left, right };
            foreach (var from in sourcePhases)
            {
                if (supported && !from.contact) continue;
                if (anchorFoot.HasValue && from.foot != anchorFoot.Value) continue;
                if (!TryBuildPhases(target, from.foot, out var phases)) continue;
                foreach (var to in phases)
                {
                    if (to.contact != from.contact || (anchorFoot.HasValue && !SamePhase(to, anchor))) continue;
                    float targetTime = from.progress == 1 ? to.end : to.start + from.progress * to.Duration;
                    if (target.looping) targetTime = Wrap(targetTime, target.Duration);
                    if (!TryGetPhase(target, CombatFoot.Left, targetTime, out var targetLeft) ||
                        !TryGetPhase(target, CombatFoot.Right, targetTime, out var targetRight) ||
                        targetLeft.contact != left.contact || targetRight.contact != right.contact) continue;
                    // A phase that starts at this boundary takes precedence over the preceding phase.
                    var activeTarget = from.foot == CombatFoot.Left ? targetLeft : targetRight;
                    if (!SamePhase(to, activeTarget)) continue;
                    float rate = to.Duration / from.Duration;
                    if (!Finite(rate) || rate <= 0 || !Finite(targetTime)) continue;
                    var candidate = new CombatFootstepMatch
                    {
                        sourcePhase = from, targetPhase = activeTarget, targetTime = targetTime, targetRateRatio = rate,
                        sourceLeftContact = left.contact, sourceRightContact = right.contact,
                        targetLeftContact = targetLeft.contact, targetRightContact = targetRight.contact
                    };
                    bool duplicate = false;
                    foreach (var prior in candidates)
                        if (Mathf.Abs(prior.targetTime - candidate.targetTime) <= Epsilon &&
                            Mathf.Abs(prior.targetRateRatio - candidate.targetRateRatio) <= Epsilon * Mathf.Max(1, prior.targetRateRatio))
                        { duplicate = true; break; }
                    if (!duplicate) candidates.Add(candidate);
                }
            }
            if (candidates.Count == 0)
            {
                reason = supported ? "目标没有兼容的支撑阶段，或另一只脚的接触状态不一致；请配置恢复过渡或重新选择切点。" :
                    "来源处于双脚腾空阶段，目标没有兼容的腾空阶段；请配置恢复过渡或重新选择切点。";
                if (anchorFoot.HasValue) reason = "所选目标锚点无法匹配当前左右脚状态。" + reason;
                return false;
            }
            if (candidates.Count > 1)
            { reason = "存在多个兼容的脚步切入位置，匹配有歧义；请指定目标脚步锚点或使用更短的过渡素材。"; return false; }
            match = candidates[0];
            return true;
        }

        struct FlightInterval
        {
            public float start, end;
            public int landingMask, departureMask;
            public float Duration => end - start;
        }

        static bool TryMatchFlight(CombatFootstepProfile source, float sourceTime, CombatFootstepProfile target,
            CombatFoot? anchorFoot, CombatFootstepPhase anchor, out CombatFootstepMatch match, out string reason)
        {
            match = default; reason = "";
            float sample = source.looping ? Wrap(sourceTime, source.Duration) : sourceTime;
            var sourceFlights = FlightIntervals(source);
            FlightInterval from = default;
            bool found = false; float progress = 0;
            foreach (var interval in sourceFlights)
            {
                float local = sample;
                if (source.looping && interval.end > source.Duration && local < interval.start) local += source.Duration;
                bool atTail = !source.looping && sample == source.Duration && interval.end == source.Duration;
                if (local < interval.start || local >= interval.end && !atTail) continue;
                from = interval; progress = Mathf.Clamp01((local - from.start) / from.Duration); found = true; break;
            }
            if (!found) { reason = "来源缺少有效的双脚腾空区间，请检查落地与离地标记。"; return false; }

            var candidates = new List<CombatFootstepMatch>();
            foreach (var to in FlightIntervals(target))
            {
                // A right-landing flight must not be mapped into the opposite half of a stride.
                // If a clip ends without a landing event, retain the departure side.
                if (to.landingMask != from.landingMask || from.landingMask == 0 && to.departureMask != from.departureMask) continue;
                float targetTime = progress == 1 ? to.end : to.start + progress * to.Duration;
                if (target.looping) targetTime = Wrap(targetTime, target.Duration);
                float rate = to.Duration / from.Duration;
                if (!Finite(targetTime) || !Finite(rate) || rate <= 0) continue;
                if (!TryGetPhase(target, CombatFoot.Left, targetTime, out var targetLeft) ||
                    !TryGetPhase(target, CombatFoot.Right, targetTime, out var targetRight) ||
                    targetLeft.contact || targetRight.contact) continue;
                if (anchorFoot.HasValue && !SamePhase(anchorFoot.Value == CombatFoot.Left ? targetLeft : targetRight, anchor)) continue;
                CombatFoot foot = anchorFoot ?? (from.landingMask == 2 || from.landingMask == 0 && from.departureMask == 2 ? CombatFoot.Right : CombatFoot.Left);
                candidates.Add(new CombatFootstepMatch
                {
                    sourcePhase = new CombatFootstepPhase { foot = foot, contact = false, start = from.start, end = from.end, progress = progress },
                    targetPhase = new CombatFootstepPhase { foot = foot, contact = false, start = to.start, end = to.end, progress = progress },
                    targetTime = targetTime, targetRateRatio = rate
                });
            }
            if (candidates.Count == 0)
            {
                reason = "来源处于双脚腾空阶段，目标没有兼容的腾空阶段或下一次落地侧别不同。";
                if (anchorFoot.HasValue) reason = "所选目标锚点无法匹配当前左右脚状态。腾空切换请选择目标摆动区间。" + reason;
                return false;
            }
            if (candidates.Count > 1)
            { reason = "目标存在多段下一次落地侧别相同的腾空区间，匹配有歧义；请指定目标脚步区间。"; return false; }
            match = candidates[0]; return true;
        }

        static List<FlightInterval> FlightIntervals(CombatFootstepProfile profile)
        {
            var result = new List<FlightInterval>();
            if (!TryBuildPhases(profile, CombatFoot.Left, out var left) || !TryBuildPhases(profile, CombatFoot.Right, out var right)) return result;
            foreach (var a in left)
            {
                if (a.contact) continue;
                foreach (var b in right)
                {
                    if (b.contact) continue;
                    for (int cycle = profile.looping ? -1 : 0; cycle <= (profile.looping ? 1 : 0); cycle++)
                    {
                        float offset = cycle * profile.Duration;
                        float start = Mathf.Max(a.start, b.start + offset), end = Mathf.Min(a.end, b.end + offset);
                        if (!Finite(start) || !Finite(end) || end - start <= Epsilon || start < 0 || profile.looping && start >= profile.Duration) continue;
                        result.Add(new FlightInterval { start = start, end = end,
                            landingMask = EventFeet(profile, end, true), departureMask = EventFeet(profile, start, false) });
                    }
                }
            }
            return result;
        }

        static int EventFeet(CombatFootstepProfile profile, float time, bool landing)
        {
            float sample = profile.looping ? Wrap(time, profile.Duration) : time;
            int mask = 0;
            foreach (var marker in profile.markers)
            {
                if (Down(marker.kind) != landing) continue;
                float distance = Mathf.Abs(marker.time - sample);
                if (profile.looping) distance = Mathf.Min(distance, profile.Duration - distance);
                if (distance <= Epsilon) mask |= Foot(marker.kind) == CombatFoot.Left ? 1 : 2;
            }
            return mask;
        }

        static bool ValidateBasics(CombatFootstepProfile profile, List<string> errors)
        {
            if (!profile) { errors.Add("脚步配置不存在。"); return false; }
            if (!profile.clip || !Finite(profile.Duration) || profile.Duration <= Epsilon)
            { errors.Add("请设置时长大于零的有效动画素材。"); return false; }
            if (profile.authoringFps < 1 || profile.authoringFps > 240) errors.Add("制作帧率必须在 1 至 240 之间。");
            if (profile.markers == null) { errors.Add("脚步标记列表为空引用。"); return false; }
            return true;
        }

        static bool ValidateFoot(CombatFootstepProfile profile, CombatFoot foot, List<string> errors,
            out List<(CombatFootstepEvent kind, float time)> markers)
        {
            int before = errors.Count;
            markers = FootMarkers(profile, foot);
            string name = foot == CombatFoot.Left ? "左脚" : "右脚";
            if (markers.Count == 0) { errors.Add(name + "缺少落地与离地标记；静态支撑至少需要一个落地标记。"); return false; }
            for (int i = 0; i < markers.Count; i++)
            {
                if (!ValidMarkerTime(profile, markers[i].time)) { errors.Add(name + "的标记时间超出素材范围或不是有限数值。"); continue; }
                if (i == 0) continue;
                if (markers[i].time - markers[i - 1].time <= Epsilon) errors.Add(name + "的两个标记时间重合，阶段时长必须大于零。");
                if (Down(markers[i].kind) == Down(markers[i - 1].kind)) errors.Add(name + "的落地和离地事件必须交替，不能重复落地或重复离地。");
            }
            if (profile.looping)
            {
                if (markers.Count < 2 || Down(markers[0].kind) == Down(markers[markers.Count - 1].kind))
                    errors.Add(name + "的循环标记必须完整配对，并在周期交界处保持落地与离地交替。");
                if (before == errors.Count && profile.Duration - markers[markers.Count - 1].time + markers[0].time <= Epsilon)
                    errors.Add(name + "的循环首尾标记时间重合，阶段时长必须大于零。");
            }
            else if (!Down(markers[0].kind))
                errors.Add(name + "首个事件是离地，缺少之前的落地依据；请先标记落地。");
            return before == errors.Count;
        }

        static List<(CombatFootstepEvent kind, float time)> FootMarkers(CombatFootstepProfile profile, CombatFoot foot)
        {
            var markers = new List<(CombatFootstepEvent kind, float time)>();
            float duration = profile.Duration;
            foreach (var marker in profile.markers)
            {
                if (marker == null || !Enum.IsDefined(typeof(CombatFootstepEvent), marker.kind) || Foot(marker.kind) != foot) continue;
                // Keep the authored marker visible at the tail while using the loop's first instant for phase queries.
                float time = profile.looping && marker.time == duration ? 0 : marker.time;
                markers.Add((marker.kind, time));
            }
            markers.Sort((a, b) => a.time.CompareTo(b.time));
            return markers;
        }

        static bool TryBuildPhases(CombatFootstepProfile profile, CombatFoot foot, out List<CombatFootstepPhase> phases)
        {
            phases = new List<CombatFootstepPhase>();
            var errors = new List<string>();
            if (!ValidateBasics(profile, errors) || errors.Count != 0 || !ValidateFoot(profile, foot, errors, out var markers)) return false;
            if (!profile.looping && markers[0].time > 0)
                phases.Add(new CombatFootstepPhase { foot = foot, contact = false, start = 0, end = markers[0].time });
            for (int i = 0; i < markers.Count; i++)
            {
                float end = i + 1 < markers.Count ? markers[i + 1].time :
                    profile.looping ? markers[0].time + profile.Duration : profile.Duration;
                // A non-looping end marker closes the preceding phase without starting a new interval.
                if (end <= markers[i].time) continue;
                phases.Add(new CombatFootstepPhase { foot = foot, contact = Down(markers[i].kind), start = markers[i].time, end = end });
            }
            return phases.Count > 0;
        }

        static bool TryFindPhase(CombatFootstepProfile profile, List<CombatFootstepPhase> phases, float time, out CombatFootstepPhase phase)
        {
            phase = default;
            float sample = profile.looping ? Wrap(time, profile.Duration) : time;
            foreach (var candidate in phases)
            {
                float local = sample;
                if (profile.looping && candidate.end > profile.Duration && local < candidate.start) local += profile.Duration;
                bool atClipEnd = !profile.looping && sample == profile.Duration && candidate.end == profile.Duration;
                if (local < candidate.start || (local >= candidate.end && !atClipEnd)) continue;
                phase = candidate;
                phase.progress = Mathf.Clamp01((local - phase.start) / phase.Duration);
                return true;
            }
            return false;
        }

        static bool ValidMarkerTime(CombatFootstepProfile profile, float time) =>
            Finite(time) && time >= 0 && time <= profile.Duration;
        static bool ValidTime(CombatFootstepProfile profile, float time) => profile && profile.clip &&
            Finite(time) && time >= 0 && Finite(profile.Duration) && profile.Duration > Epsilon && (profile.looping || time <= profile.Duration);
        static float Wrap(float time, float duration) => (float)((double)time % duration);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static CombatFoot Foot(CombatFootstepEvent kind) => kind == CombatFootstepEvent.LeftDown || kind == CombatFootstepEvent.LeftUp ? CombatFoot.Left : CombatFoot.Right;
        static bool Down(CombatFootstepEvent kind) => kind == CombatFootstepEvent.LeftDown || kind == CombatFootstepEvent.RightDown;
        static bool SamePhase(CombatFootstepPhase a, CombatFootstepPhase b) => a.foot == b.foot && a.contact == b.contact &&
            Mathf.Abs(a.start - b.start) <= Epsilon && Mathf.Abs(a.end - b.end) <= Epsilon;
    }
}
