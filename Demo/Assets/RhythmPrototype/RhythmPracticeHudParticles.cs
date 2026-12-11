using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RhythmPrototype
{
    public sealed partial class RhythmPractice
    {
        const float OrbitSampleInterval = 1f / 320f;
        const float LockSparkTime = .11f;
        static readonly Color MistimedSpark = new(.55f, .57f, .62f, .55f);

        ParticleSystem hudOrbit, hudSparks;
        int orbitSlot;
        float orbitDuration, nextOrbitSample;
        bool pendingLockSparks;

        void BuildHudParticles()
        {
            if (!hudParticleShader)
                return;

            hudRoot = Pivot("Rhythm HUD Effects", gameCamera.transform, Vector3.zero);
            var light = Own(new Material(hudParticleShader));
            hudOrbit = CreateHudParticleSystem("Orbit · Particle System", light, 256);
            hudSparks = CreateHudParticleSystem("Sparks · Particle System", light, 96);

            var renderer = hudSparks.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Stretch;
            renderer.lengthScale = 1.4f;
            renderer.velocityScale = .08f;
        }

        ParticleSystem CreateHudParticleSystem(string label, Material material, int capacity)
        {
            var system = Pivot(label, hudRoot, Vector3.zero).gameObject.AddComponent<ParticleSystem>();
            system.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.playOnAwake = false;
            main.loop = true;
            main.useUnscaledTime = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.scalingMode = ParticleSystemScalingMode.Hierarchy;
            main.maxParticles = capacity;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;

            var emission = system.emission;
            emission.enabled = false;
            var shape = system.shape;
            shape.enabled = false;

            var fade = new Gradient();
            fade.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(.55f, .35f), new GradientAlphaKey(0f, 1f) });
            var color = system.colorOverLifetime;
            color.enabled = true;
            color.color = fade;

            var renderer = system.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.sharedMaterial = material;
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color, ParticleSystemVertexStream.UV
            });
            system.Play(false);
            return system;
        }

        void StartHudParticleFeedback(HudEvent feedback)
        {
            if (!hudOrbit)
                return;

            orbitDuration = 0f;
            nextOrbitSample = 0f;
            pendingLockSparks = feedback == HudEvent.Complete;
            switch (feedback)
            {
                case HudEvent.Pulse:
                    orbitSlot = stacks;
                    orbitDuration = .25f + orbitSlot * .027f;
                    break;
                case HudEvent.Complete:
                    orbitSlot = stacks - 1;
                    orbitDuration = .32f + orbitSlot * .045f;
                    break;
                case HudEvent.Refresh:
                    orbitSlot = MaxStacks - 1;
                    orbitDuration = .30f;
                    break;
                case HudEvent.Missed:
                case HudEvent.Spent:
                    hudOrbit.Clear(false);
                    hudSparks.Clear(false);
                    bool missed = feedback == HudEvent.Missed;
                    for (int slot = 0; slot < MaxStacks; slot++)
                    {
                        if (clearingFills[slot] > .05f)
                            BurstAroundSlot(slot, 8 + slot * 3, missed ? MistimedSpark : tierColors[4], missed);
                    }
                    break;
            }
        }

        void UpdateHudParticles(float age)
        {
            if (pendingLockSparks && age >= LockSparkTime)
            {
                pendingLockSparks = false;
                BurstAroundSlot(orbitSlot, 9 + orbitSlot * 9, HudParticleColors[orbitSlot], false);
            }

            if (orbitDuration <= 0f)
                return;

            bool aroundWholeBar = hudEvent == HudEvent.Complete && orbitSlot == MaxStacks - 1;
            // Sample the path at a fixed interval to avoid gaps when the frame rate dips.
            nextOrbitSample = Mathf.Max(nextOrbitSample, age - .09f);
            while (nextOrbitSample <= age && nextOrbitSample <= orbitDuration)
            {
                float progress = nextOrbitSample / orbitDuration;
                float angle = Mathf.PI * .92f - progress * 2f * Mathf.PI;
                EmitOrbitLight(angle, aroundWholeBar, 1f);
                if (aroundWholeBar)
                    EmitOrbitLight(angle + Mathf.PI, true, .70f);
                nextOrbitSample += OrbitSampleInterval;
            }
            if (age > orbitDuration)
                orbitDuration = 0f;
        }

        void EmitOrbitLight(float angle, bool aroundWholeBar, float strength)
        {
            float cos = Mathf.Cos(angle);
            float sin = Mathf.Sin(angle);
            float width = aroundWholeBar ? HudWidth * .5f + 21f : 63f + orbitSlot * 3f;
            float height = aroundWholeBar ? 32f : 24f + orbitSlot * 3f;
            float x = Mathf.Sign(cos) * Mathf.Pow(Mathf.Abs(cos), .76f) * width;
            float y = Mathf.Sign(sin) * Mathf.Pow(Mathf.Abs(sin), .75f) * height;
            Vector3 position = new(x + (aroundWholeBar ? 0f : SlotCenter(orbitSlot)), y + cos * 6f, -sin * 31f);
            float nearSide = .5f + sin * .5f;
            bool locking = hudEvent == HudEvent.Complete;
            Color glow = Color.Lerp(HudParticleColors[orbitSlot], Color.white, .13f + nearSide * .23f);
            glow.a = Mathf.Lerp(.27f, .52f, nearSide) * strength;
            if (locking)
                glow.a *= 1.14f;
            var emit = new ParticleSystem.EmitParams
            {
                position = position,
                velocity = new Vector3(cos * 5f, sin * 13f, -sin * 22f),
                startSize = (10f + orbitSlot * 3.5f + nearSide * 3f) * strength,
                startLifetime = .11f + orbitSlot * .025f,
                startColor = glow
            };
            hudOrbit.Emit(emit, 1);

            emit.startSize *= .38f;
            emit.startLifetime = .039f;
            emit.startColor = Color.Lerp(glow, Color.white, .53f);
            hudOrbit.Emit(emit, 1);
        }

        void BurstAroundSlot(int slot, int count, Color color, bool falling)
        {
            for (int i = 0; i < count; i++)
            {
                float angle = (i + .4f) / count * 2f * Mathf.PI;
                float x = Mathf.Cos(angle);
                float y = Mathf.Sin(angle);
                float speed = Random.Range(.70f, 1.16f);
                Color spark = Color.Lerp(color, Color.white, falling ? .08f : Random.Range(.18f, .55f));
                spark.a = falling ? .56f : .85f;
                var emit = new ParticleSystem.EmitParams
                {
                    position = new Vector3(SlotCenter(slot) + x * 50f, y * 19f, Random.Range(-13f, 13f)),
                    velocity = new Vector3(x * 45f, falling ? -85f : y * (46f + slot * 23f), -y * 61f) * speed,
                    startSize = Random.Range(4.1f, 8.5f) + slot * .9f,
                    startLifetime = Random.Range(.16f, .29f) + slot * .033f,
                    startColor = spark
                };
                hudSparks.Emit(emit, 1);
            }
        }
    }
}
