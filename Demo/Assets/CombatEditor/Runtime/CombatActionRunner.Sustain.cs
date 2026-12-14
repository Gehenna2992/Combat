using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public readonly struct CombatSustainResult
    {
        public readonly string ActionId;
        public readonly string Reason;
        public readonly float SustainSeconds;
        public readonly int ChargeLevel;
        internal CombatSustainResult(string actionId, string reason, float seconds, int level)
        { ActionId = actionId; Reason = reason; SustainSeconds = seconds; ChargeLevel = level; }
    }

    public sealed partial class CombatActionRunner
    {
        readonly List<Vector2> traversedSpans = new List<Vector2>();
        CombatActionInstance sustainExitSource;
        string sustainExitTarget;
        public CombatSustainResult LastSustainResult { get; private set; }

        void InitializeSustain(CombatActionInstance instance, CombatActionInstance source)
        {
            var definition = instance.Definition.sustain;
            instance.Phase = definition != null && definition.enabled
                ? instance.Time >= definition.end ? CombatActionPhase.Exit : instance.Time >= definition.start ? CombatActionPhase.Sustain : CombatActionPhase.Enter
                : CombatActionPhase.Enter;
            if (definition != null && definition.enabled) instance.sustainDeadline = definition.initialSeconds;
            foreach (var record in Inputs.Records) instance.sustainInputSequence = Math.Max(instance.sustainInputSequence, record.sequence);
            if (ReferenceEquals(source, sustainExitSource) && instance.Definition.id == sustainExitTarget)
            {
                instance.ChargeSeconds = LastSustainResult.SustainSeconds;
                instance.ChargeLevel = LastSustainResult.ChargeLevel;
            }
        }

        bool TraversedWindow(float start, float end)
        {
            foreach (var span in traversedSpans) if (span.x < end && span.y >= start) return true;
            return false;
        }

        bool ReachedActionPoint(float point)
        {
            if (preInputFramePose == point) return true;
            foreach (var span in traversedSpans)
                if (span.x <= point && span.y >= point) return true;
            return false;
        }

        bool SampleActionSpan(CombatActionInstance instance, float next)
        {
            // Process authored effect boundaries in chronological order, including a frame that crosses several cues.
            var boundaries = new List<float>();
            var tracking = instance.Definition.tracking;
            if (tracking?.enabled == true)
            {
                if (tracking.start > instance.Time && tracking.start < next) boundaries.Add(tracking.start);
                if (tracking.end > instance.Time && tracking.end < next) boundaries.Add(tracking.end);
            }
            foreach (var cue in instance.Definition.buffCues)
            {
                if (cue.start > instance.Time && cue.start < next) boundaries.Add(cue.start);
                if (cue.mode != CombatBuffCueMode.PointTimed && cue.end > instance.Time && cue.end < next) boundaries.Add(cue.end);
            }
            foreach (var cue in instance.Definition.audioCues)
                if (cue.start > instance.Time && cue.start < next) boundaries.Add(cue.start);
            foreach (var cue in instance.Definition.effectCues)
            {
                if (cue.start > instance.Time && cue.start < next) boundaries.Add(cue.start);
                if (cue.end > instance.Time && cue.end < next) boundaries.Add(cue.end);
            }
            bool sampleAllWindows = instance.Definition.buffCues.Count > 0 || instance.Definition.windows.Exists(window => window.effectRules.Count > 0);
            foreach (var window in instance.Definition.windows)
                {
                    // Root queries sample a crossed window once. Exact boundary poses are
                    // needed only when tracking, animated mounts, sweeps or repeated hits use them.
                    bool sampleHitPoses = window.kind == CombatWindowKind.Hit && (tracking?.enabled == true ||
                        window.detection != null && (window.detection.sweep ||
                            window.detection.attachment != CombatEffectAttachment.ActorRoot || window.detection.repeatInterval > 0));
                    if (!sampleAllWindows && !sampleHitPoses && window.buffBranches?.Count is not > 0) continue;
                    if(window.start>instance.Time&&window.start<next)boundaries.Add(window.start);
                    if(window.end>instance.Time&&window.end<next)boundaries.Add(window.end);
                }
            boundaries.Sort();
            foreach (float boundary in boundaries)
                if (boundary > instance.Time && !SampleActionSegment(instance, boundary, next - boundary)) return false;
            return SampleActionSegment(instance, next);
        }

        bool SampleActionSegment(CombatActionInstance instance, float next, float remainingActionTime = 0)
        {
            float old = instance.Time;
            instance.Time = next;
            SynchronizeWindows(instance, next);
            if (Current != instance) return false;
            SampleBuffs(instance, old, next);
            if (Current != instance) return false;
            if (next > old)
            {
                traversedSpans.Add(new Vector2(old, next));
                AddInputTimeSpan(old, next, next - old);
            }
            SampleInputBuffs(instance, SampledInputTime(instance));
            if (Current != instance) return false;
            if (next > old)
            {
                CombatMotion.SampleDelta(instance.Definition, old, next, out var delta, out var turn);
                MotionSampleStart = old; MotionSampleDelta = (next - old) / instance.Definition.playbackSpeed;
                Motion?.Invoke(instance, delta, turn);
                if (Current != instance) return false;
                SamplePresentation(instance, old, next, remainingActionTime: remainingActionTime);
                if (Current != instance) return false;
                foreach (var window in instance.Definition.windows)
                {
                    if (window.kind != CombatWindowKind.Hit || next < window.start || old >= window.end) continue;
                    if (instance.Phase == CombatActionPhase.Sustain && window.end <= instance.Definition.sustain.start) continue;
                    SampleHitWindow(instance, window, old, next);
                    if (Current != instance) return false;
                }
                CompleteHitWindows(instance, old, next);
                if (Current != instance) return false;
            }
            UpdateComboProgress(instance, old, next);
            return Current == instance;
        }

        bool SampleSustainCycles(CombatActionInstance instance, double cycles)
        {
            var definition = instance.Definition.sustain;
            instance.Time = definition.end;
            SynchronizeWindows(instance, instance.Time);
            if (Current != instance) return false;
            SampleBuffs(instance, definition.start, definition.end);
            if (Current != instance) return false;
            traversedSpans.Add(new Vector2(definition.start, definition.end));
            AddInputTimeSpan(definition.start, definition.end, cycles * (definition.end - definition.start));
            // Repeated root transforms compose in actor space. A rewind of the clip itself has no displacement.
            CombatMotion.SampleDelta(instance.Definition, definition.start, definition.end, out var step, out var yaw);
            double radians = Math.IEEERemainder(yaw, 360) * Math.PI / 180;
            double denominator = Math.Sin(radians / 2);
            double cos, sin;
            if (Math.Abs(denominator) < 1e-10) { cos = cycles; sin = 0; }
            else
            {
                double scale = Math.Sin(cycles * radians / 2) / denominator;
                cos = scale * Math.Cos((cycles - 1) * radians / 2);
                sin = scale * Math.Sin((cycles - 1) * radians / 2);
            }
            var delta = new Vector3(FiniteFloat(cos * step.x + sin * step.z), FiniteFloat(cycles * step.y),
                FiniteFloat(cos * step.z - sin * step.x));
            MotionSampleStart = definition.start;
            MotionSampleDelta = FiniteFloat(cycles * (definition.end - definition.start) / instance.Definition.playbackSpeed);
            Motion?.Invoke(instance, delta, FiniteFloat(cycles * yaw));
            if (Current != instance) return false;
            foreach (var window in instance.Definition.windows)
            {
                if (window.kind != CombatWindowKind.Hit || definition.end < window.start || definition.start >= window.end) continue;
                // All cycles share this instance's hit registry, so a skipped full cycle cannot create another hit on an old target.
                SampleHitWindow(instance, window, definition.start, definition.end);
                if (Current != instance) return false;
            }
            UpdateComboProgress(instance, definition.start, definition.end);
            if (Current == instance)
            {
                instance.Time = definition.start;
                SynchronizeWindows(instance, instance.Time);
                SampleBuffs(instance, instance.Time, instance.Time);
            }
            return Current == instance;
        }

        static float FiniteFloat(double value) => (float)Math.Max(-float.MaxValue, Math.Min(float.MaxValue, value));
        static float AccumulateSeconds(float current, float delta) => FiniteFloat((double)current + delta);

        void ConsumeRepeatInputs(CombatActionInstance instance, CombatSustainDefinition definition)
        {
            long highest = instance.sustainInputSequence;
            // Snapshot protects iteration from later callbacks and lets every physical click extend once.
            foreach (var record in new List<CombatInputHistory.Record>(Inputs.Records))
            {
                if (record.sequence <= instance.sustainInputSequence || record.time > InputTime) continue;
                highest = Math.Max(highest, record.sequence);
                if (record.consumed || record.gesture != InputGesture.Press || record.key != definition.inputKey || record.time < instance.StartedAt) continue;
                instance.sustainDeadline = AccumulateSeconds(instance.sustainDeadline, definition.extensionSeconds);
                if (definition.maximumSeconds > 0) instance.sustainDeadline = Mathf.Min(definition.maximumSeconds, instance.sustainDeadline);
                Inputs.Consume(record);
                AddTrace(CombatTraceKind.Input, instance.Definition.id, null, instance.RequestId, instance.Serial,
                    "连点续时：剩余 " + Mathf.Max(0, instance.sustainDeadline - instance.SustainTime).ToString("F2") + " 秒", false,
                    category: CombatRuntimeDiagnosticCategory.Sustain | CombatRuntimeDiagnosticCategory.Input, inputSequence: record.sequence);
            }
            instance.sustainInputSequence = highest;
        }

        bool AdvanceAction(CombatActionInstance instance, float delta, bool fullyFrozen)
        {
            traversedSpans.Clear();
            var action = instance.Definition;
            var definition = action.sustain;
            if (definition == null || !definition.enabled)
            {
                float remainingTime = Mathf.Max(0, action.duration - instance.Time) / action.playbackSpeed;
                float advanced = Mathf.Min(delta, remainingTime);
                instance.Elapsed = AccumulateSeconds(instance.Elapsed, advanced);
                return SampleActionSpan(instance, advanced >= remainingTime ? action.duration :
                    Mathf.Min(action.duration, instance.Time + advanced * action.playbackSpeed));
            }
            // Input remains buffered during hitstop, while maintenance and its implicit release wait for thawing.
            // An unfrozen Tick(0) still evaluates a release, which is useful for editor and hit-confirm callbacks.
            if (fullyFrozen) return true;
            if (instance.Phase != CombatActionPhase.Exit && definition.mode == CombatSustainMode.RepeatPress)
                ConsumeRepeatInputs(instance, definition);
            if (instance.Phase != CombatActionPhase.Exit && definition.mode == CombatSustainMode.WhileHeld && !Inputs.IsPressed(definition.inputKey))
                if (!ExitSustain(instance, definition, "松开按键", definition.releaseActionId, true)) return false;

            double remaining = delta;
            while (Current == instance)
            {
                if (instance.Phase == CombatActionPhase.Enter)
                {
                    float needed = Mathf.Max(0, definition.start - instance.Time) / action.playbackSpeed;
                    float step = (float)Math.Min(remaining, needed);
                    instance.Elapsed = AccumulateSeconds(instance.Elapsed, step);
                    if (!SampleActionSpan(instance, Mathf.Min(definition.start, instance.Time + step * action.playbackSpeed))) return false;
                    remaining = Math.Max(0, remaining - step);
                    if (step < needed) return true;
                    instance.Phase = CombatActionPhase.Sustain;
                    SynchronizeWindows(instance, instance.Time);
                    SynchronizePresentation(instance);
                    if (Current != instance) return false;
                    AddTrace(CombatTraceKind.Committed, action.id, null, instance.RequestId, instance.Serial, "进入维持阶段：" + action.displayName, false,
                        category: CombatRuntimeDiagnosticCategory.Sustain);
                    // Even a zero-delta tick checks an already expired continuation budget.
                }
                if (instance.Phase == CombatActionPhase.Exit)
                {
                    float remainingTime = Mathf.Max(0, action.duration - instance.Time) / action.playbackSpeed;
                    float step = (float)Math.Min(remaining, remainingTime);
                    instance.Elapsed = AccumulateSeconds(instance.Elapsed, step);
                    return SampleActionSpan(instance, step >= remainingTime ? action.duration :
                        Mathf.Min(action.duration, instance.Time + step * action.playbackSpeed));
                }

                float allowed = (float)remaining;
                string reason = null, target = null;
                bool charge = false;
                if (definition.mode == CombatSustainMode.RepeatPress && instance.sustainDeadline - instance.SustainTime <= allowed)
                { allowed = Mathf.Max(0, instance.sustainDeadline - instance.SustainTime); reason = "连点续时结束"; target = definition.releaseActionId; charge = true; }
                if (definition.maximumSeconds > 0 && definition.maximumSeconds - instance.SustainTime <= allowed)
                { allowed = Mathf.Max(0, definition.maximumSeconds - instance.SustainTime); reason = "达到最大持续时间"; target = definition.maximumActionId; charge = false; }
                if (definition.resourcePerSecond > 0 && Resource / definition.resourcePerSecond <= allowed)
                { allowed = Mathf.Max(0, Resource / definition.resourcePerSecond); reason = "持续动作资源耗尽"; target = definition.exhaustedActionId; charge = false; }
                float phaseTime = definition.playback == CombatSustainPlayback.Loop ? Mathf.Max(0, definition.end - instance.Time) / action.playbackSpeed : float.PositiveInfinity;
                float advanced = Mathf.Min(allowed, phaseTime);
                bool requiresPoseSamples = action.tracking?.enabled == true || action.windows.Exists(window => window.kind == CombatWindowKind.Hit &&
                    window.detection != null && (window.detection.sweep || window.detection.attachment != CombatEffectAttachment.ActorRoot || window.detection.repeatInterval > 0));
                double fullCycles = !requiresPoseSamples && action.buffCues.Count == 0 && action.audioCues.Count == 0 && action.effectCues.Count == 0 && !action.windows.Exists(window => window.effectRules.Count > 0) && definition.playback == CombatSustainPlayback.Loop && instance.Time == definition.start && phaseTime > 0
                    ? Math.Floor(allowed / (double)phaseTime) : 0;
                if (fullCycles >= 2) advanced = Mathf.Min(allowed, (float)(fullCycles * phaseTime));
                instance.SustainTime = AccumulateSeconds(instance.SustainTime, advanced);
                instance.Elapsed = AccumulateSeconds(instance.Elapsed, advanced);
                instance.ChargeSeconds = instance.SustainTime;
                instance.ChargeLevel = ResolveChargeLevel(definition, instance.SustainTime, out _);
                if (definition.resourcePerSecond > 0 && advanced > 0)
                {
                    Effects.SetBase(CombatAttributeKeys.Resource, Mathf.Max(0, Resource - advanced * definition.resourcePerSecond));
                    mutationVersion++;
                    RefreshContext();
                }
                if (definition.playback == CombatSustainPlayback.Loop)
                {
                    if (fullCycles >= 2)
                    {
                        instance.SustainLoops = (int)Math.Min(int.MaxValue, instance.SustainLoops + fullCycles);
                        if (!SampleSustainCycles(instance, fullCycles)) return false;
                    }
                    else if (!SampleActionSpan(instance, Mathf.Min(definition.end, instance.Time + advanced * action.playbackSpeed))) return false;
                }
                else
                {
                    instance.Time = definition.start;
                    AddInputTimeSpan(instance.Time, instance.Time, advanced * action.playbackSpeed);
                    SampleInputBuffs(instance, SampledInputTime(instance));
                    if (Current != instance) return false;
                    SynchronizeWindows(instance, instance.Time);
                    SynchronizePresentation(instance);
                    UpdateComboProgress(instance, instance.Time, instance.Time);
                    if (Current != instance) return false;
                    if (advanced > 0)
                    {
                        MotionSampleStart = instance.Time; MotionSampleDelta = advanced;
                        Motion?.Invoke(instance, Vector3.zero, 0);
                        if (Current != instance) return false;
                        foreach (var window in instance.Definition.windows)
                        {
                            if (window.kind != CombatWindowKind.Hit || instance.Time < window.start || instance.Time >= window.end) continue;
                            SampleHitWindow(instance, window, instance.Time, instance.Time);
                            if (Current != instance) return false;
                        }
                    }
                }
                remaining = Math.Max(0, remaining - advanced);
                if (reason != null && advanced >= allowed)
                {
                    if (!ExitSustain(instance, definition, reason, target, charge)) return false;
                    continue;
                }
                if (definition.playback == CombatSustainPlayback.Loop && instance.Time >= definition.end)
                {
                    if (instance.SustainLoops < int.MaxValue) instance.SustainLoops++;
                    instance.Time = definition.start;
                    SynchronizeWindows(instance, instance.Time);
                    RewindPresentationLoop(instance);
                    if (Current != instance) return false;
                }
                if (remaining <= 0) return true;
            }
            return false;
        }

        static int ResolveChargeLevel(CombatSustainDefinition definition, float seconds, out string target)
        {
            target = null;
            int level = 0;
            for (int i = 0; i < definition.chargeLevels.Count; i++)
            {
                var candidate = definition.chargeLevels[i];
                if (seconds < candidate.minimumSeconds) break;
                level = i + 1; target = candidate.actionId;
            }
            return level;
        }

        bool ExitSustain(CombatActionInstance instance, CombatSustainDefinition definition, string reason, string target, bool charge)
        {
            int level = ResolveChargeLevel(definition, instance.SustainTime, out var chargedTarget);
            if (charge && !string.IsNullOrEmpty(chargedTarget)) target = chargedTarget;
            LastSustainResult = new CombatSustainResult(instance.Definition.id, reason, instance.SustainTime, level);
            instance.ChargeSeconds = instance.SustainTime;
            instance.ChargeLevel = level;
            if (!string.IsNullOrEmpty(target))
            {
                sustainExitSource = instance; sustainExitTarget = target;
                try
                {
                    var result = RequestInternal(new CombatActionRequest
                    { actionId = target, source = CombatActionRequestSource.System, priority = instance.Priority, blendSeconds = definition.exitBlendSeconds }, null);
                    if (result.Accepted || Current != instance) return false;
                }
                finally { sustainExitSource = null; sustainExitTarget = null; }
                // A denied release branch still ends maintenance; the release event remains available.
                AddTrace(CombatTraceKind.Rejected, instance.Definition.id, null, instance.RequestId, instance.Serial,
                    "退出目标未能启动，播放当前动作退出段", false, category: CombatRuntimeDiagnosticCategory.Sustain);
            }
            instance.Phase = CombatActionPhase.Exit;
            instance.Time = definition.end;
            SynchronizeWindows(instance, instance.Time);
            SynchronizePresentation(instance, true);
            if (Current != instance) return false;
            AddTrace(CombatTraceKind.Completed, instance.Definition.id, null, instance.RequestId, instance.Serial,
                reason + "，累计维持 " + instance.SustainTime.ToString("F2") + " 秒", false, category: CombatRuntimeDiagnosticCategory.Sustain);
            return Current == instance;
        }
    }
}
