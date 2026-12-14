using CombatEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using HudEvent = RhythmPrototype.RhythmStackHud.Feedback;

namespace RhythmPrototype
{
    public sealed partial class RhythmPractice : MonoBehaviour
    {
        const int MaxStacks = RhythmStackHud.SlotCount;
        const float HeavyHold = .36f;
        const float Reach = 2.37f;

        [SerializeField] Camera gameCamera;
        [SerializeField] Light keyLight;
        [SerializeField] Renderer sampleFloor;
        [SerializeField] Shader effectShader;
        [SerializeField] Texture2D hudArt;
        [SerializeField] Shader hudParticleShader;
        [SerializeField] AudioClip rhythmTapSound;
        [SerializeField] AudioClip rhythmLockSound;
        [SerializeField, Min(.3f)] float beatInterval = .60f;
        [SerializeField, Range(.04f, .18f)] float beatTolerance = .11f;

        readonly Color[] tierColors =
        {
            new(.77f, .86f, .93f), new(.33f, .91f, .93f),
            new(.99f, .72f, .31f), new(1f, .42f, .16f), RhythmStackHud.PowerColor
        };
        readonly HitFeedbackSnapshot[] shakeProfiles = new HitFeedbackSnapshot[5];
        CombatCameraShake cameraShake;
        double? lastBeat, heldAttack;
        int stacks, swingTier, swingDirection = -1;
        bool nextAttackCompletesStack, impactPending;
        float swingAge = 10f;

        void Awake()
        {
            BuildStage();
            BuildFeedback();
            BuildHud();
            cameraShake = gameCamera.gameObject.AddComponent<CombatCameraShake>();
            var profile = ScriptableObject.CreateInstance<HitFeedbackProfile>();
            for (int i = 0; i < shakeProfiles.Length; i++)
            {
                profile.shakeDuration = .08f + .046f * i;
                profile.shakeAmplitude = .009f + .005f * i * i;
                profile.shakeFrequency = 17f - i;
                shakeProfiles[i] = new HitFeedbackSnapshot(profile);
            }
            Destroy(profile);
        }

        void Update()
        {
            float dt = Time.unscaledDeltaTime;
            double now = Time.unscaledTimeAsDouble;
            MovePlayer(dt);
            ReadAttack(now);
            AnimateStage(dt);
        }

        void LateUpdate()
        {
            cameraShake.RestoreBasePose();
            PositionCamera(Time.unscaledDeltaTime);
            UpdateHud();
        }

        void OnEnable()
        {
            hud?.SetVisible(true);
        }

        void OnDisable()
        {
            hud?.SetVisible(false);
        }

        void OnApplicationFocus(bool focused)
        {
            if (!focused)
                heldAttack = null;
        }

        void ReadAttack(double now)
        {
            var button = Mouse.current?.leftButton;
            if (button == null)
            {
                heldAttack = null;
                return;
            }

            if (button.wasPressedThisFrame)
            {
                if (stacks == MaxStacks)
                    heldAttack = now;
                else
                    TapAttack(now);
            }

            if (!heldAttack.HasValue)
                return;

            if (button.isPressed && now - heldAttack.Value >= HeavyHold)
            {
                ClearRhythm(HudEvent.Spent);
                StartSwing(4);
            }
            else if (button.wasReleasedThisFrame && !button.isPressed)
            {
                double pressedAt = heldAttack.Value;
                heldAttack = null;
                TapAttack(pressedAt);
            }
        }

        void TapAttack(double pressedAt)
        {
            double elapsed = pressedAt - lastBeat.GetValueOrDefault();
            bool restarting = hud.CurrentFeedback == HudEvent.Lost && elapsed > beatInterval + beatTolerance;
            if (lastBeat.HasValue && !restarting && System.Math.Abs(elapsed - beatInterval) > beatTolerance)
            {
                ClearRhythm(HudEvent.Lost);
                lastBeat = pressedAt;
                audioSource.PlayOneShot(missedSound, .64f);
                StartSwing(0);
                return;
            }

            lastBeat = pressedAt;
            if (stacks == MaxStacks)
            {
                SetHudEvent(HudEvent.Refresh);
            }
            else if (nextAttackCompletesStack)
            {
                stacks++;
                nextAttackCompletesStack = false;
                SetHudEvent(HudEvent.Complete);
            }
            else
            {
                nextAttackCompletesStack = true;
                SetHudEvent(HudEvent.Pulse);
            }

            AudioClip rhythmSound = hud.CurrentFeedback == HudEvent.Complete ? rhythmLockSound : rhythmTapSound;
            if (!rhythmSound)
                audioSource.PlayOneShot(confirmedSound, .67f);
            StartSwing(stacks, rhythmSound);
        }

        void ClearRhythm(HudEvent feedback)
        {
            stacks = 0;
            SetHudEvent(feedback);
            nextAttackCompletesStack = false;
            lastBeat = null;
            heldAttack = null;
        }

        void StartSwing(int tier, AudioClip rhythmSound = null)
        {
            swingAge = 0f;
            swingTier = tier;
            swingDirection = -swingDirection;
            impactPending = true;
            bladeArc.enabled = false;
            if (rhythmSound)
                audioSource.PlayOneShot(rhythmSound, .68f + tier * .04f);
            else
                audioSource.PlayOneShot(swingSounds[tier], .68f);
        }

        void ResolveImpact()
        {
            impactPending = false;
            float reach = swingTier == 4 ? Reach + .45f : Reach;
            if ((targetBase.position - player.position).sqrMagnitude > reach * reach)
            {
                if (swingTier >= 2)
                    cameraShake.Play(shakeProfiles[swingTier - 2]);
                return;
            }

            ReactToHit();
            cameraShake.Play(shakeProfiles[swingTier]);
            audioSource.PlayOneShot(impactSounds[swingTier], .72f);
        }
    }
}
