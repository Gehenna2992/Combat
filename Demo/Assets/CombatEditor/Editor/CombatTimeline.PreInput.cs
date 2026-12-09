using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatTimeline
    {
        float originalPreInput;
        static bool PreInputVisible(ActionTransition edge)
            => edge?.preInput?.enabled == true && !(edge.sequence?.Count == 1 && edge.sequence[0]?.gesture == InputGesture.Automatic);
        static float ReceiveStart(ActionTransition edge) => PreInputVisible(edge) ? edge.preInput.Start(edge.start) : edge.start;
        static float ReceiveStart(CombatInterruptWindow window) => window.preInput?.enabled == true ? window.preInput.Start(window.start) : window.start;
        CombatPreInput SelectedPreInput => track == CombatTimelineItem.Transition && !SelectedTransitionIsInherited && PreInputVisible(SelectedTransition) ? SelectedTransition.preInput :
            track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow?.preInput?.enabled == true ? SelectedInterruptWindow.preInput : null;
        public Vector2 SelectedVisualRange
        {
            get
            {
                var range = SelectedRange;
                if (track == CombatTimelineItem.Transition && SelectedTransition != null) range.x = ReceiveStart(SelectedTransition);
                if (track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow != null) range.x = ReceiveStart(SelectedInterruptWindow);
                return range;
            }
        }
        public bool EditSelectedPreInput(float seconds)
        {
            var settings = SelectedPreInput;
            if (settings == null || !CombatValidation.Finite(seconds) || seconds < 0) return false;
            Mutate("调整预输入接收范围", () => settings.seconds = seconds);
            return true;
        }
        static string PreInputDescription(CombatPreInput settings, float start, float end)
            => settings?.enabled != true ? "" : "\n预输入：" + settings.Start(start).ToString("0.###") + "～" + start.ToString("0.###") +
                " 秒（斜纹段）；允许执行：" + start.ToString("0.###") + "～" + end.ToString("0.###") +
                " 秒（实色段）。\n拖动斜纹段左边界调整提前量；执行开始也是预输入结束。";
        void InputBarLabels(string text, float start, float end, CombatPreInput settings, int row)
        {
            if (settings?.enabled == true)
                AddBarLabel("预输入", settings.Start(start), start, row, PreInputDescription(settings,start,end));
            AddBarLabel(settings?.enabled == true ? "执行 · " + text : text, start, end, row, text + PreInputDescription(settings,start,end));
        }
        void PreInputBar(Painter2D p, CombatPreInput settings, float start, float end, int row, Color color, bool selected)
        {
            if (settings?.enabled != true || VisibleRow(row) < 0) return;
            float receive = settings.Start(start);
            float left = Mathf.Max(Left, X(receive)), right = Mathf.Min(Left + Width, X(start));
            if (right <= left) return;
            float top = RowY(row) + 3, bottom = top + Row - 6;
            p.fillColor = new Color(color.r, color.g, color.b, selected ? .3f : .16f);
            p.BeginPath(); p.MoveTo(new Vector2(left,top)); p.LineTo(new Vector2(right,top));
            p.LineTo(new Vector2(right,bottom)); p.LineTo(new Vector2(left,bottom)); p.ClosePath(); p.Fill();
            p.strokeColor = new Color(color.r,color.g,color.b,.48f); p.lineWidth = 1;
            float height = bottom - top;
            for (float x = left - height; x < right; x += 9)
            {
                float x0 = Mathf.Max(left,x), x1 = Mathf.Min(right,x+height);
                p.BeginPath(); p.MoveTo(new Vector2(x0,bottom-(x0-x))); p.LineTo(new Vector2(x1,bottom-(x1-x))); p.Stroke();
            }
            p.strokeColor = selected ? Color.white : color; p.lineWidth = selected ? 2 : 1;
            p.BeginPath(); p.MoveTo(new Vector2(left,top)); p.LineTo(new Vector2(left,bottom)); p.Stroke();
        }
    }
}
