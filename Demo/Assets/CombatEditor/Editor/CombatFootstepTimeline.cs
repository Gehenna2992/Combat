using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    /// <summary>整段素材的脚步标记编辑；循环支撑区间在时间轴首尾拆开显示。</summary>
    public sealed class CombatFootstepTimeline : VisualElement
    {
        const float Left = 82, Top = 25, Row = 42;
        readonly VisualElement canvas;
        readonly Label transitionLabel;
        static readonly Color TransitionColor = new Color(.40f, .66f, 1);
        CombatFootstepProfile profile;
        string selection;
        string transitionCaption;
        float? transitionTime;
        float cursor, downX, startTime;
        int pointer = -1, undoGroup = -1;
        bool dragging, undoStarted;
        public event Action SelectionChanged;
        public event Action Changed;
        public event Action<float> Scrubbed;
        public string SelectionId => selection;
        public CombatFootstepProfile Profile => profile;
        public float Cursor => cursor;
        public float? TransitionTime => transitionTime;
        public CombatFootstepMarker SelectedMarker => profile?.markers?.Find(item => item != null && item.id == selection);
        float Duration => profile && profile.Duration > 0 ? profile.Duration : 1;
        float Frame => 1f / Mathf.Clamp(profile ? profile.authoringFps : 60, 1, 240);
        float Width => Mathf.Max(1, canvas.contentRect.width - Left - 14);
        float X(float time) => Left + Width * time / Duration;
        bool Visible(CombatFootstepMarker marker) => marker != null && CombatValidation.Finite(marker.time) && marker.time >= 0 &&
            marker.time <= Duration && Enum.IsDefined(typeof(CombatFootstepEvent), marker.kind);
        float Time(float x) => Mathf.Clamp((x - Left) / Width * Duration, 0, Duration);
        float Snap(float time)
        {
            float end = profile.Duration;
            float frame = Frame;
            float sample = Mathf.Clamp(time, 0, end);
            float snapped = Mathf.Min(Mathf.Round(sample / frame) * frame, end);
            return end - sample <= Mathf.Abs(snapped - sample) ? end : snapped;
        }
        public CombatFootstepTimeline()
        {
            style.flexShrink = 0; style.minHeight = 112;
            canvas = new VisualElement { name = "脚步时间轴画布", focusable = true };
            canvas.style.height = Top + Row * 2 + 6;
            canvas.style.backgroundColor = new Color(.085f, .10f, .12f); Add(canvas);
            transitionLabel = new Label { name = "脚步切换时刻", pickingMode = PickingMode.Ignore };
            transitionLabel.style.position = Position.Absolute; transitionLabel.style.left = 4; transitionLabel.style.top = 3;
            transitionLabel.style.width = Left - 8; transitionLabel.style.fontSize = 10; transitionLabel.style.color = TransitionColor;
            transitionLabel.style.unityTextAlign = TextAnchor.MiddleLeft;
            canvas.generateVisualContent += Draw;
            canvas.RegisterCallback<GeometryChangedEvent>(_ => Labels());
            canvas.RegisterCallback<PointerDownEvent>(Down);
            canvas.RegisterCallback<PointerMoveEvent>(Move);
            canvas.RegisterCallback<PointerUpEvent>(_ => EndDrag());
            canvas.RegisterCallback<PointerCancelEvent>(_ => EndDrag());
            canvas.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());
            canvas.AddManipulator(new ContextualMenuManipulator(evt => PopulateMenu(evt.menu, evt.localMousePosition)));
            canvas.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace) { DeleteSelected(); evt.StopPropagation(); }
                if (evt.keyCode == KeyCode.Escape) { ClearSelection(); evt.StopPropagation(); }
            });
            RegisterCallback<DetachFromPanelEvent>(_ => EndDrag());
        }
        public void Bind(CombatFootstepProfile value)
        {
            EndDrag();
            if (profile != value) { selection = null; transitionTime = null; }
            profile = value;
            if (SelectedMarker == null) selection = null;
            Labels(); canvas.MarkDirtyRepaint();
        }
        public void SetCursor(float time) { cursor = CombatValidation.Finite(time) ? Mathf.Clamp(time, 0, Duration) : 0; canvas.MarkDirtyRepaint(); }
        // This reference stays at the departure/entry pose while the red playback cursor moves.
        public void SetTransitionMarker(float? time, string caption)
        {
            float? visibleTime = time.HasValue && profile && profile.clip && profile.Duration > 0 &&
                CombatValidation.Finite(time.Value) && time.Value >= 0
                ? profile.looping ? (float)((double)time.Value % profile.Duration) : Mathf.Clamp(time.Value, 0, Duration)
                : (float?)null;
            if (transitionTime == visibleTime && transitionCaption == caption) return;
            transitionTime = visibleTime; transitionCaption = caption;
            UpdateTransitionLabel(); canvas.MarkDirtyRepaint();
        }
        void UpdateTransitionLabel()
        {
            transitionLabel.style.display = transitionTime.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            transitionLabel.text = transitionTime.HasValue ? transitionCaption + " " + transitionTime.Value.ToString("F3") + "s" : "";
        }
        public void CancelInteraction() => EndDrag();
        public void RefreshVisuals() { Labels(); canvas.MarkDirtyRepaint(); }
        public bool SelectMarker(string id)
        {
            if (profile?.markers?.Find(item => item != null && item.id == id) == null) return false;
            EndDrag(); selection = id; canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke(); return true;
        }
        public void ClearSelection()
        { EndDrag(); selection = null; canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke(); }
        public CombatFootstepMarker AddMarker(CombatFootstepEvent kind, float time)
        {
            if (!profile || !profile.clip || !CombatValidation.Finite(time)) return null;
            Undo.RecordObject(profile, "添加脚步标记");
            var marker = new CombatFootstepMarker { kind = kind, time = Snap(time) };
            profile.markers ??= new System.Collections.Generic.List<CombatFootstepMarker>();
            profile.markers.Add(marker); selection = marker.id; Dirty(); SelectionChanged?.Invoke(); return marker;
        }
        public bool DeleteSelected()
        {
            var marker = SelectedMarker; if (marker == null) return false;
            EndDrag(); Undo.RecordObject(profile, "删除脚步标记"); profile.markers.Remove(marker);
            selection = null; Dirty(); SelectionChanged?.Invoke(); return true;
        }
        public bool EditSelected(CombatFootstepEvent kind, float time)
        {
            var marker = SelectedMarker;
            if (marker == null || !CombatValidation.Finite(time)) return false;
            Undo.RecordObject(profile, "调整脚步标记"); marker.kind = kind; marker.time = Snap(time); Dirty(); return true;
        }
        void Dirty()
        { EditorUtility.SetDirty(profile); Labels(); canvas.MarkDirtyRepaint(); Changed?.Invoke(); }
        public static string EventName(CombatFootstepEvent kind) => kind == CombatFootstepEvent.LeftDown ? "左脚落地"
            : kind == CombatFootstepEvent.LeftUp ? "左脚离地" : kind == CombatFootstepEvent.RightDown ? "右脚落地" : "右脚离地";
        static bool IsLeft(CombatFootstepEvent kind) => kind == CombatFootstepEvent.LeftDown || kind == CombatFootstepEvent.LeftUp;
        static bool IsDown(CombatFootstepEvent kind) => kind == CombatFootstepEvent.LeftDown || kind == CombatFootstepEvent.RightDown;
        static Color FootColor(CombatFoot foot) => foot == CombatFoot.Left ? new Color(.26f, .77f, .68f) : new Color(.9f, .66f, .29f);
        void Labels()
        {
            canvas.Clear();
            UpdateTransitionLabel(); canvas.Add(transitionLabel);
            int ticks = Mathf.Clamp(Mathf.FloorToInt(Width / 70), 2, 10);
            for (int i = 0; i <= ticks; i++)
            {
                var label = new Label((Duration * i / ticks).ToString("F2")) { pickingMode = PickingMode.Ignore };
                label.style.position = Position.Absolute; label.style.left = X(Duration * i / ticks) - (i == 0 ? 0 : i == ticks ? 40 : 20);
                label.style.top = 3; label.style.width = 40; label.style.fontSize = 10; canvas.Add(label);
                label.style.unityTextAlign = i == ticks ? TextAnchor.MiddleRight : i == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
            }
            for (int i = 0; i < 2; i++)
            {
                var label = new Label(i == 0 ? "左脚支撑" : "右脚支撑") { pickingMode = PickingMode.Ignore };
                label.style.position = Position.Absolute; label.style.left = 6; label.style.top = Top + Row * i + 12;
                label.style.fontSize = 11; label.style.color = FootColor(i == 0 ? CombatFoot.Left : CombatFoot.Right); canvas.Add(label);
            }
            if (!profile || profile.markers == null) return;
            foreach (var marker in profile.markers)
            {
                if (!Visible(marker)) continue;
                float near = Duration;
                foreach (var other in profile.markers)
                    if (Visible(other) && IsLeft(other.kind) == IsLeft(marker.kind) && other.time > marker.time) near = Mathf.Min(near, other.time);
                float width = X(near) - X(marker.time) - 12;
                if (width < 20) continue;
                var label = new Label(IsDown(marker.kind) ? "落" : "离") { pickingMode = PickingMode.Ignore };
                label.style.position = Position.Absolute; label.style.left = X(marker.time) + 7;
                label.style.top = Top + Row * (IsLeft(marker.kind) ? 0 : 1) + 9;
                label.style.fontSize = 10; label.style.color = new Color(.9f, .9f, .9f); canvas.Add(label);
            }
        }
        void Draw(MeshGenerationContext context)
        {
            var p = context.painter2D; p.lineWidth = 1;
            int ticks = Mathf.Clamp(Mathf.FloorToInt(Width / 70), 2, 10);
            p.strokeColor = new Color(.19f, .22f, .25f);
            for (int i = 0; i <= ticks; i++) { p.BeginPath(); p.MoveTo(new Vector2(X(Duration * i / ticks), Top)); p.LineTo(new Vector2(X(Duration * i / ticks), Top + Row * 2)); p.Stroke(); }
            for (int i = 0; i <= 2; i++) { p.BeginPath(); p.MoveTo(new Vector2(0, Top + Row * i)); p.LineTo(new Vector2(canvas.contentRect.width, Top + Row * i)); p.Stroke(); }
            if (profile && profile.clip)
            {
                foreach (CombatFoot foot in new[] { CombatFoot.Left, CombatFoot.Right })
                    foreach (var phase in CombatFootstepPlanner.GetContacts(profile, foot))
                    {
                        float start = phase.start, end = phase.end;
                        Segment(p, foot, start, Mathf.Min(end, Duration));
                        if (end > Duration) Segment(p, foot, 0, end - Duration);
                    }
                foreach (var marker in profile.markers ?? new System.Collections.Generic.List<CombatFootstepMarker>())
                {
                    if (!Visible(marker)) continue;
                    float x = X(marker.time), y = Top + Row * (IsLeft(marker.kind) ? 0 : 1) + 19;
                    var color = FootColor(IsLeft(marker.kind) ? CombatFoot.Left : CombatFoot.Right);
                    p.fillColor = IsDown(marker.kind) ? color : new Color(.14f, .16f, .18f); p.strokeColor = marker.id == selection ? Color.white : color;
                    p.lineWidth = marker.id == selection ? 2 : 1;
                    p.BeginPath(); p.MoveTo(new Vector2(x, y - 8)); p.LineTo(new Vector2(x + 5, y)); p.LineTo(new Vector2(x, y + 8)); p.LineTo(new Vector2(x - 5, y)); p.ClosePath(); p.Fill(); p.Stroke();
                }
            }
            p.lineWidth = 1.5f; p.strokeColor = new Color(1, .36f, .32f);
            p.BeginPath(); p.MoveTo(new Vector2(X(Mathf.Clamp(cursor, 0, Duration)), Top)); p.LineTo(new Vector2(X(Mathf.Clamp(cursor, 0, Duration)), Top + Row * 2)); p.Stroke();
            if (transitionTime.HasValue)
            {
                float x = X(transitionTime.Value);
                p.lineWidth = 1.75f; p.strokeColor = p.fillColor = TransitionColor;
                // Dashed reference and triangle remain distinct even when the red cursor coincides.
                for (float y = Top; y < Top + Row * 2; y += 11)
                { p.BeginPath(); p.MoveTo(new Vector2(x, y)); p.LineTo(new Vector2(x, Mathf.Min(y + 7, Top + Row * 2))); p.Stroke(); }
                p.BeginPath(); p.MoveTo(new Vector2(x - 4, Top - 6)); p.LineTo(new Vector2(x + 4, Top - 6));
                p.LineTo(new Vector2(x, Top)); p.ClosePath(); p.Fill();
            }
        }
        void Segment(Painter2D p, CombatFoot foot, float start, float end)
        {
            if (end <= start) return;
            float y = Top + Row * (foot == CombatFoot.Left ? 0 : 1) + 26;
            var color = FootColor(foot); color.a = .38f; p.fillColor = color;
            p.BeginPath(); p.MoveTo(new Vector2(X(start), y)); p.LineTo(new Vector2(X(end), y)); p.LineTo(new Vector2(X(end), y + 8)); p.LineTo(new Vector2(X(start), y + 8)); p.ClosePath(); p.Fill();
        }
        CombatFootstepMarker Hit(Vector2 position)
        {
            if (!profile || profile.markers == null) return null;
            CombatFootstepMarker found = null; float distance = 9;
            foreach (var marker in profile.markers)
            {
                if (!Visible(marker) || position.y < Top || position.y >= Top + Row * 2) continue;
                int row = Mathf.FloorToInt((position.y - Top) / Row);
                if (IsLeft(marker.kind) != (row == 0)) continue;
                float delta = Mathf.Abs(position.x - X(marker.time)); if (delta <= distance) { found = marker; distance = delta; }
            }
            return found;
        }
        void PopulateMenu(DropdownMenu menu, Vector2 position)
        {
            if (!profile || !profile.clip || position.y < Top || position.y >= Top + Row * 2 || position.x < Left) return;
            var hit = Hit(position); if (hit != null) SelectMarker(hit.id);
            float time = Time(position.x); bool left = position.y < Top + Row;
            var down = left ? CombatFootstepEvent.LeftDown : CombatFootstepEvent.RightDown;
            var up = left ? CombatFootstepEvent.LeftUp : CombatFootstepEvent.RightUp;
            menu.AppendAction("添加／" + EventName(down), _ => AddMarker(down, time));
            menu.AppendAction("添加／" + EventName(up), _ => AddMarker(up, time));
            if (hit != null) { menu.AppendSeparator(); menu.AppendAction("删除／" + EventName(hit.kind), _ => DeleteSelected()); }
        }
        void Down(PointerDownEvent evt)
        {
            if (evt.button != 0 || !profile || !profile.clip || evt.localPosition.x < Left) return;
            canvas.Focus(); var hit = Hit(evt.localPosition);
            if (hit == null) { ClearSelection(); Scrubbed?.Invoke(Time(evt.localPosition.x)); evt.StopPropagation(); return; }
            SelectMarker(hit.id); pointer = evt.pointerId; dragging = true; downX = evt.localPosition.x; startTime = hit.time;
            canvas.CapturePointer(pointer); evt.StopPropagation();
        }
        void Move(PointerMoveEvent evt)
        {
            if (!dragging || evt.pointerId != pointer || SelectedMarker == null) return;
            float delta = evt.localPosition.x - downX; if (!undoStarted && Mathf.Abs(delta) < 2) return;
            if (!undoStarted) { Undo.IncrementCurrentGroup(); undoGroup = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("拖动脚步标记"); Undo.RecordObject(profile, "拖动脚步标记"); undoStarted = true; }
            SelectedMarker.time = Snap(startTime + delta / Width * Duration); Dirty(); evt.StopPropagation();
        }
        void EndDrag()
        {
            if (!dragging) return;
            dragging = false; int oldPointer = pointer; pointer = -1;
            if (canvas.HasPointerCapture(oldPointer)) canvas.ReleasePointer(oldPointer);
            if (undoStarted) { Undo.FlushUndoRecordObjects(); Undo.CollapseUndoOperations(undoGroup); }
            undoStarted = false; undoGroup = -1;
        }
    }
}
