using System;
using CombatEditor;
using CombatEditor.Authoring;
using UnityEditor;
using UnityEngine;
using HudFeedback = RhythmPrototype.RhythmStackHud.Feedback;

namespace RhythmPrototype
{
    [InitializeOnLoad]
    static class RhythmSimulationHud
    {
        const string RhythmBuffId = "4cb653487d324fc0afea0ad217364bd6";
        const int BuffStacksPerSlot = 2;
        const int MaxBuffStacks = RhythmStackHud.SlotCount * BuffStacksPerSlot;

        static CombatEffectSystem observedEffects;
        static RhythmStackHud hud;
        static int buffStacks;

        static RhythmSimulationHud()
        {
            CombatSimulationWindow.PreparingViewport += Prepare;
            CombatSimulationWindow.DrawingViewportOverlay += Draw;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingPlayMode)
                    Release();
            };
            AssemblyReloadEvents.beforeAssemblyReload += Release;
        }

        static void Prepare(CombatSimulationHost host, Rect picture)
        {
            var player = host.Player;
            var library = player ? player.actionSet?.abilityLibrary : null;
            var effects = player ? player.Effects : null;
            if (effects == null || !library || library.FindEffect(RhythmBuffId) == null)
            {
                Release();
                return;
            }

            int stacks = (int)Math.Min(effects.GetEffectStacks(RhythmBuffId), MaxBuffStacks);
            double now = Time.unscaledTimeAsDouble;
            if (observedEffects != effects)
            {
                Release();
                var art = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/RhythmPrototype/RhythmHudArt.png");
                var particleShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/RhythmPrototype/RhythmHudParticles.shader");
                hud = new RhythmStackHud(art, particleShader, host.ViewCamera);
                observedEffects = effects;
                hud.Show(stacks / BuffStacksPerSlot, HudFeedback.None, now);
            }
            else if (stacks != buffStacks)
            {
                HudFeedback feedback = HudFeedback.Lost;
                if (stacks > buffStacks)
                    feedback = stacks % BuffStacksPerSlot == 0 ? HudFeedback.Complete : HudFeedback.Pulse;
                hud.Show(stacks / BuffStacksPerSlot, feedback, now);
            }

            buffStacks = stacks;
            hud.UpdateParticles(picture, now);
        }

        static void Draw(CombatSimulationHost host, Rect picture) => hud?.Draw(picture, Time.unscaledTimeAsDouble);

        static void Release()
        {
            hud?.Dispose();
            hud = null;
            observedEffects = null;
            buffStacks = 0;
        }
    }
}
