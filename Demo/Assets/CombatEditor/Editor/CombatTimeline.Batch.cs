using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatTimeline
    {
        sealed class TimelineEntry
        {
            public CombatTimelineItem Kind;
            public string Id;
            public int Row;
            public Vector2 Range;
            public object Value;
            public List<Vector2> TriggerRanges;
            public string Key => Kind + ":" + Id;
            public float VisualStart => Value is ActionTransition edge ? ReceiveStart(edge) : Value is CombatInterruptWindow window ? ReceiveStart(window) : Range.x;
        }
        readonly HashSet<string> multiSelection = new HashSet<string>();
        readonly List<TimelineEntry> batchOriginal = new List<TimelineEntry>();
        bool preserveWorkspaceSelection, batchDragging, marqueeActive;
        int marqueePointer = -1;
        Vector2 marqueeStart, marqueeEnd;
        HashSet<string> marqueeOriginal;
        static List<TimelineEntry> clipboard;
        static CombatActionSet clipboardOwner;
        static float clipboardOrigin, clipboardDuration;
        public int SelectionCount => SelectedItems().Count;
        public string LastBatchError { get; private set; } = "";
        public event Action<string> BatchFeedback;

        List<TimelineEntry> Entries()
        {
            var result = new List<TimelineEntry>();
            if (action == null) return result;
            void Add(CombatTimelineItem kind, string id, int row, float start, float end, object value)
                => result.Add(new TimelineEntry { Kind = kind, Id = id, Row = row, Range = new Vector2(start, end), Value = value,
                    TriggerRanges = (value as CombatWindow)?.effectRules?.ConvertAll(rule => rule == null ? Vector2.zero : new Vector2(rule.triggerStart, rule.triggerEnd)) });
            foreach (var item in action.windows ?? new List<CombatWindow>())
                if (item != null && item.kind != CombatWindowKind.Invulnerable) Add(CombatTimelineItem.Window, item.id, WindowRow(item.kind), item.start, item.end, item);
            foreach (var item in action.transitions ?? new List<ActionTransition>())
                if (item != null) Add(CombatTimelineItem.Transition, item.id, FirstTransitionRow + EffectiveTransitions.FindIndex(edge => edge.id == item.id), item.start, item.end, item);
            for (int i = 0; i < InterruptWindows.Count; i++) { var item = InterruptWindows[i]; Add(CombatTimelineItem.InterruptWindow, item.id, FirstInterruptRow + i, item.start, item.end, item); }
            for (int i = 0; i < Buffs.Count; i++) { var item = Buffs[i]; if (item.mode != CombatBuffCueMode.ActionStart) Add(CombatTimelineItem.Buff, item.id, FirstBuffRow + i, item.start, BuffIsPoint(item) ? item.start : item.end, item); }
            foreach (var item in Audios) Add(CombatTimelineItem.Audio, item.id, AudioRow, item.start, item.start, item);
            foreach (var item in Effects) Add(CombatTimelineItem.Effect, item.id, EffectRow(item.id), item.start, item.end, item);
            var shots = CameraShots;
            var shotLanes = CameraShotLanes(shots);
            int firstShotRow = FirstCameraShotRow;
            for (int i = 0; i < shots.Count; i++)
            {
                var shot = shots[i];
                Add(CombatTimelineItem.CameraShot, shot.id, firstShotRow + shotLanes[i], shot.startTime, shot.endTime, shot);
            }
            foreach (var item in action.syncMarkers ?? new List<CombatSyncMarker>()) if (item != null) Add(CombatTimelineItem.SyncMarker, item.id, SyncRow, item.time, item.time, item);
            if (HasSustain) Add(CombatTimelineItem.Sustain, null, SustainRow, action.sustain.start, action.sustain.end, action.sustain);
            if (HasTracking) Add(CombatTimelineItem.Tracking, null, TrackingRow, action.tracking.start, action.tracking.end, action.tracking);
            if (HasRecord) Add(CombatTimelineItem.ComboRecordPoint, null, RecordRow, action.comboRecordTime, action.comboRecordTime, null);
            if (HasResume) Add(CombatTimelineItem.ComboResumeWindow, null, ResumeRow, action.comboResumeStart, action.comboResumeEnd, null);
            return result;
        }
        List<TimelineEntry> SelectedItems() => Entries().FindAll(item => multiSelection.Contains(item.Key));
        bool IsWorkspaceSelected(CombatTimelineItem kind, string id = null) => track == kind && trackId == id || multiSelection.Contains(kind + ":" + id);
        void ResetWorkspaceSelection() { multiSelection.Clear(); cameraKeyframeId = null; batchOriginal.Clear(); batchDragging = false; EndMarquee(); }
        void ValidateWorkspaceSelection()
        {
            var valid = new HashSet<string>(Entries().Select(item => item.Key));
            multiSelection.RemoveWhere(key => !valid.Contains(key));
            if (SelectedCameraKeyframe == null) cameraKeyframeId = null;
        }
        void SyncPrimarySelection()
        {
            if (!preserveWorkspaceSelection)
            {
                multiSelection.Clear();
                string key = track + ":" + trackId;
                if (Entries().Exists(item => item.Key == key)) multiSelection.Add(key);
            }
            EnsureSelectionTrackVisible(); UpdateLabels();
        }
        public bool SelectItem(CombatTimelineItem kind, string id, bool additive = false)
        {
            EndDrag();
            var item = Entries().Find(entry => entry.Kind == kind && entry.Id == id);
            if (item == null) return false;
            if (!additive) multiSelection.Clear();
            multiSelection.Add(item.Key); track = kind; trackId = id; cameraKeyframeId = null;
            preserveWorkspaceSelection = true;
            try { RevealSelection(); SelectionChanged?.Invoke(); } finally { preserveWorkspaceSelection = false; }
            return true;
        }
        bool PrepareWorkspaceDown(PointerDownEvent evt, Vector2 point)
        {
            var before = new HashSet<string>(multiSelection);
            preserveWorkspaceSelection = true;
            try { SelectAt(point, !evt.shiftKey); } finally { preserveWorkspaceSelection = false; }
            string key = track + ":" + trackId;
            bool editable = Entries().Exists(item => item.Key == key);
            if (evt.shiftKey)
            {
                multiSelection.Clear(); multiSelection.UnionWith(before);
                if (editable)
                {
                    if (!multiSelection.Add(key)) multiSelection.Remove(key);
                    if (!multiSelection.Contains(key)) SetPrimaryFromSelection();
                    UpdateLabels(); canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke();
                }
                else if (point.x >= Left && track == CombatTimelineItem.Action)
                {
                    marqueeOriginal = before; marqueeStart = marqueeEnd = point;
                    marqueeActive = true; marqueePointer = evt.pointerId; canvas.CapturePointer(marqueePointer);
                }
                evt.StopPropagation(); return true;
            }
            multiSelection.Clear();
            if (editable)
            {
                if (SelectedCameraKeyframe == null && before.Contains(key)) multiSelection.UnionWith(before);
                else multiSelection.Add(key);
            }
            UpdateLabels(); canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke();
            batchOriginal.Clear(); batchOriginal.AddRange(SelectedItems());
            batchDragging = batchOriginal.Count > 1;
            return false;
        }
        void SetPrimaryFromSelection()
        {
            var selected = SelectedItems();
            cameraKeyframeId = null;
            if (selected.Count == 0) { track = CombatTimelineItem.Action; trackId = null; }
            else { track = selected[selected.Count - 1].Kind; trackId = selected[selected.Count - 1].Id; }
        }
        bool UpdateMarquee(PointerMoveEvent evt)
        {
            if (!marqueeActive || evt.pointerId != marqueePointer) return false;
            marqueeEnd = evt.localPosition;
            var bounds = Rect.MinMaxRect(Mathf.Max(Left, Mathf.Min(marqueeStart.x, marqueeEnd.x)), Mathf.Min(marqueeStart.y, marqueeEnd.y),
                Mathf.Max(marqueeStart.x, marqueeEnd.x), Mathf.Max(marqueeStart.y, marqueeEnd.y));
            multiSelection.Clear(); multiSelection.UnionWith(marqueeOriginal);
            foreach (var item in Entries())
            {
                if (VisibleRow(item.Row) < 0 || item.Range.y < viewStart || item.VisualStart > viewStart + VisibleDuration) continue;
                var rect = Rect.MinMaxRect(Mathf.Max(Left, X(item.VisualStart) - 5), RowY(item.Row) + 3, Mathf.Min(Left + Width, X(item.Range.y) + 5), RowY(item.Row) + Row - 3);
                if (bounds.Overlaps(rect)) multiSelection.Add(item.Key);
            }
            SetPrimaryFromSelection(); UpdateLabels(); canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke(); evt.StopPropagation(); return true;
        }
        void EndMarquee()
        {
            if (!marqueeActive) return;
            marqueeActive = false; int captured = marqueePointer; marqueePointer = -1;
            if (canvas != null && canvas.HasPointerCapture(captured)) canvas.ReleasePointer(captured);
            canvas?.MarkDirtyRepaint();
        }
        void DrawMarquee(Painter2D p)
        {
            if (!marqueeActive) return;
            float left = Mathf.Max(Left, Mathf.Min(marqueeStart.x, marqueeEnd.x)), right = Mathf.Max(marqueeStart.x, marqueeEnd.x);
            float top = Mathf.Min(marqueeStart.y, marqueeEnd.y), bottom = Mathf.Max(marqueeStart.y, marqueeEnd.y);
            p.fillColor = new Color(.35f, .65f, 1, .15f); p.strokeColor = new Color(.55f, .8f, 1); p.lineWidth = 1;
            p.BeginPath(); p.MoveTo(new Vector2(left, top)); p.LineTo(new Vector2(right, top)); p.LineTo(new Vector2(right, bottom)); p.LineTo(new Vector2(left, bottom)); p.ClosePath(); p.Fill(); p.Stroke();
        }
        float ClampBatchDelta(List<TimelineEntry> items, float delta)
        {
            float min = items.Min(item => item.Range.x);
            float max = items.Max(item => item.Range.y + (item.Kind == CombatTimelineItem.Audio ? RangeFrame : 0));
            return Mathf.Clamp(Snap(delta), -min, Mathf.Max(-min, action.duration - max));
        }
        static void SetEntryRange(CombatAction owner, TimelineEntry item, Vector2 range, float timeScale = 1)
        {
            switch (item.Kind)
            {
                case CombatTimelineItem.Window:
                    var w = (CombatWindow)item.Value;
                    ShiftWindowTriggerRanges(w, item.TriggerRanges, range.x - item.Range.x * timeScale, owner.duration, timeScale);
                    w.start = range.x; w.end = range.y; break;
                case CombatTimelineItem.Transition: var t = (ActionTransition)item.Value; t.start = range.x; t.end = range.y; if(t.preInput!=null)t.preInput.seconds*=timeScale; break;
                case CombatTimelineItem.InterruptWindow: var i = (CombatInterruptWindow)item.Value; i.start = range.x; i.end = range.y; if(i.preInput!=null)i.preInput.seconds*=timeScale; break;
                case CombatTimelineItem.Buff: var b = (CombatBuffCue)item.Value; b.start = range.x; b.end = range.y; break;
                case CombatTimelineItem.Audio: ((CombatAudioCue)item.Value).start = range.x; break;
                case CombatTimelineItem.Effect: var e = (CombatEffectCue)item.Value; e.start = range.x; e.end = range.y; break;
                case CombatTimelineItem.CameraShot:
                    var shot = (CombatCameraShot)item.Value;
                    shot.startTime = range.x; shot.endTime = range.y;
                    shot.blendIn *= timeScale;
                    break;
                case CombatTimelineItem.SyncMarker: ((CombatSyncMarker)item.Value).time = range.x; break;
                case CombatTimelineItem.Sustain: owner.sustain.start = range.x; owner.sustain.end = range.y; break;
                case CombatTimelineItem.Tracking: owner.tracking.start = range.x; owner.tracking.end = range.y; break;
                case CombatTimelineItem.ComboRecordPoint: owner.comboRecordTime = range.x; break;
                case CombatTimelineItem.ComboResumeWindow: owner.comboResumeStart = range.x; owner.comboResumeEnd = range.y; break;
            }
        }
        static void ShiftWindowTriggerRanges(CombatWindow window, List<Vector2> original, float delta, float duration, float timeScale = 1)
        {
            for (int i = 0; i < (window.effectRules?.Count ?? 0) && i < (original?.Count ?? 0); i++)
            {
                var rule = window.effectRules[i]; if (rule?.useTriggerRange != true) continue;
                // Old migrated ranges can span several hit windows. Shift from the gesture
                // snapshot, then trim only the part outside the action; reversing restores it.
                rule.triggerStart = Mathf.Clamp(original[i].x * timeScale + delta, 0, duration);
                rule.triggerEnd = Mathf.Clamp(original[i].y * timeScale + delta, 0, duration);
            }
        }
        static bool CanShiftWindowTriggerRanges(CombatWindow window, List<Vector2> original, float delta, float duration, float timeScale = 1)
        {
            for (int i = 0; i < (window.effectRules?.Count ?? 0) && i < (original?.Count ?? 0); i++)
            {
                if (window.effectRules[i]?.useTriggerRange != true) continue;
                float start = Mathf.Clamp(original[i].x * timeScale + delta, 0, duration), end = Mathf.Clamp(original[i].y * timeScale + delta, 0, duration);
                if (float.IsNaN(start) || float.IsNaN(end) || end <= start) return false;
            }
            return true;
        }
        bool CanMoveEntryRanges(List<TimelineEntry> items, float delta, float duration, float timeScale = 1)
        {
            if (items.Exists(item => item.Value is CombatWindow window && !CanShiftWindowTriggerRanges(window, item.TriggerRanges, delta, duration, timeScale)))
                return BatchFailure("命中规则的旧触发范围会移出动作：请先调整该范围，或在命中配置中改为沿用窗口范围。");
            ClearBatchFailure(); return true;
        }
        void ClearBatchFailure()
        { if (string.IsNullOrEmpty(LastBatchError)) return; LastBatchError = ""; BatchFeedback?.Invoke(""); }
        public bool MoveSelectedItems(float seconds)
        {
            if (SelectedCameraKeyframe != null) return EditCameraKeyframeTime(SelectedRange.x + seconds);
            var items = SelectedItems(); if (!set || items.Count == 0 || float.IsNaN(seconds) || float.IsInfinity(seconds)) return false;
            float delta = ClampBatchDelta(items, seconds); if (Mathf.Approximately(delta, 0)) return false;
            if (!CanMoveEntryRanges(items, delta, action.duration)) return false;
            preserveWorkspaceSelection = true;
            try { Mutate("成组移动时间轴配置", () => { foreach (var item in items) SetEntryRange(action, item, item.Range + Vector2.one * delta); }); }
            finally { preserveWorkspaceSelection = false; }
            return true;
        }
        static CombatWindow CopyWindow(CombatWindow source, string id, Dictionary<string, string> scopes)
        {
            var copy = source.Copy();
            copy.id = id;
            foreach (var rule in copy.damageRules ?? Enumerable.Empty<CombatAbilityDamageRule>())
                if (rule != null) rule.id = Guid.NewGuid().ToString("N");

            foreach (var rule in copy.effectRules ?? Enumerable.Empty<CombatHitEffectRule>())
            {
                if (rule == null) continue;
                rule.id = Guid.NewGuid().ToString("N");
                foreach (var opportunity in rule.opportunities ?? Enumerable.Empty<CombatActionOpportunity>())
                {
                    if (opportunity == null) continue;
                    opportunity.id = Guid.NewGuid().ToString("N");
                    foreach (var choice in opportunity.choices ?? Enumerable.Empty<CombatOpportunityChoice>())
                        if (choice != null) choice.id = Guid.NewGuid().ToString("N");
                }

                if (string.IsNullOrEmpty(rule.sharedScopeId)) continue;
                if (!scopes.TryGetValue(rule.sharedScopeId, out var scope))
                    scopes[rule.sharedScopeId] = scope = Guid.NewGuid().ToString("N");
                rule.sharedScopeId = scope;
            }
            return copy;
        }

        static TimelineEntry CopyEntry(TimelineEntry item, Dictionary<string, string> scopes)
        {
            object copy = null;
            string id = Guid.NewGuid().ToString("N");
            switch (item.Kind)
            {
                case CombatTimelineItem.Window:
                    copy = CopyWindow((CombatWindow)item.Value, id, scopes); break;
                case CombatTimelineItem.Transition: var transition = ((ActionTransition)item.Value).Copy(); transition.id = id; transition.inheritedComboGroupId = null; copy = transition; break;
                case CombatTimelineItem.InterruptWindow: var interrupt = ((CombatInterruptWindow)item.Value).Copy(); interrupt.id = id; copy = interrupt; break;
                case CombatTimelineItem.Buff: var buff = ((CombatBuffCue)item.Value).Copy(); buff.id = id; copy = buff; break;
                case CombatTimelineItem.Audio: var audio = ((CombatAudioCue)item.Value).Copy(); audio.id = id; copy = audio; break;
                case CombatTimelineItem.Effect: var effect = ((CombatEffectCue)item.Value).Copy(); effect.id = id; copy = effect; break;
                case CombatTimelineItem.CameraShot: var shot = ((CombatCameraShot)item.Value).Copy(); AssignNewCameraShotIds(shot, id); copy = shot; break;
                case CombatTimelineItem.SyncMarker: var marker = ((CombatSyncMarker)item.Value).Copy(); marker.id = id; copy = marker; break;
                case CombatTimelineItem.Sustain: copy = ((CombatSustainDefinition)item.Value).Copy(); break;
                case CombatTimelineItem.Tracking: copy = ((CombatAttackTracking)item.Value).Copy(); break;
            }
            return new TimelineEntry { Kind = item.Kind, Id = copy == null || item.Id == null ? null : id, Range = item.Range, Value = copy,
                TriggerRanges = item.TriggerRanges == null ? null : new List<Vector2>(item.TriggerRanges) };
        }
        public bool CopySelectedItems()
        {
            if (SelectedCameraKeyframe != null) return BatchFailure("点击镜头区间后即可复制整段镜头。");
            var selected = SelectedItems(); if (selected.Count == 0) return BatchFailure("请选择可编辑窗口；动画、启动事件和共享跳转需单独配置。");
            var scopes = new Dictionary<string, string>(); clipboard = selected.ConvertAll(item => CopyEntry(item, scopes)); clipboardOwner = set;
            clipboardOrigin = selected.Min(item => item.Range.x); clipboardDuration = action.duration;
            LastBatchError = ""; BatchFeedback?.Invoke(""); return true;
        }
        bool BatchFailure(string reason) { LastBatchError = reason; BatchFeedback?.Invoke(reason); return false; }
        bool TryPasteTimeTransform(CombatAction target, float startTime, bool preserveTimes, out float scale, out float delta)
        {
            scale = 1; delta = 0;
            if (!CombatValidation.Finite(target.duration) || target.duration <= 0)
                return BatchFailure("目标动作时长无效：请先设置大于零的动作时长。");
            if (clipboard.Exists(item => !CombatValidation.Finite(item.Range.x) || !CombatValidation.Finite(item.Range.y) ||
                item.Range.x < 0 || item.Range.y < item.Range.x))
                return BatchFailure("复制的时间范围无效：请先检查来源配置。");
            float padding = Mathf.Min(Frame, target.duration);
            float maximum = clipboard.Max(item => item.Range.y + (item.Kind == CombatTimelineItem.Audio ? padding : 0));
            float anchor = preserveTimes ? 0 : Mathf.Clamp(Snap(startTime), 0, target.duration);
            delta = preserveTimes ? 0 : anchor - clipboardOrigin;
            if (maximum + delta <= target.duration) return true;

            // Resize the group with one transform, including migrated hit-rule ranges.
            // Do not snap individual results: doing so can collapse short windows.
            foreach (var item in clipboard)
                if (item.Value is CombatWindow window)
                    for (int i = 0; i < (window.effectRules?.Count ?? 0) && i < (item.TriggerRanges?.Count ?? 0); i++)
                        if (window.effectRules[i]?.useTriggerRange == true)
                            maximum = Mathf.Max(maximum, item.TriggerRanges[i].y);
            if (preserveTimes)
            {
                if (!CombatValidation.Finite(clipboardDuration) || clipboardDuration <= 0)
                    return BatchFailure("来源动作时长无效：请重新复制有效动作中的配置。");
                scale = Mathf.Min(1, target.duration / clipboardDuration, target.duration / maximum);
            }
            else
            {
                // At the final frame, leave a frame of space rather than creating a zero-length window.
                if (anchor >= target.duration) anchor = Mathf.Max(0, target.duration - padding);
                scale = Mathf.Min(1, (target.duration - anchor) / (maximum - clipboardOrigin));
                delta = anchor - clipboardOrigin * scale;
            }
            return CombatValidation.Finite(scale) && scale > 0 || BatchFailure("复制的时间范围无效：请先检查来源配置。");
        }
        static Vector2 PasteRange(TimelineEntry item, float scale, float delta, float duration)
            => new Vector2(Mathf.Clamp(item.Range.x * scale + delta, 0, duration), Mathf.Clamp(item.Range.y * scale + delta, 0, duration));
        static bool EntryIsPoint(TimelineEntry item) => item.Kind == CombatTimelineItem.Audio || item.Kind == CombatTimelineItem.SyncMarker ||
            item.Kind == CombatTimelineItem.ComboRecordPoint || item.Kind == CombatTimelineItem.Buff && BuffIsPoint(item.Value as CombatBuffCue);
        public bool PasteSelectedItems(CombatAction target, float startTime, bool preserveTimes = false)
        {
            if (!set || target == null || set.actions?.Contains(target) != true || clipboard == null || clipboard.Count == 0 || clipboardOwner != set) return BatchFailure("请先复制当前动作集中的时间轴配置。");
            if (float.IsNaN(startTime) || float.IsInfinity(startTime)) return false;
            if (!TryPasteTimeTransform(target, startTime, preserveTimes, out float scale, out float delta)) return false;
            if (clipboard.Exists(item => { var range = PasteRange(item, scale, delta, target.duration);
                return !EntryIsPoint(item) && range.y <= range.x || item.Kind == CombatTimelineItem.Audio && range.x >= target.duration; }))
                return BatchFailure("粘贴后的时间范围无效：请检查来源配置。");
            if (!CanMoveEntryRanges(clipboard, delta, target.duration, scale)) return false;
            if (clipboard.Exists(item => item.Kind == CombatTimelineItem.Sustain) && target.sustain?.enabled == true ||
                clipboard.Exists(item => item.Kind == CombatTimelineItem.Tracking) && target.tracking?.enabled == true ||
                clipboard.Exists(item => item.Kind == CombatTimelineItem.ComboRecordPoint) && (string.IsNullOrEmpty(target.comboGroupId) || target.comboRecordMode == CombatComboRecordMode.TimelinePoint) ||
                clipboard.Exists(item => item.Kind == CombatTimelineItem.ComboResumeWindow) && target.comboResumePolicy != CombatComboResumePolicy.Disabled &&
                    (target.comboResumePolicy == CombatComboResumePolicy.Window || target.allowComboResume))
                return BatchFailure("目标动作已有对应追踪、维持段或连招窗口，或尚未加入连招组；请先处理冲突。");
            var scopes = new Dictionary<string, string>(); var copies = clipboard.ConvertAll(item => CopyEntry(item, scopes));
            Mutate("粘贴时间轴配置", () =>
            {
                foreach (var item in copies)
                {
                    switch (item.Kind)
                    {
                        case CombatTimelineItem.Window: (target.windows = target.windows ?? new List<CombatWindow>()).Add((CombatWindow)item.Value); break;
                        case CombatTimelineItem.Transition: (target.transitions = target.transitions ?? new List<ActionTransition>()).Add((ActionTransition)item.Value); break;
                        case CombatTimelineItem.InterruptWindow: (target.interruptWindows = target.interruptWindows ?? new List<CombatInterruptWindow>()).Add((CombatInterruptWindow)item.Value); break;
                        case CombatTimelineItem.Buff: (target.buffCues = target.buffCues ?? new List<CombatBuffCue>()).Add((CombatBuffCue)item.Value); break;
                        case CombatTimelineItem.Audio: (target.audioCues = target.audioCues ?? new List<CombatAudioCue>()).Add((CombatAudioCue)item.Value); break;
                        case CombatTimelineItem.Effect: (target.effectCues = target.effectCues ?? new List<CombatEffectCue>()).Add((CombatEffectCue)item.Value); break;
                        case CombatTimelineItem.CameraShot: (target.cameraShots ??= new List<CombatCameraShot>()).Add((CombatCameraShot)item.Value); break;
                        case CombatTimelineItem.SyncMarker: (target.syncMarkers = target.syncMarkers ?? new List<CombatSyncMarker>()).Add((CombatSyncMarker)item.Value); break;
                        case CombatTimelineItem.Sustain: target.sustain = (CombatSustainDefinition)item.Value; break;
                        case CombatTimelineItem.Tracking: target.tracking = (CombatAttackTracking)item.Value; break;
                        case CombatTimelineItem.ComboRecordPoint: target.comboRecordMode = CombatComboRecordMode.TimelinePoint; break;
                        case CombatTimelineItem.ComboResumeWindow: target.comboResumePolicy = CombatComboResumePolicy.Window; target.allowComboResume = true; break;
                    }
                    SetEntryRange(target, item, PasteRange(item, scale, delta, target.duration), scale);
                }
            });
            if (target == action)
            {
                multiSelection.Clear(); foreach (var item in copies) multiSelection.Add(item.Key); SetPrimaryFromSelection();
                preserveWorkspaceSelection = true;
                try { RevealSelection(); SelectionChanged?.Invoke(); } finally { preserveWorkspaceSelection = false; }
            }
            LastBatchError = ""; BatchFeedback?.Invoke(""); return true;
        }
        void DeleteWorkspaceSelection()
        {
            var items = SelectedItems(); if (items.Count == 0) return;
            Mutate("删除所选时间轴配置", () =>
            {
                foreach (var item in items)
                {
                    switch (item.Kind)
                    {
                        case CombatTimelineItem.Window: action.windows.Remove((CombatWindow)item.Value); break;
                        case CombatTimelineItem.Transition: action.transitions.Remove((ActionTransition)item.Value); break;
                        case CombatTimelineItem.InterruptWindow: action.interruptWindows.Remove((CombatInterruptWindow)item.Value); break;
                        case CombatTimelineItem.Buff: action.buffCues.Remove((CombatBuffCue)item.Value); break;
                        case CombatTimelineItem.Audio: action.audioCues.Remove((CombatAudioCue)item.Value); break;
                        case CombatTimelineItem.Effect: action.effectCues.Remove((CombatEffectCue)item.Value); break;
                        case CombatTimelineItem.CameraShot: action.cameraShots.Remove((CombatCameraShot)item.Value); break;
                        case CombatTimelineItem.SyncMarker: action.syncMarkers.Remove((CombatSyncMarker)item.Value); break;
                        case CombatTimelineItem.Sustain: action.sustain.enabled = false; break;
                        case CombatTimelineItem.Tracking: action.tracking.enabled = false; break;
                        case CombatTimelineItem.ComboRecordPoint: action.comboRecordMode = CombatComboRecordMode.Started; break;
                        case CombatTimelineItem.ComboResumeWindow: action.comboResumePolicy = CombatComboResumePolicy.Disabled; action.allowComboResume = false; break;
                    }
                }
                multiSelection.Clear(); track = CombatTimelineItem.Action; trackId = null;
            });
        }
    }
}
