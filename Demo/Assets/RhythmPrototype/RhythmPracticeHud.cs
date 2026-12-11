using UnityEngine;

namespace RhythmPrototype
{
    public sealed partial class RhythmPractice
    {
        enum HudEvent { None, Pulse, Complete, Refresh, Missed, Spent }

        const float PulseHold = .185f;
        const float PulseReturn = .18f;
        const float MissDuration = .55f;
        const float SpentDuration = .42f;
        const float HudHeightFromBottom = 67f;
        const float HudWidth = 356f;
        const float SlotSpacing = 109f;
        static readonly Rect FrameUv = AtlasUv(8, 8, 712, 88);
        static readonly Rect SlotUv = AtlasUv(8, 112, 220, 60);
        static readonly Rect FillUv = AtlasUv(244, 112, 186, 36);
        static readonly Rect NeutralFillUv = AtlasUv(446, 112, 186, 36);
        static readonly Color HudText = new(.84f, .91f, .94f);
        static readonly Color MissColor = new(.67f, .67f, .67f);
        static readonly Color[] HudParticleColors =
        {
            new(1f, .36f, .28f), new(1f, .54f, .37f), new(1f, .70f, .48f)
        };

        readonly float[] clearingFills = new float[MaxStacks];
        Transform hudRoot;
        Font hudFont;
        GUIStyle hudLabel;
        bool useChinese;
        double hudEventAt;
        HudEvent hudEvent;

        float HudAge => (float)(Time.unscaledTimeAsDouble - hudEventAt);
        float HudScale => Mathf.Clamp(Mathf.Min(Screen.width / 780f, Screen.height / 530f), .34f, 1.55f);
        static float SlotCenter(int slot) => SlotSpacing * (slot - (MaxStacks - 1) * .5f);

        void BuildHud()
        {
            const string windowsFont = "Microsoft YaHei UI";
            const string macFont = "PingFang SC";
            string[] hostFonts = Font.GetOSInstalledFontNames();
            string family = System.Array.Find(hostFonts, name => name == windowsFont || name == macFont);
            useChinese = family != null;
            if (useChinese)
                hudFont = Own(Font.CreateDynamicFontFromOSFont(family, 18));
            BuildHudParticles();
        }

        void SetHudEvent(HudEvent feedback)
        {
            hudEvent = feedback;
            hudEventAt = Time.unscaledTimeAsDouble;
            StartHudParticleFeedback(feedback);
        }

        void FadeHud(HudEvent feedback)
        {
            for (int i = 0; i < MaxStacks; i++)
                clearingFills[i] = SlotFill(i, HudAge);
            SetHudEvent(feedback);
        }

        float SlotFill(int slot, float age)
        {
            if (hudEvent == HudEvent.Missed || hudEvent == HudEvent.Spent)
            {
                float delay = (MaxStacks - 1 - slot) * .022f;
                return clearingFills[slot] * (1f - Ease(age, delay + .035f, .24f));
            }

            if (hudEvent == HudEvent.Pulse && slot == stacks)
                return Ease(age, 0f, .13f) * (1f - Ease(age, PulseHold, PulseReturn));
            if (hudEvent == HudEvent.Complete && slot == stacks - 1)
                return Ease(age, 0f, .12f);
            return slot < stacks ? 1f : 0f;
        }

        void UpdateHud()
        {
            if (!hudRoot)
                return;

            float scale = HudScale;
            float depth = gameCamera.nearClipPlane + .48f;
            Vector3 center = new(HudCenterX, HudHeightFromBottom * scale, depth);
            Vector3 anchor = gameCamera.ScreenToWorldPoint(center);
            Vector3 upOnePoint = gameCamera.ScreenToWorldPoint(center + Vector3.up * scale);
            hudRoot.localPosition = gameCamera.transform.InverseTransformPoint(anchor);
            hudRoot.localScale = Vector3.one * Vector3.Distance(anchor, upOnePoint);
            UpdateHudParticles(HudAge);
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint)
                return;

            hudLabel ??= new GUIStyle(GUI.skin.label)
            {
                font = hudFont,
                alignment = TextAnchor.MiddleCenter
            };

            float scale = HudScale;
            DrawHudBar(scale);

            Rect readout = new(0, Screen.height - 148f * scale, Screen.width, 25f * scale);
            if (hudEvent == HudEvent.Missed && HudAge < MissDuration)
                DrawText(readout, useChinese ? "节奏失误" : "Off beat", MissColor, 17f * scale);
            else if (hudEvent == HudEvent.Spent && HudAge < SpentDuration)
                DrawText(readout, useChinese ? "强力斩" : "Power slash", tierColors[4], 17f * scale);
            else if (stacks == MaxStacks)
                DrawText(readout, useChinese ? "长按左键 · 强力斩" : "Hold left click for power slash", tierColors[4], 17f * scale);

            DrawText(new Rect(0, Screen.height - 37f * scale, Screen.width, 24f * scale),
                useChinese ? "左键  攻击       WASD  移动" : "Left click  Attack       WASD  Move", HudText, 14f * scale);
        }

        float HudCenterX
        {
            get
            {
                float age = HudAge;
                float shake = hudEvent == HudEvent.Missed
                    ? Mathf.Sin(age * 62f) * (1f - Ease(age, 0, .18f)) * 4f : 0f;
                return Screen.width * .5f + shake * HudScale;
            }
        }

        void DrawHudBar(float scale)
        {
            if (!hudArt)
                return;

            Color previousColor = GUI.color;
            float age = HudAge;
            float centerX = HudCenterX;
            float centerY = Screen.height - HudHeightFromBottom * scale;
            bool missed = hudEvent == HudEvent.Missed;
            bool spent = hudEvent == HudEvent.Spent;
            Color fillTint = missed ? MissColor : spent ? tierColors[4] : Color.white;
            Rect fillUv = missed || spent ? NeutralFillUv : FillUv;

            GUI.color = Color.white;
            Rect frame = CenteredRect(centerX + 2f * scale, centerY + 2f * scale, HudWidth, 44f, scale);
            GUI.DrawTextureWithTexCoords(frame, hudArt, FrameUv);
            for (int slot = 0; slot < MaxStacks; slot++)
            {
                float x = centerX + SlotCenter(slot) * scale;
                GUI.color = Color.white;
                GUI.DrawTextureWithTexCoords(CenteredRect(x, centerY, 110f, 30f, scale), hudArt, SlotUv);

                float fill = SlotFill(slot, age);
                if (fill <= .001f)
                    continue;

                Rect filledSlot = CenteredRect(x + .5f * scale, centerY, 93f, 18f, scale);
                Rect uv = fillUv;
                filledSlot.width *= fill;
                uv.width *= fill;
                GUI.color = fillTint;
                GUI.DrawTextureWithTexCoords(filledSlot, hudArt, uv);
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

        void DrawText(Rect area, string words, Color color, float size)
        {
            hudLabel.fontSize = Mathf.RoundToInt(size);
            hudLabel.normal.textColor = color;
            GUI.Label(area, words, hudLabel);
        }

        static float Ease(float age, float start, float duration) => Mathf.SmoothStep(0f, 1f, (age - start) / duration);
    }
}
