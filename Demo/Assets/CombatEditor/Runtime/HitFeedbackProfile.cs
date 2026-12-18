using UnityEngine;

namespace CombatEditor
{
    public enum CombatImpactAttachment { World = 0, VictimRoot = 1, NearestBone = 2 }

    [CreateAssetMenu(menuName = "战斗编辑器/镜头与反馈/打击反馈", fileName = "新打击反馈")]
    public sealed class HitFeedbackProfile : ScriptableObject
    {
        public string displayName = "剑击反馈";
        public string aliases = "hit feedback hitstop blood shake";
        public float attackerHitstop = .06f;
        public float victimHitstop = .09f;
        public float shakeDuration = .15f;
        public float shakeAmplitude = .08f;
        public float shakeFrequency = 24;
        public AnimationCurve shakeEnvelope = AnimationCurve.EaseInOut(0, 1, 1, 0);
        public GameObject impactPrefab;
        public GameObject bloodPrefab;
        public CombatImpactAttachment impactAttachment;
        public Vector3 impactOffset;
        public bool alignToNormal = true;
        public float effectLifetime = 2;
        public AudioClip sound;
        [Range(0, 1)] public float volume = .7f;
    }

    // Capture authoring values once, so editing a profile cannot alter a running attack.
    public sealed class HitFeedbackSnapshot
    {
        public readonly float attackerHitstop, victimHitstop, shakeDuration, shakeAmplitude, shakeFrequency;
        public readonly GameObject impactPrefab, bloodPrefab;
        public readonly CombatImpactAttachment impactAttachment;
        public readonly Vector3 impactOffset;
        public readonly bool alignToNormal;
        public readonly float effectLifetime, volume;
        public AudioClip sound { get; private set; }
        readonly AnimationCurve envelope;
        public HitFeedbackSnapshot(HitFeedbackProfile profile, AudioClip soundOverride = null)
        {
            attackerHitstop = profile.attackerHitstop; victimHitstop = profile.victimHitstop;
            shakeDuration = profile.shakeDuration; shakeAmplitude = profile.shakeAmplitude; shakeFrequency = profile.shakeFrequency;
            impactPrefab = profile.impactPrefab; bloodPrefab = profile.bloodPrefab; impactOffset = profile.impactOffset;
            impactAttachment = profile.impactAttachment;
            alignToNormal = profile.alignToNormal; effectLifetime = profile.effectLifetime; volume = profile.volume;
            sound = soundOverride ? soundOverride : profile.sound;
            envelope = new AnimationCurve(profile.shakeEnvelope.keys)
            { preWrapMode = profile.shakeEnvelope.preWrapMode, postWrapMode = profile.shakeEnvelope.postWrapMode };
        }
        public float EvaluateEnvelope(float time) => envelope.Evaluate(time);

        internal HitFeedbackSnapshot WithSound(AudioClip clip)
        {
            if (sound == clip) return this;
            var result = (HitFeedbackSnapshot)MemberwiseClone();
            result.sound = clip;
            return result;
        }
    }
}
