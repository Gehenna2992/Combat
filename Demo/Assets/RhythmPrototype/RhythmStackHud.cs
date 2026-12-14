using System;
using UnityEngine;

namespace RhythmPrototype
{
    public sealed partial class RhythmStackHud : IDisposable
    {
        public enum Feedback { None, Pulse, Complete, Refresh, Lost, Spent }

        public const int SlotCount = 3;
        internal static readonly Color LossColor = new(.67f, .67f, .67f);
        internal static readonly Color PowerColor = new(1f, .80f, .32f);
        const float PulseHold = .185f;
        const float PulseReturn = .18f;
        const float HudHeightFromBottom = 67f;
        const float HudWidth = 356f;
        const float SlotSpacing = 109f;
        static readonly Rect FrameUv = AtlasUv(8, 8, 712, 88);
        static readonly Rect SlotUv = AtlasUv(8, 112, 220, 60);
        static readonly Rect FillUv = AtlasUv(244, 112, 186, 36);
        static readonly Rect NeutralFillUv = AtlasUv(446, 112, 186, 36);

        readonly float[] startingFills = new float[SlotCount];
        readonly Texture2D art;
        readonly Camera camera;
        int stacks;
        double eventAt;
        public Feedback CurrentFeedback { get; private set; }

        public RhythmStackHud(Texture2D art, Shader particleShader, Camera camera)
        {
            this.art = art;
            this.camera = camera;
            if (camera && particleShader)
                BuildParticles(particleShader);
        }

        public void Show(int filledSlots, Feedback feedback, double now)
        {
            float age = GetAge(now);
            for (int slot = 0; slot < SlotCount; slot++)
                startingFills[slot] = SlotFill(slot, age);

            stacks = Mathf.Clamp(filledSlots, 0, SlotCount);
            CurrentFeedback = feedback;
            eventAt = now;
            StartParticleFeedback(feedback);
        }

        public void SetVisible(bool visible)
        {
            if (hudRoot)
                hudRoot.gameObject.SetActive(visible);
        }

        public void Dispose()
        {
            SetVisible(false);
            if (hudRoot)
                DestroyVisual(hudRoot.gameObject);
            if (particleMaterial)
                DestroyVisual(particleMaterial);
            hudRoot = null;
            particleMaterial = null;
            hudOrbit = hudSparks = null;
        }

        static void DestroyVisual(UnityEngine.Object value)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(value);
            else UnityEngine.Object.DestroyImmediate(value);
        }

        public float GetAge(double now) => Mathf.Max(0f, (float)(now - eventAt));
        public static float ScaleFor(Rect view) => Mathf.Clamp(Mathf.Min(view.width / 780f, view.height / 530f), .34f, 1.55f);
        static float SlotCenter(int slot) => SlotSpacing * (slot - (SlotCount - 1) * .5f);

        bool IsLosingSlot(int slot) =>
            slot >= stacks && (CurrentFeedback == Feedback.Lost || CurrentFeedback == Feedback.Spent);

        float SlotFill(int slot, float age)
        {
            if (IsLosingSlot(slot))
            {
                float delay = (SlotCount - 1 - slot) * .022f;
                return startingFills[slot] * (1f - Ease(age, delay + .035f, .24f));
            }

            if (CurrentFeedback == Feedback.Pulse && slot == stacks)
                return Ease(age, 0f, .13f) * (1f - Ease(age, PulseHold, PulseReturn));
            if (CurrentFeedback == Feedback.Complete && slot == stacks - 1)
                return Mathf.Lerp(startingFills[slot], 1f, Ease(age, 0f, .12f));
            return slot < stacks ? 1f : 0f;
        }

        Vector2 Center(Rect view, float scale, float age)
        {
            float shake = CurrentFeedback == Feedback.Lost
                ? Mathf.Sin(age * 62f) * (1f - Ease(age, 0, .18f)) * 4f : 0f;
            return new Vector2(view.center.x + shake * scale, view.yMax - HudHeightFromBottom * scale);
        }

        public void UpdateParticles(Rect view, double now)
        {
            if (!hudRoot || !camera || view.width <= 0 || view.height <= 0)
                return;

            float scale = ScaleFor(view);
            float age = GetAge(now);
            Vector2 center = Center(view, scale, age);
            float depth = camera.nearClipPlane + .48f;
            var projection = new Vector3((center.x - view.x) / view.width, (view.yMax - center.y) / view.height, depth);
            Vector3 anchor = camera.ViewportToWorldPoint(projection);
            Vector3 upOnePoint = camera.ViewportToWorldPoint(projection + Vector3.up * (scale / view.height));
            hudRoot.localPosition = camera.transform.InverseTransformPoint(anchor);
            hudRoot.localScale = Vector3.one * Vector3.Distance(anchor, upOnePoint);
            EmitParticles(age);
        }

        public void Draw(Rect view, double now)
        {
            if (!art || view.width <= 0 || view.height <= 0)
                return;

            Color previousColor = GUI.color;
            float scale = ScaleFor(view);
            float age = GetAge(now);
            Vector2 center = Center(view, scale, age);
            GUI.color = Color.white;
            Rect frame = CenteredRect(center.x + 2f * scale, center.y + 2f * scale, HudWidth, 44f, scale);
            GUI.DrawTextureWithTexCoords(frame, art, FrameUv);
            for (int slot = 0; slot < SlotCount; slot++)
            {
                float x = center.x + SlotCenter(slot) * scale;
                GUI.color = Color.white;
                GUI.DrawTextureWithTexCoords(CenteredRect(x, center.y, 110f, 30f, scale), art, SlotUv);

                float fill = SlotFill(slot, age);
                if (fill <= .001f)
                    continue;

                bool losing = IsLosingSlot(slot);
                Rect filledSlot = CenteredRect(x + .5f * scale, center.y, 93f, 18f, scale);
                Rect uv = losing ? NeutralFillUv : FillUv;
                filledSlot.width *= fill;
                uv.width *= fill;
                GUI.color = losing ? (CurrentFeedback == Feedback.Spent ? PowerColor : LossColor) : Color.white;
                GUI.DrawTextureWithTexCoords(filledSlot, art, uv);
            }
            GUI.color = previousColor;
        }

        static Rect CenteredRect(float x, float y, float width, float height, float scale)
        {
            width *= scale;
            height *= scale;
            return new Rect(x - width * .5f, y - height * .5f, width, height);
        }

        static Rect AtlasUv(float x, float y, float width, float height) =>
            new(x / 1024f, 1f - (y + height) / 256f, width / 1024f, height / 256f);

        static float Ease(float age, float start, float duration) => Mathf.SmoothStep(0f, 1f, (age - start) / duration);
    }
}
