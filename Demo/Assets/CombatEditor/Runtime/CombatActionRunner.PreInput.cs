using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        sealed class WaitingInput
        {
            public CombatActionInstance source;
            public ActionTransition edge;
            public CombatInterruptWindow window;
            public CombatInputHistory.Record record;
            public int generation;
            public bool opened, submitting;
            public string Name => window?.displayName ?? edge.displayName;
            public string Id => window?.id ?? edge.id;
        }
        readonly struct InputTimeSpan
        {
            public readonly float start, end;
            public readonly double length;
            public InputTimeSpan(float start, float end, double length)
            { this.start = start; this.end = end; this.length = length; }
        }
        readonly Dictionary<string, WaitingInput> waitingInputs = new Dictionary<string, WaitingInput>();
        readonly List<InputTimeSpan> inputTimeSpans = new List<InputTimeSpan>();
        CombatActionInstance preInputFrame;
        double preInputFrameStart, inputPlaybackLength;
        float preInputFramePose, preInputFreeze;
        const float InputWindowTolerance = .00001f;

        static CombatPreInput PreInput(ActionTransition edge, CombatInterruptWindow window)
            => window == null ? edge.preInput : window.preInput;
        static string WaitingKey(ActionTransition edge, CombatInterruptWindow window)
            => (window?.id ?? "跳转") + "|" + edge.id;

        void BeginPreInputFrame(CombatActionInstance instance, double inputStart, float freeze)
        {
            preInputFrame = instance; preInputFrameStart = inputStart;
            preInputFramePose = instance.Time; preInputFreeze = freeze;
            inputTimeSpans.Clear();
            inputPlaybackLength = 0;
        }
        void AddInputTimeSpan(float start, float end, double length)
        {
            if (length <= 0) return;
            inputTimeSpans.Add(new InputTimeSpan(start, end, length));
            inputPlaybackLength += length;
        }

        double SampledInputTime(CombatActionInstance instance)
            => Math.Min(InputTime, preInputFrameStart + preInputFreeze + inputPlaybackLength / instance.Definition.playbackSpeed);

        // Map the input's timestamp through this frame's actual playback, including hitstop,
        // hold poses and compressed sustain loops. InputTime itself continues in real seconds.
        float InputActionTime(CombatActionInstance instance, double inputTime)
        {
            double offset = Math.Max(0, inputTime - preInputFrameStart - preInputFreeze) * instance.Definition.playbackSpeed;
            if (offset <= InputWindowTolerance) return preInputFramePose;
            foreach (var span in inputTimeSpans)
            {
                if (offset <= span.length + InputWindowTolerance)
                {
                    float clipLength = span.end - span.start;
                    if (clipLength <= 0) return span.start;
                    if (span.length > clipLength + InputWindowTolerance)
                        offset = offset % clipLength;
                    return Mathf.Clamp(span.start + (float)offset, span.start, span.end);
                }
                offset -= span.length;
            }
            return instance.Time;
        }
        bool PreInputExecutionOpen(CombatActionInstance instance, float start, float end)
            => instance.Time >= start - InputWindowTolerance && instance.Time <= end + InputWindowTolerance ||
               ReferenceEquals(preInputFrame, instance) && TraversedWindow(start, end);

        void PreInputDiagnostic(WaitingInput pending, string message)
        {
            if (!DetailedDiagnosticsEnabled && (EnabledDiagnosticCategories & CombatRuntimeDiagnosticCategory.Input) == 0) return;
            string kind = PreInput(pending.edge, pending.window)?.enabled == true ? "预输入" : "执行段输入";
            RecordDiagnostic(CombatTraceKind.Input, pending.source.Definition.id, pending.Id, 0, pending.source.Serial,
                kind + "「" + pending.Name + "」 #" + pending.record.sequence + "：" + message,
                category: CombatRuntimeDiagnosticCategory.Input, inputSequence: pending.record.sequence);
        }
        void CancelWaiting(string key, WaitingInput pending, string reason)
        {
            waitingInputs.Remove(key);
            ConsumeUnclaimedPreInput(pending.record);
            if (!pending.submitting) PreInputDiagnostic(pending, reason);
        }
        void ConsumeUnclaimedPreInput(CombatInputHistory.Record record)
        {
            foreach (var pending in waitingInputs.Values)
                if (ReferenceEquals(pending.record, record) || record.pressId != 0 && pending.record.pressId == record.pressId) return;
            Inputs.ConsumeBuffered(record);
        }
        void ClearPreInputs(CombatActionInstance source, string reason)
        {
            foreach (var pair in new List<KeyValuePair<string, WaitingInput>>(waitingInputs))
                if (ReferenceEquals(pair.Value.source, source)) CancelWaiting(pair.Key, pair.Value, "取消：" + reason);
        }
        void CapturePreInput(CombatActionInstance instance, ActionTransition edge, CombatInterruptWindow window)
        {
            var settings = PreInput(edge, window);
            if (edge.IsAutomatic) return;
            string key = WaitingKey(edge, window);
            float start = window?.start ?? edge.start, end = window?.end ?? edge.end;
            float acceptanceStart = settings?.Start(start) ?? start;
            double sampledUntil = SampledInputTime(instance);
            waitingInputs.TryGetValue(key, out var pending);
            if (pending != null && (pending.generation != Inputs.Generation ||
                !Inputs.BufferedInputValid(pending.record, edge.minimumHold, InputTime)))
            {
                CancelWaiting(key, pending, pending.generation != Inputs.Generation ? "取消：输入已清空" :
                    pending.record.consumed ? "取消：输入已被其他规则消费" : "取消：长按已松开");
                pending = null;
            }
            bool accepts(CombatInputHistory.Record record, double eventTime)
            {
                if (pending != null && record.sequence <= pending.record.sequence) return false;
                if (eventTime < instance.StartedAt - InputWindowTolerance || eventTime < preInputFrameStart - InputWindowTolerance ||
                    eventTime > sampledUntil + InputWindowTolerance) return false;
                if (record.sequence <= instance.preInputBaseline)
                {
                    // A physical hold may reach its threshold in the same tick that starts this action.
                    bool holdReachedThreshold = record.gesture == InputGesture.Hold &&
                        (eventTime > instance.StartedAt + InputWindowTolerance ||
                         record.pressId != 0 && record.pressTime < instance.StartedAt && eventTime > record.pressTime);
                    if (!holdReachedThreshold) return false;
                }
                float pose = InputActionTime(instance, eventTime);
                bool inRange = pose >= acceptanceStart - InputWindowTolerance && pose <= end + InputWindowTolerance;
                if (!inRange && DetailedDiagnosticsEnabled)
                    RecordRuleSkipped(edge, instance, record.sequence, pose < acceptanceStart ? "preinput-too-early" : "preinput-too-late",
                        "输入发生在动作 " + pose.ToString("F3") + " 秒，不在输入接收范围 " +
                        acceptanceStart.ToString("F3") + "～" + end.ToString("F3") + " 秒内", window?.id);
                return inRange;
            }
            if (Inputs.MatchWindow(edge, InputTime, instance.StartedAt, accepts, out var latest))
            {
                long beforeSequence = latest.sequence;
                while (Inputs.MatchWindow(edge, InputTime, instance.StartedAt,
                    (candidate, eventTime) => candidate.sequence < beforeSequence && accepts(candidate, eventTime), out var older))
                {
                    beforeSequence = older.sequence;
                    ConsumeUnclaimedPreInput(older);
                }
                // One pending input per rule. Superseded presses are consumed, never queued as a chain.
                if (pending != null) CancelWaiting(key, pending, "取消：被较新的输入替换");
                pending = new WaitingInput { source = instance, edge = edge, window = window, record = latest, generation = Inputs.Generation };
                waitingInputs[key] = pending;
                PreInputDiagnostic(pending, "已记录；等待执行段 " + start.ToString("F3") + "～" + end.ToString("F3") + " 秒");
            }
            if (pending == null) return;
            if (instance.Time > end + InputWindowTolerance && !PreInputExecutionOpen(instance, start, end))
                CancelWaiting(key, pending, "过期：执行段已结束");
        }
        bool MatchPreInput(CombatActionInstance instance, ActionTransition edge, CombatInterruptWindow window,
            out CombatInputHistory.Record record, out WaitingInput pending)
        {
            record = null; waitingInputs.TryGetValue(WaitingKey(edge, window), out pending);
            if (pending == null || pending.record.consumed || pending.generation != Inputs.Generation ||
                !Inputs.BufferedInputValid(pending.record, edge.minimumHold, InputTime)) return false;
            if (!PreInputExecutionOpen(instance, window?.start ?? edge.start, window?.end ?? edge.end)) return false;
            if (!pending.opened) { pending.opened = true; PreInputDiagnostic(pending, "执行段已开放；检查命中、资源与条件"); }
            record = pending.record; return true;
        }
    }
}
