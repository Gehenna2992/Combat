using UnityEngine;

namespace RhythmPrototype
{
    public sealed partial class RhythmPractice
    {
        enum Sound { Confirm, Miss, Swing, Impact }

        readonly AudioClip[] swingSounds = new AudioClip[5];
        readonly AudioClip[] impactSounds = new AudioClip[5];
        AudioSource audioSource;
        AudioClip confirmedSound, missedSound;

        void BuildFeedback()
        {
            audioSource = gameObject.AddComponent<AudioSource>();
            audioSource.playOnAwake = false;
            audioSource.spatialBlend = 0f;

            confirmedSound = MakeSound(Sound.Confirm, .072f);
            missedSound = MakeSound(Sound.Miss, .17f);
            for (int i = 0; i < swingSounds.Length; i++)
            {
                swingSounds[i] = MakeSound(Sound.Swing, .14f + i * .043f, i);
                impactSounds[i] = MakeSound(Sound.Impact, .13f + i * .053f, i);
            }
        }

        AudioClip MakeSound(Sound sound, float length, int tier = 0)
        {
            const int sampleRate = 44100;
            float highPassHistory = 0;
            var samples = new float[Mathf.CeilToInt(sampleRate * length)];
            var noiseSource = new System.Random((int)sound * 10 + tier);
            for (int i = 0; i < samples.Length; i++)
            {
                float t = (float)i / sampleRate;
                float noise = (float)noiseSource.NextDouble() * 2f - 1f;
                highPassHistory = Mathf.Lerp(highPassHistory, noise, .08f);
                float brightNoise = noise - highPassHistory;
                float wave;
                switch (sound)
                {
                    case Sound.Confirm:
                        float knock = Mathf.Max(0, t - .020f);
                        wave = (Tone(1820f, t) * .44f + brightNoise * .28f) * Mathf.Exp(-t * 174f);
                        if (t > .020f)
                            wave += (Tone(1330f, knock) * .47f + Tone(2410f, knock) * .19f)
                                * Mathf.Exp(-knock * 142f);
                        break;
                    case Sound.Miss:
                        wave = (Tone(192f - 460f * t, t) * .58f + Tone(288f - 580f * t, t) * .19f)
                            * Mathf.Exp(-t * 25f) + brightNoise * .17f * Mathf.Exp(-t * 100f);
                        break;
                    case Sound.Swing:
                        float arc = Mathf.Sin(Mathf.PI * t / length) * Mathf.Exp(-t * 9f);
                        wave = (brightNoise * (.18f + .026f * tier)
                            + highPassHistory * (.36f + .04f * tier)
                            + Tone(137f - 170f * t, t) * .036f * tier) * arc;
                        break;
                    default:
                        float thump = Tone(125f - 13f * tier - 102f * t, t) * Mathf.Exp(-t * (21f - 2f * tier));
                        float metal = Tone(590f + 73f * tier, t) + Tone(1110f + 110f * tier, t) * .31f;
                        wave = thump * (.19f + tier * .048f)
                            + metal * (.075f + tier * .021f) * Mathf.Exp(-t * (37f - 4f * tier))
                            + brightNoise * (.18f + tier * .027f) * Mathf.Exp(-t * 58f);
                        break;
                }
                samples[i] = wave * Mathf.Clamp01(t / .0015f) * Mathf.Clamp01((length - t) / .016f);
            }

            var clip = Own(AudioClip.Create($"{sound} {tier}", samples.Length, 1, sampleRate, false));
            clip.SetData(samples, 0);
            return clip;
        }

        static float Tone(float frequency, float time) => Mathf.Sin(frequency * time * 2f * Mathf.PI);
    }
}
