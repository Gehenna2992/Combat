using UnityEngine;
using HudEvent = RhythmPrototype.RhythmStackHud.Feedback;

namespace RhythmPrototype
{
    public sealed partial class RhythmPractice
    {
        static readonly Color HudText = new(.84f, .91f, .94f);
        RhythmStackHud hud;
        Font hudFont;
        GUIStyle hudLabel;
        bool useChinese;

        static Rect HudViewport => new(0, 0, Screen.width, Screen.height);

        void BuildHud()
        {
            string[] hostFonts = Font.GetOSInstalledFontNames();
            string family = System.Array.Find(hostFonts, name => name == "Microsoft YaHei UI" || name == "PingFang SC");
            useChinese = family != null;
            if (useChinese)
                hudFont = Own(Font.CreateDynamicFontFromOSFont(family, 18));
            hud = new RhythmStackHud(hudArt, hudParticleShader, gameCamera);
        }

        void SetHudEvent(HudEvent feedback) => hud.Show(stacks, feedback, Time.unscaledTimeAsDouble);

        void UpdateHud() => hud.UpdateParticles(HudViewport, Time.unscaledTimeAsDouble);

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint || hud == null)
                return;

            hudLabel ??= new GUIStyle(GUI.skin.label)
            {
                font = hudFont,
                alignment = TextAnchor.MiddleCenter
            };

            double now = Time.unscaledTimeAsDouble;
            var view = HudViewport;
            float scale = RhythmStackHud.ScaleFor(view);
            hud.Draw(view, now);

            Rect readout = new(0, Screen.height - 148f * scale, Screen.width, 25f * scale);
            float age = hud.GetAge(now);
            if (hud.CurrentFeedback == HudEvent.Lost && age < .55f)
                DrawText(readout, useChinese ? "节奏失误" : "Off beat", RhythmStackHud.LossColor, 17f * scale);
            else if (hud.CurrentFeedback == HudEvent.Spent && age < .42f)
                DrawText(readout, useChinese ? "强力斩" : "Power slash", tierColors[4], 17f * scale);
            else if (stacks == MaxStacks)
                DrawText(readout, useChinese ? "长按左键 · 强力斩" : "Hold left click for power slash", tierColors[4], 17f * scale);

            DrawText(new Rect(0, Screen.height - 37f * scale, Screen.width, 24f * scale),
                useChinese ? "左键  攻击       WASD  移动" : "Left click  Attack       WASD  Move", HudText, 14f * scale);
        }

        void DrawText(Rect area, string words, Color color, float size)
        {
            hudLabel.fontSize = Mathf.RoundToInt(size);
            hudLabel.normal.textColor = color;
            GUI.Label(area, words, hudLabel);
        }
    }
}
