using System;
using CombatEditor;
using UnityEngine;
using HudFeedback = RhythmPrototype.RhythmStackHud.Feedback;

namespace RhythmPrototype
{
    /// <summary>直接 Play（Game View）时绘制“层数”节奏条；工作台视口版本见 RhythmSimulationHud。</summary>
    [AddComponentMenu("")]
    public sealed class RhythmDirectPlayHud : MonoBehaviour
    {
        const string RhythmBuffId = "4cb653487d324fc0afea0ad217364bd6";
        const int BuffStacksPerSlot = 2;
        const int MaxBuffStacks = RhythmStackHud.SlotCount * BuffStacksPerSlot;

        [SerializeField] Texture2D hudArt;
        [SerializeField] Shader hudParticleShader;

        RhythmStackHud hud;
        CombatEffectSystem observedEffects;
        int buffStacks;

        void OnGUI()
        {
            var host = CombatSimulationHost.Active;
            if (!host || !host.directPlay || Event.current.type != EventType.Repaint) return;

            var player = host.Player;
            var effects = player ? player.Effects : null;
            if (effects == null)
            {
                Release();
                return;
            }

            int stacks = (int)Math.Min(effects.GetEffectStacks(RhythmBuffId), (long)MaxBuffStacks);
            double now = Time.unscaledTimeAsDouble;
            if (observedEffects != effects)
            {
                Release();
                hud = new RhythmStackHud(hudArt, hudParticleShader, host.ViewCamera);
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
            var view = new Rect(0, 0, Screen.width, Screen.height);
            hud.UpdateParticles(view, now);
            hud.Draw(view, now);
        }

        void OnDisable() => Release();

        void Release()
        {
            hud?.Dispose();
            hud = null;
            observedEffects = null;
            buffStacks = 0;
        }
    }
}
