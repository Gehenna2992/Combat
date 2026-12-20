using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public enum CombatEffectEditMode { None, Position, Rotation }

    public sealed partial class CombatPreview
    {
        sealed class PreviewEffect
        {
            public GameObject visual, actor;
            public CombatEffectCue cue;
            public CombatImpactPlacement impact;
            public CombatActionInstance instance;
            public ParticleSystem[] particles;
            public CombatBladeSweep[] bladeSweeps;
            public PreviewTrail[] trails;
            public float lifetime, elapsed, visualTime;
            public bool manual;
            public Matrix4x4 anchorMatrix;
            public Quaternion anchorRotation;
        }
        sealed class PreviewTrail
        {
            public TrailRenderer renderer;
            public float lifetime, minimumDistance;
            public bool emitting;
            public readonly List<Vector3> positions = new List<Vector3>();
            public readonly List<float> times = new List<float>();
        }
        sealed class PresentationBinding
        {
            public CombatActionRunner runner;
            public GameObject actor;
            public Action<CombatActionInstance, CombatAudioCue> audio;
            public Action<CombatActionInstance, CombatEffectCue, float> started;
            public Action<CombatActionInstance, CombatEffectCue> ended;
            public Action<CombatActionInstance, string> actionEnded;
        }
        readonly List<PreviewEffect> presentationEffects = new List<PreviewEffect>();
        readonly List<PresentationBinding> presentationBindings = new List<PresentationBinding>();
        readonly Queue<Action> presentationPending = new Queue<Action>();
        readonly HashSet<string> presentationWarnings = new HashSet<string>();
        CombatSandbox presentationWorld;
        Transform[] playerImpactBones, targetImpactBones;
        CombatPreviewAudio presentationAudio;
        HitFeedbackSnapshot shake;
        float shakeElapsed;
        bool manualShake;
        Transform auditionVictim;
        Vector3 auditionDisplacement;
        float auditionDuration;
        double auditionElapsed;
        Vector3 AuditionOffset => auditionDisplacement *
            (auditionDuration > 0 ? Mathf.Clamp01((float)(auditionElapsed / auditionDuration)) : 1);
        bool soundEnabled = true;
        CombatEffectCue editedEffect;
        object effectEditIdentity;
        Action<Vector3, Vector3> effectChanged;
        CombatEffectEditMode effectEditMode;
        public int PresentationEffectCount => presentationEffects.Count;
        public int PresentationVoiceCount => presentationAudio?.VoiceCount ?? 0;
        public event Action<string> PresentationWarning;
        public bool SoundEnabled
        {
            get => soundEnabled;
            set { soundEnabled = value; if (!value) presentationAudio?.Stop(); }
        }
        public Vector3 CameraShakeOffset => shake?.EvaluateCameraShake(shakeElapsed) ?? Vector3.zero;
        void WarnPresentation(string reason)
        { if (!string.IsNullOrEmpty(reason) && presentationWarnings.Add(reason)) PresentationWarning?.Invoke(reason); }
        void InitializePresentation()
        { presentationAudio = new CombatPreviewAudio(renderer.AddSingleGO); }
        void ClearPresentation()
        {
            ClearAuditionKnockback();
            foreach (var item in presentationBindings)
            {
                item.runner.AudioCue -= item.audio; item.runner.EffectCueStarted -= item.started;
                item.runner.EffectCueEnded -= item.ended; item.runner.Ended -= item.actionEnded;
            }
            presentationBindings.Clear();
            if (presentationWorld != null) presentationWorld.ResolvedContact -= OnPresentationContact;
            presentationWorld = null; presentationPending.Clear();
            playerImpactBones = targetImpactBones = null;
            foreach (var effect in presentationEffects) if (effect.visual) UnityEngine.Object.DestroyImmediate(effect.visual);
            presentationEffects.Clear(); presentationAudio?.Stop(); shake = null; shakeElapsed = 0;
            manualShake = false; presentationWarnings.Clear();
        }
        void BindPresentation()
        {
            presentationWorld = World;
            BindPresentationActor(World.player.runner, player);
            BindPresentationActor(World.target.runner, target);
            World.ResolvedContact += OnPresentationContact;
        }
        void BindPresentationActor(CombatActionRunner runner, GameObject actor)
        {
            var binding = new PresentationBinding { runner = runner, actor = actor };
            binding.audio = (_, cue) => presentationPending.Enqueue(() => PlayAudio(cue.clip, cue.volume));
            binding.started = (instance, cue, age) =>
            {
                float eventElapsed = instance.Elapsed;
                presentationPending.Enqueue(() => SpawnCue(actor, instance, cue,
                    age + Mathf.Max(0, instance.Elapsed - eventElapsed) * instance.Definition.playbackSpeed));
            };
            binding.ended = (instance, cue) => presentationPending.Enqueue(() => RemoveCue(actor, instance.Serial, cue.id));
            binding.actionEnded = (instance, _) => presentationPending.Enqueue(() => RemoveActionEffects(actor, instance.Serial));
            runner.AudioCue += binding.audio; runner.EffectCueStarted += binding.started;
            runner.EffectCueEnded += binding.ended; runner.Ended += binding.actionEnded;
            presentationBindings.Add(binding);
        }
        void FlushPresentation()
        { while (presentationPending.Count > 0) presentationPending.Dequeue()(); }
        void PlayAudio(AudioClip clip, float volume, bool manual = false)
        { if (soundEnabled) presentationAudio?.Play(clip, volume, manual); }
        public void AuditionAudio(AudioClip clip, float volume) => PlayAudio(clip, volume, true);
        public void StopAudio() => presentationAudio?.Stop();
        public void StopFeedbackAudition()
        {
            RemoveEffects(effect => effect.manual);
            presentationAudio?.StopManual();
            if (manualShake) { shake = null; shakeElapsed = 0; }
            manualShake = false;
            ClearAuditionKnockback();
            foreach (var effect in presentationEffects) FollowVisual(effect);
        }
        void ClearAuditionKnockback()
        {
            if (auditionVictim) auditionVictim.position -= AuditionOffset;
            auditionVictim = null;
        }
        bool TickAuditionKnockback(float delta)
        {
            if (!auditionVictim || auditionDuration <= 0 || auditionElapsed >= auditionDuration || delta <= 0) return false;
            var previousOffset = AuditionOffset;
            auditionElapsed = Math.Min(auditionDuration, auditionElapsed + delta);
            if (auditionElapsed <= 0) return false;
            auditionVictim.position += AuditionOffset - previousOffset;
            return true;
        }
        PreviewEffect SpawnCue(GameObject actor, CombatActionInstance instance, CombatEffectCue cue, float age)
        {
            if (!cue.prefab) return null;
            if (!CombatEffectPlacement.TryResolve(actor.transform, actor.GetComponentInChildren<Animator>(), cue,
                    out var position, out var rotation, out var anchor, out var reason))
            { WarnPresentation(cue.name + "：" + reason); return null; }
            var effect = SpawnVisual(cue.prefab, position, rotation, cue.end - cue.start);
            effect.actor = actor; effect.instance = instance; effect.cue = cue;
            effect.anchorMatrix = anchor.localToWorldMatrix; effect.anchorRotation = anchor.rotation;
            effect.elapsed = instance?.Elapsed ?? 0;
            SimulateVisual(effect, age);
            return effect;
        }
        PreviewEffect SpawnVisual(GameObject prefab, Vector3 position, Quaternion rotation, float cueDuration = 0, float? impactAngle = null)
        {
            // An inactive parent suppresses Awake/OnEnable before gameplay components are removed.
            var staging = new GameObject("特效预览暂存") { hideFlags = HideFlags.HideAndDontSave };
            staging.SetActive(false); renderer.AddSingleGO(staging);
            var go = UnityEngine.Object.Instantiate(prefab, staging.transform, false);
            go.SetActive(false);
            go.name = "工作台特效 · " + prefab.name;
            CombatImpactSlash.Apply(go, impactAngle);
            // Visual preview never executes prefab gameplay scripts or plays embedded audio sources.
            foreach (var script in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (!(script is CombatBladeSweep)) UnityEngine.Object.DestroyImmediate(script);
            foreach (var audio in go.GetComponentsInChildren<AudioSource>(true)) UnityEngine.Object.DestroyImmediate(audio);
            foreach (var listener in go.GetComponentsInChildren<AudioListener>(true)) UnityEngine.Object.DestroyImmediate(listener);
            foreach (var body in go.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(body);
            foreach (var collider in go.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(collider);
            foreach (var animator in go.GetComponentsInChildren<Animator>(true)) animator.enabled = false;
            foreach (var camera in go.GetComponentsInChildren<Camera>(true)) camera.enabled = false;
            foreach (var component in go.GetComponentsInChildren<Behaviour>(true))
                if (component.GetType().FullName == "UnityEngine.VFX.VisualEffect")
                { component.enabled = false; WarnPresentation("此特效包含 VFX Graph：工作台尚不支持其拖帧还原，请使用粒子系统预览。"); }
            foreach (var light in go.GetComponentsInChildren<Light>(true)) ConfigureLight(light, light.intensity);
            foreach (var item in go.GetComponentsInChildren<Transform>(true)) item.gameObject.hideFlags = HideFlags.HideAndDontSave;
            go.transform.SetParent(null, false); go.transform.SetPositionAndRotation(position, rotation);
            renderer.AddSingleGO(go); UnityEngine.Object.DestroyImmediate(staging);
            var all = go.GetComponentsInChildren<ParticleSystem>(true);
            foreach (var ps in all)
            { ps.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear); ps.useAutoRandomSeed = false; ps.randomSeed = 173;
                var main = ps.main; main.playOnAwake = false; main.stopAction = ParticleSystemStopAction.None; }
            var roots = all.Where(ps => !all.Any(other => other != ps && ps.transform.IsChildOf(other.transform))).ToArray();
            var effect = new PreviewEffect { visual = go, particles = roots,
                bladeSweeps = go.GetComponentsInChildren<CombatBladeSweep>(true),
                trails = go.GetComponentsInChildren<TrailRenderer>(true).Select(trail =>
                {
                    var item = new PreviewTrail { renderer = trail, lifetime = trail.time,
                        emitting = trail.emitting, minimumDistance = trail.minVertexDistance };
                    trail.autodestruct = false;
                    trail.Clear();
                    return item;
                }).ToArray() };
            go.SetActive(true);
            foreach (var sweep in effect.bladeSweeps) if (sweep) sweep.BeginCue(cueDuration);
            foreach (var ps in roots)
            { ps.Play(true); ps.Simulate(0, true, true, true); ps.Pause(true); }
            UpdateTrails(effect);
            presentationEffects.Add(effect);
            return effect;
        }
        static void SimulateVisual(PreviewEffect effect, float delta)
        {
            if (!effect.visual) return;
            foreach (var sweep in effect.bladeSweeps) if (sweep) sweep.Sample(delta);
            if (delta <= 0) return;
            foreach (var ps in effect.particles) if (ps) { ps.Simulate(delta, true, false, true); ps.Pause(true); }
            effect.visualTime += delta;
            UpdateTrails(effect);
        }
        static void UpdateTrails(PreviewEffect effect)
        {
            foreach (var item in effect.trails)
            {
                var trail = item.renderer;
                if (!trail) continue;
                float cutoff = effect.visualTime - Mathf.Max(0, item.lifetime);
                while (item.times.Count > 0 && item.times[0] < cutoff)
                { item.times.RemoveAt(0); item.positions.RemoveAt(0); }
                if (item.emitting && trail.gameObject.activeInHierarchy && item.lifetime > 0)
                {
                    var position = trail.transform.position;
                    int count = item.positions.Count;
                    if (count == 0 || Vector3.Distance(item.positions[count - 1], position) >= Mathf.Max(.00001f, item.minimumDistance))
                    { item.positions.Add(position); item.times.Add(effect.visualTime); }
                    else if (Vector3.SqrMagnitude(item.positions[count - 1] - position) < .0000000001f)
                    {
                        // Keep the end alive while stationary without accumulating coincident vertices.
                        item.times[count - 1] = effect.visualTime;
                    }
                }
            }
        }
        void PreparePresentationTrails()
        {
            foreach (var effect in presentationEffects)
                foreach (var item in effect.trails)
                {
                    var trail = item.renderer;
                    if (!trail) continue;
                    // Unity needs emission enabled to draw editor trails. Restore the sampled
                    // history before rendering so paused previews still follow animation time.
                    trail.emitting = item.emitting && item.positions.Count >= 2;
                    trail.Clear();
                    if (trail.emitting) trail.AddPositions(item.positions.ToArray());
                }
        }
        static void FollowVisual(PreviewEffect effect)
        {
            if (!effect.visual) return;
            if (effect.impact.anchor) { effect.visual.transform.position = effect.impact.Position; return; }
            if (!effect.actor || effect.cue?.follow != true) return;
            if (CombatEffectPlacement.TryResolve(effect.actor.transform, effect.actor.GetComponentInChildren<Animator>(),
                effect.cue, out var position, out var rotation, out _)) effect.visual.transform.SetPositionAndRotation(position, rotation);
        }
        void OffsetPresentation(Vector3 delta)
        {
            foreach (var effect in presentationEffects)
            {
                if (!effect.visual) continue;
                effect.visual.transform.position += delta;
                effect.anchorMatrix = Matrix4x4.Translate(delta) * effect.anchorMatrix;
                foreach (var sweep in effect.bladeSweeps) if (sweep) sweep.OffsetHistory(delta);
                foreach (var particleSystem in effect.visual.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if (particleSystem.main.simulationSpace != ParticleSystemSimulationSpace.World ||
                        particleSystem.particleCount == 0) continue;
                    var particles = new ParticleSystem.Particle[particleSystem.particleCount];
                    int count = particleSystem.GetParticles(particles);
                    for (int i = 0; i < count; i++) particles[i].position += delta;
                    particleSystem.SetParticles(particles, count);
                }
                foreach (var trail in effect.trails)
                {
                    if (!trail.renderer || trail.positions.Count == 0) continue;
                    for (int i = 0; i < trail.positions.Count; i++) trail.positions[i] += delta;
                }
            }
        }
        void RemoveCue(GameObject actor, long serial, string id) => RemoveEffects(effect => effect.actor == actor && effect.instance?.Serial == serial && effect.cue?.id == id);
        void RemoveActionEffects(GameObject actor, long serial) => RemoveEffects(effect => effect.actor == actor && effect.instance?.Serial == serial);
        void RemoveEffects(Predicate<PreviewEffect> predicate)
        {
            for (int i = presentationEffects.Count - 1; i >= 0; i--) if (predicate(presentationEffects[i]))
            { if (presentationEffects[i].visual) UnityEngine.Object.DestroyImmediate(presentationEffects[i].visual); presentationEffects.RemoveAt(i); }
        }
        void TickPresentation(float delta)
        {
            foreach (var effect in presentationEffects)
            {
                FollowVisual(effect);
                float elapsed = effect.instance?.Elapsed ?? effect.elapsed + delta;
                float step = Mathf.Max(0, elapsed - effect.elapsed); effect.elapsed = elapsed;
                SimulateVisual(effect, step * (effect.instance?.Definition.playbackSpeed ?? 1));
                if (effect.cue == null) effect.lifetime -= delta;
            }
            RemoveEffects(effect => !effect.visual || effect.cue == null && effect.lifetime <= 0);
            if (shake != null) shakeElapsed += delta;
            FlushPresentation(); presentationAudio?.Tick();
        }
        void OnPresentationContact(CombatSandbox.Actor source, CombatSandbox.Actor victim, CombatHitResult result)
        {
            if (result.feedback == null) return;
            var actor = victim == World.player ? player : target;
            var placement = ResolveImpact(result.feedback, result.point + actorOffset, result.normal, actor);
            presentationPending.Enqueue(() => PlayFeedback(result.feedback, placement,
                false, CombatHitResolver.IsConfirmedHit(result.outcome), result.impactAngle));
        }
        CombatImpactPlacement ResolveImpact(HitFeedbackSnapshot profile, Vector3 point, Vector3 normal, GameObject victim)
        {
            ref var bones = ref (victim == player ? ref playerImpactBones : ref targetImpactBones);
            if (victim && profile.impactAttachment == CombatImpactAttachment.NearestBone)
                bones ??= CombatImpactPlacement.CollectBones(victim.transform, victim.GetComponentInChildren<Animator>());
            return new CombatImpactPlacement(profile, point, normal, victim ? victim.transform : null, bones);
        }
        public void PlayFeedback(HitFeedbackSnapshot profile, Vector3 point, Vector3 normal, bool manual = false, bool blood = true, float? impactAngle = null)
        {
            if (profile == null || renderer == null) return;
            if (manual) StopFeedbackAudition();
            var placement = ResolveImpact(profile, point, normal, enemyDefinition ? player : target);
            PlayFeedback(profile, placement, manual, blood, impactAngle);
        }
        void PlayFeedback(HitFeedbackSnapshot profile, CombatImpactPlacement placement, bool manual, bool blood, float? impactAngle)
        {
            shake = profile; shakeElapsed = 0; manualShake = manual;
            Spawn(profile.impactPrefab, impactAngle);
            if (blood) Spawn(profile.bloodPrefab, null);
            PlayAudio(profile.sound, profile.volume, manual);

            void Spawn(GameObject prefab, float? angle)
            {
                if (!prefab) return;
                var effect = SpawnVisual(prefab, placement.Position, placement.rotation, impactAngle: angle);
                effect.impact = placement;
                effect.lifetime = profile.effectLifetime; effect.manual = manual;
            }
        }
        public void AuditionFeedback(HitFeedbackSnapshot feedback, HitOutcome outcome = HitOutcome.Hit)
        {
            if (feedback == null || renderer == null) return;
            StopFeedbackAudition();
            var victim = enemyDefinition ? player : target;
            var source = (enemyDefinition ? target : player).transform;
            var towardVictim = victim.transform.position - source.position;
            var normal = towardVictim.sqrMagnitude < .00001f ? -source.forward : -towardVictim;
            normal.Normalize();
            bool confirmedHit = CombatHitResolver.IsConfirmedHit(outcome);
            var point = victim.transform.position + Vector3.up + normal * .35f;
            PlayFeedback(feedback, ResolveImpact(feedback, point, normal, victim), true, confirmedHit, AuditionImpactAngle());

            if (!confirmedHit || feedback.knockbackDistance <= 0 || !CombatValidation.Finite(feedback.knockbackDistance) ||
                !CombatValidation.Finite(feedback.knockbackDuration)) return;
            var direction = CombatHitResolver.KnockbackDirection(towardVictim, source.forward);
            direction.y = 0;
            if (direction.sqrMagnitude <= .000001f) return;

            if (Simulating) Pause();
            PauseTransition();
            auditionVictim = victim.transform;
            auditionDisplacement = direction.normalized * feedback.knockbackDistance;
            auditionDuration = Mathf.Max(0, feedback.knockbackDuration);
            auditionElapsed = CombatValidation.Finite(feedback.victimHitstop) ? -Mathf.Max(0, feedback.victimHitstop) : 0;
            // Keep the displayed endpoint until the audition is cleared.
            if (auditionDuration == 0)
            {
                auditionVictim.position += AuditionOffset;
                foreach (var effect in presentationEffects) FollowVisual(effect);
            }
        }
        public bool TickIdlePresentation(float delta)
        {
            bool pending = presentationPending.Count > 0;
            FlushPresentation();
            delta = CombatValidation.Finite(delta) ? Mathf.Max(0, delta) : 0;
            bool moved = TickAuditionKnockback(delta);
            foreach (var effect in presentationEffects) FollowVisual(effect);
            presentationAudio?.Tick();
            bool active = presentationEffects.Any(effect => effect.manual) ||
                manualShake && shake != null && shakeElapsed < shake.shakeDuration;
            if (!active) return pending || moved;
            foreach (var effect in presentationEffects) if (effect.manual)
            { effect.lifetime -= delta; SimulateVisual(effect, delta); }
            RemoveEffects(effect => effect.manual && (!effect.visual || effect.lifetime <= 0));
            if (manualShake) shakeElapsed += delta;
            return true;
        }
        void SeekPresentation(CombatAction action, float time, GameObject actor, CombatAnimationDriver animation, CombatEffectCue selectedEffect = null)
        {
            if (action == null || !CombatValidation.Finite(time) || !CombatValidation.Finite(action.duration) || time < 0) return;
            var cues = (action.effectCues ?? new List<CombatEffectCue>())
                .Select(cue => selectedEffect != null && selectedEffect.id == cue?.id ? selectedEffect : cue)
                .Where(cue => cue != null && cue.prefab &&
                CombatValidation.Finite(cue.start) && CombatValidation.Finite(cue.end) && cue.start >= 0 &&
                time >= cue.start && time < cue.end).OrderBy(cue => cue.start).ToList();
            if (cues.Count == 0) return;
            float earliest = cues[0].start, current = earliest;
            float speed = CombatValidation.Finite(action.playbackSpeed) && action.playbackSpeed > 0 ? action.playbackSpeed : 1;
            float step = Mathf.Max(.0001f, speed / 60f, (time - earliest) / 600f);
            int index = 0;
            void Sample(float t)
            {
                var motion = EnemyPreviewMotion(CombatMotion.Sample(action, t));
                actor.transform.SetPositionAndRotation(motion.position + actorOffset, motion.rotation); animation.Seek(action, t);
            }
            Sample(current);
            int samples = 0;
            while (true)
            {
                while (index < cues.Count && cues[index].start <= current + .000001f) SpawnCue(actor, null, cues[index++], 0);
                if (current >= time) break;
                float next = Mathf.Min(time, current + step);
                if (index < cues.Count) next = Mathf.Min(next, cues[index].start);
                if (next <= current || ++samples > 1200) next = time;
                Sample(next);
                foreach (var effect in presentationEffects) if (effect.cue != null)
                { FollowVisual(effect); SimulateVisual(effect, next - current); }
                current = next;
            }
            Sample(time);
        }
        public void SetEffectEdit(CombatEffectCue cue, Action<Vector3, Vector3> changed,
            CombatEffectEditMode mode = CombatEffectEditMode.Position, object editIdentity = null)
        {
            editIdentity ??= cue;
            if (effectEditIdentity != editIdentity || effectEditMode != mode || changed == null) CancelEffectHandle();
            editedEffect = cue; effectEditIdentity = editIdentity; effectChanged = changed; effectEditMode = mode;
        }
        public bool TryGetEffectAnchor(CombatEffectCue cue, out Transform anchor, out string reason)
        {
            var actor = enemyDefinition ? target : player;
            return CombatEffectPlacement.TryResolveAnchor(actor ? actor.transform : null,
                actor ? actor.GetComponentInChildren<Animator>() : null, cue, out anchor, out reason);
        }
        public string[] EffectTransformPaths()
        {
            var actor = enemyDefinition ? target : player;
            if (!actor) return Array.Empty<string>();
            var animator = actor.GetComponentInChildren<Animator>(); var root = animator ? animator.transform : actor.transform;
            return root.GetComponentsInChildren<Transform>(true).Where(item => item != root)
                .Select(item => AnimationUtility.CalculateTransformPath(item, root)).ToArray();
        }
    }
}
