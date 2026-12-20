using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionActor
    {
        sealed class CueEffectPlayback
        {
            public CombatActionRunner runner;
            public CombatActionInstance instance;
            public CombatEffectCue cue;
            public float age;
            public float elapsed;
            public ParticleSystem[] particles;
            public CombatBladeSweep[] bladeSweeps;
            public GameObject effect;
        }
        sealed class CueAudioPlayback
        {
            public CombatActionRunner runner;
            public CombatActionInstance instance;
            public CombatAudioCue cue;
            public AudioSource source;
        }
        readonly Dictionary<(long, string), CueEffectPlayback> cueEffects = new Dictionary<(long, string), CueEffectPlayback>();
        readonly List<CueAudioPlayback> cueSounds = new List<CueAudioPlayback>();
        readonly List<(Transform visual, CombatImpactPlacement placement)> followingImpacts = new();
        Transform[] impactBones;

        CombatImpactPlacement ResolveImpact(CombatHitResult result)
        {
            var profile = result.feedback;
            if (profile == null || (!profile.impactPrefab && !profile.bloodPrefab)) return default;
            if (profile.impactAttachment == CombatImpactAttachment.NearestBone)
                impactBones ??= CombatImpactPlacement.CollectBones(transform, animator);
            return new CombatImpactPlacement(profile, result.point, result.normal, transform, impactBones);
        }

        void PlayCueAudio(CombatActionInstance instance, CombatAudioCue cue)
        {
            if (!isActiveAndEnabled || !cue.clip || Runner?.Current != instance) return;
            var sourceRunner = Runner;
            var emitter = new GameObject("动作音效：" + cue.name);
            emitter.transform.SetPositionAndRotation(transform.position, transform.rotation);
            var source = emitter.AddComponent<AudioSource>();
            source.playOnAwake = false; source.spatialBlend = 1; source.volume = cue.volume; source.clip = cue.clip;
            source.Play();
            cueSounds.Add(new CueAudioPlayback { runner = sourceRunner, instance = instance, cue = cue, source = source });
            if (PresentationDiagnosticsEnabled(sourceRunner))
                sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, cue.id,
                    "角色音效已提交播放：「" + cue.name + "」；资源「" + cue.clip.name + "」；音量 " + cue.volume.ToString("F3") +
                    "；位置 " + emitter.transform.position + "。");
        }

        void QueueCueEffect(CombatActionInstance instance, CombatEffectCue cue, float age)
        {
            if (!isActiveAndEnabled || !cue.prefab || Runner?.Current != instance) return;
            cueEffects[(instance.Serial, cue.id)] = new CueEffectPlayback { runner = Runner, instance = instance, cue = cue, age = age, elapsed = instance.Elapsed };
        }

        void EndCueEffect(CombatActionInstance instance, CombatEffectCue cue)
        {
            var key = (instance.Serial, cue.id);
            if (!cueEffects.TryGetValue(key, out var playback)) return;
            cueEffects.Remove(key);
            DisposeCueEffect(playback);
        }

        void LateUpdate()
        {
            // Animator poses and any external locomotion updates have finished before following a mount.
            UpdateCueEffects();
            for (int i = followingImpacts.Count - 1; i >= 0; i--)
            {
                var (visual, placement) = followingImpacts[i];
                if (!visual || !placement.anchor) followingImpacts.RemoveAt(i);
                else visual.position = placement.Position;
            }
            for (int index = cueSounds.Count - 1; index >= 0; index--)
            {
                var playback = cueSounds[index];
                var source = playback.source;
                var clip = playback.cue.clip;
                if (source && (source.isPlaying || AudioListener.pause ||
                    clip && clip.loadState == AudioDataLoadState.Loading)) continue;
                if (source) Destroy(source.gameObject);
                cueSounds.RemoveAt(index);
                if (PresentationDiagnosticsEnabled(playback.runner))
                    playback.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, playback.instance, playback.cue.id,
                        "角色音效对象已结束：「" + playback.cue.name + "」；播放生命周期结束或音源被外部销毁。");
            }
        }

        void UpdateCueEffects()
        {
            if (cueEffects.Count == 0) return;
            foreach (var playback in new List<CueEffectPlayback>(cueEffects.Values))
            {
                var cue = playback.cue;
                if (Runner?.Current != playback.instance) { EndCueEffect(playback.instance, cue); continue; }
                bool resolve = !playback.effect || cue.follow;
                Vector3 position = Vector3.zero; Quaternion rotation = Quaternion.identity;
                if (resolve && !CombatEffectPlacement.TryResolve(transform, animator, cue, out position, out rotation, out _, out var reason))
                {
                    EndCueEffect(playback.instance, cue);
                    Runner?.Log(cue.name + "：" + reason);
                    if (PresentationDiagnosticsEnabled(playback.runner))
                        playback.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, playback.instance, cue.id,
                            "角色特效挂点解析失败：「" + cue.name + "」；" + reason + "；已结束该特效区间。",
                            CombatRuntimeDiagnosticSeverity.Warning);
                    continue;
                }
                if (!playback.effect)
                {
                    // Spawn after Playables evaluates: non-following effects also use the current bone pose.
                    playback.effect = Instantiate(cue.prefab, position, rotation);
                    if (playback.effect && PresentationDiagnosticsEnabled(playback.runner))
                        playback.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, playback.instance, cue.id,
                            "角色特效实例已生成：「" + cue.name + "」；资源「" + cue.prefab.name + "」；位置 " + position +
                            "；挂点 " + EffectAttachmentDiagnosticText(cue) + "；" + (cue.follow ? "跟随当前挂点" : "保留生成位置") + "。");
                    // Prefab OnEnable is an extension point and can cancel or replace the source action.
                    if (Runner?.Current != playback.instance || !cueEffects.TryGetValue((playback.instance.Serial, cue.id), out var current) || current != playback)
                    { DisposeCueEffect(playback); continue; }
                    if (!playback.effect) { EndCueEffect(playback.instance, cue); continue; }
                    var systems = new List<ParticleSystem>();
                    foreach (var particle in playback.effect.GetComponentsInChildren<ParticleSystem>(true))
                        if (!particle.transform.parent || !particle.transform.parent.GetComponentInParent<ParticleSystem>()) systems.Add(particle);
                    playback.particles = systems.ToArray();
                    playback.bladeSweeps = playback.effect.GetComponentsInChildren<CombatBladeSweep>(true);
                    float age = playback.age + Mathf.Max(0, playback.instance.Elapsed - playback.elapsed) * playback.instance.Definition.playbackSpeed;
                    foreach (var sweep in playback.bladeSweeps) if (sweep) sweep.BeginCue(cue.end - cue.start, age);
                    foreach (var particle in playback.particles) if (particle) { particle.Simulate(age, true, true, true); particle.Pause(true); }
                }
                else
                {
                    if (cue.follow) playback.effect.transform.SetPositionAndRotation(position, rotation);
                    float delta = Mathf.Max(0, playback.instance.Elapsed - playback.elapsed) * playback.instance.Definition.playbackSpeed;
                    if (delta > 0) foreach (var particle in playback.particles) if (particle) { particle.Simulate(delta, true, false, true); particle.Pause(true); }
                    foreach (var sweep in playback.bladeSweeps) if (sweep) sweep.Sample(delta);
                }
                playback.elapsed = playback.instance.Elapsed;
            }
        }

        void DisposeCueEffect(CueEffectPlayback playback)
        {
            if (!playback.effect) return;
            playback.effect.SetActive(false);
            Destroy(playback.effect);
            if (PresentationDiagnosticsEnabled(playback.runner))
                playback.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, playback.instance, playback.cue.id,
                    "角色特效实例已结束：「" + playback.cue.name + "」；实例已停用并安排销毁。");
        }

        void ClearCueEffects(CombatActionInstance instance = null)
        {
            foreach (var playback in new List<CueEffectPlayback>(cueEffects.Values))
                if (instance == null || playback.instance == instance) EndCueEffect(playback.instance, playback.cue);
        }
        void StopCueAudio()
        {
            for (int index = cueSounds.Count - 1; index >= 0; index--)
            {
                var playback = cueSounds[index];
                cueSounds.RemoveAt(index);
                var source = playback.source;
                if (!source) continue;
                source.Stop();
                Destroy(source.gameObject);
                if (PresentationDiagnosticsEnabled(playback.runner))
                    playback.runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, playback.instance, playback.cue.id,
                        "角色音效已停止：「" + playback.cue.name + "」；角色清理，音源已安排销毁。");
            }
        }

        static bool PresentationDiagnosticsEnabled(CombatActionRunner runner)
            => runner != null && (runner.EnabledDiagnosticCategories & CombatRuntimeDiagnosticCategory.Feedback) != 0;

        static string EffectAttachmentDiagnosticText(CombatEffectCue cue)
        {
            switch (cue.attachment)
            {
                case CombatEffectAttachment.Bone: return "人形骨骼挂点";
                case CombatEffectAttachment.TransformPath: return "模型节点 " + cue.transformPath;
                default: return "角色根节点";
            }
        }
    }
}
