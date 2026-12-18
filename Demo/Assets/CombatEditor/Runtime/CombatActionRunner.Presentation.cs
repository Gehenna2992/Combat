using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        sealed class PresentationPlayback
        {
            public readonly Dictionary<string, bool> sounds = new Dictionary<string, bool>();
            // A null entry records an interval entered without an effect to play.
            public readonly Dictionary<string, CombatEffectCue> effects = new Dictionary<string, CombatEffectCue>();
        }
        readonly Dictionary<CombatActionInstance, PresentationPlayback> presentationPlayback = new Dictionary<CombatActionInstance, PresentationPlayback>();
        bool hasPresentationCues;
        public event Action<CombatActionInstance, CombatAudioCue> AudioCue;
        public event Action<CombatActionInstance, CombatEffectCue, float> EffectCueStarted;
        public event Action<CombatActionInstance, CombatEffectCue> EffectCueEnded;

        void InitializePresentationDefinitions()
            => hasPresentationCues = definitions.Values.Any(action => action.audioCues.Count > 0 || action.effectCues.Count > 0);

        void InitializePresentation(CombatActionInstance instance)
        {
            if (Current != instance) return;
            var playback = new PresentationPlayback();
            presentationPlayback.Add(instance, playback);
            // Starting halfway through an action never replays sounds from its skipped portion.
            foreach (var cue in instance.Definition.audioCues)
                if (cue.start < instance.Time - .00001f) playback.sounds[cue.id] = cue.repeatOnLoop;
            SamplePresentation(instance, instance.Time, instance.Time, true);
        }

        bool PresentationEffectActive(CombatActionInstance instance, CombatEffectCue cue, float time)
        {
            var sustain = instance.Definition.sustain;
            if (sustain?.enabled == true && instance.Phase == CombatActionPhase.Sustain)
            {
                if (cue.start >= sustain.end) return false;
                if (cue.start <= sustain.start && cue.end >= sustain.end) return true;
            }
            return time >= cue.start && time < cue.end;
        }

        void SamplePresentation(CombatActionInstance instance, float previous, float time, bool initialize = false,
            float remainingActionTime = 0)
        {
            if (!presentationPlayback.TryGetValue(instance, out var playback)) return;
            // End intervals before starting others at a shared boundary. Remove ownership before callbacks.
            foreach (var cue in instance.Definition.effectCues)
            {
                if (Current != instance) return;
                if (!PresentationEffectActive(instance, cue, time) && playback.effects.Remove(cue.id, out var active) && active != null)
                {
                    if (DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Feedback))
                        RecordPresentationDispatch(instance, cue.id, "时间轴特效结束调度：「" + cue.name + "」；已发出结束通知。");
                    EffectCueEnded?.Invoke(instance, active);
                }
            }
            foreach (var cue in instance.Definition.audioCues)
            {
                if (Current != instance) return;
                var sustain = instance.Definition.sustain;
                if (sustain?.enabled == true && instance.Phase == CombatActionPhase.Sustain && cue.start >= sustain.end) continue;
                bool crossed = initialize ? Mathf.Abs(cue.start - time) < .00001f : previous < cue.start && time >= cue.start;
                if (crossed && !playback.sounds.ContainsKey(cue.id))
                {
                    var branch = SelectBuffBranch(cue.buffBranches);
                    var effective = branch == null ? cue : cue.ApplyBranch(branch);
                    playback.sounds.Add(cue.id, effective.repeatOnLoop);
                    if (!effective.clip) continue;
                    if (DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Feedback))
                        RecordPresentationDispatch(instance, cue.id, "时间轴音效调度：「" + effective.name + "」；实际播放由角色表现接收器处理。");
                    AudioCue?.Invoke(instance, effective);
                }
            }
            foreach (var cue in instance.Definition.effectCues)
            {
                if (Current != instance) return;
                if (PresentationEffectActive(instance, cue, time) && !playback.effects.ContainsKey(cue.id))
                {
                    var branch = SelectBuffBranch(cue.buffBranches);
                    var active = branch == null ? cue : cue.ApplyBranch(branch);
                    playback.effects.Add(cue.id, active.prefab ? active : null);
                    if (!active.prefab) continue;
                    if (DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Feedback))
                        RecordPresentationDispatch(instance, cue.id, "时间轴特效开始调度：「" + cue.name + "」；实际生成与挂点处理由角色表现接收器完成。");
                    // Elapsed already includes the rest of this span. Match the cue age to that clock.
                    float age = Mathf.Max(0, time - cue.start) + remainingActionTime;
                    EffectCueStarted?.Invoke(instance, active, age);
                }
            }
        }

        void SynchronizePresentation(CombatActionInstance instance, bool samplePoint = false)
            => SamplePresentation(instance, instance.Time, instance.Time, samplePoint);

        void RewindPresentationLoop(CombatActionInstance instance)
        {
            if (!presentationPlayback.TryGetValue(instance, out var playback)) return;
            var sustain = instance.Definition.sustain;
            foreach (var cue in instance.Definition.audioCues)
                if (cue.start >= sustain.start && cue.start < sustain.end &&
                    playback.sounds.TryGetValue(cue.id, out bool repeat) && repeat) playback.sounds.Remove(cue.id);
            SamplePresentation(instance, instance.Time, instance.Time, true);
        }

        void ReleasePresentation(CombatActionInstance instance)
        {
            if (!presentationPlayback.TryGetValue(instance, out var playback)) return;
            presentationPlayback.Remove(instance);
            foreach (var active in playback.effects.Values)
            {
                if (active == null) continue;
                if (DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Feedback))
                    RecordPresentationDispatch(instance, active.id, "时间轴特效结束调度：「" + active.name + "」；来源动作已结束。");
                EffectCueEnded?.Invoke(instance, active);
            }
        }
    }
}
