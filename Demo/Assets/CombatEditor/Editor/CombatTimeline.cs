using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public enum CombatTimelineItem { Action, Animation, Window, Transition, SyncMarker, Sustain, ComboRecordPoint, ComboResumeWindow, InterruptWindow, Buff, Activation, Audio, Effect, Tracking, CameraShot }

    public sealed partial class CombatTimeline : VisualElement
    {
        const float Left = 105, Row = 28, Top = 24;
        readonly VisualElement canvas;
        readonly ScrollView scroll;
        IVisualElementScheduledItem revealTask;
        bool revealPending;
        CombatActionSet set;
        CombatAction action;
        CombatTimelineItem track;
        string trackId;
        string buffBranchId;
        readonly List<BuffBranchEntry> buffBranchEntries = new List<BuffBranchEntry>();
        float cursor, downX, originalStart, originalEnd, axisDuration, originalClipStart;
        int dragMode, pointer = -1, undoGroup = -1;
        bool dragging, undoStarted;
        readonly List<Vector2> originalWindows = new List<Vector2>();
        readonly List<Vector2> originalTransitions = new List<Vector2>();
        readonly List<Vector2> originalInterruptWindows = new List<Vector2>();
        readonly List<Vector2> originalBuffs = new List<Vector2>();
        readonly List<float> originalAudioTimes = new List<float>();
        readonly List<Vector2> originalEffects = new List<Vector2>();
        readonly Dictionary<string, int> originalEffectLanes = new Dictionary<string, int>();
        readonly List<Vector2> originalTrackingRanges = new List<Vector2>();
        readonly Dictionary<string, int> originalTrackingLanes = new Dictionary<string, int>();
        readonly List<float> originalMarkers = new List<float>();
        Vector2 originalSustain, originalResume;
        float originalRecord;
        public event Action<float> Scrubbed;
        public event Action Changed;
        public event Action SelectionChanged;
        public CombatTimelineItem SelectionKind => track;
        public string SelectionId => trackId;
        CombatComboGroup ActionComboGroup => CombatComboRules.FindGroup(set, action?.comboGroupId);
        List<ActionTransition> EffectiveTransitions => CombatComboRules.EffectiveTransitions(action, ActionComboGroup).FindAll(item => item != null);
        List<CombatInterruptWindow> InterruptWindows => action?.interruptWindows?.FindAll(item => item != null) ?? new List<CombatInterruptWindow>();
        List<CombatBuffCue> Buffs => action?.buffCues?.FindAll(item => item != null) ?? new List<CombatBuffCue>();
        List<CombatAudioCue> Audios => action?.audioCues?.FindAll(item => item != null) ?? new List<CombatAudioCue>();
        List<CombatEffectCue> Effects => action?.effectCues?.FindAll(item => item != null) ?? new List<CombatEffectCue>();
        List<CombatAttackTracking> TrackingWindows => action?.trackingWindows?.FindAll(item => item?.enabled == true) ?? new List<CombatAttackTracking>();
        public CombatBuffBranch SelectedBuffBranch => FindBuffBranch(track, trackId, buffBranchId);
        public CombatWindow SelectedWindow => action?.windows?.Find(item => item != null && item.id == trackId);
        public CombatInterruptWindow SelectedInterruptWindow => action?.interruptWindows?.Find(item => item != null && item.id == trackId);
        public CombatBuffCue SelectedBuff => action?.buffCues?.Find(item => item != null && item.id == trackId);
        public CombatAudioCue SelectedAudio => action?.audioCues?.Find(item => item != null && item.id == trackId);
        public CombatEffectCue SelectedEffect => action?.effectCues?.Find(item => item != null && item.id == trackId);
        public CombatAttackTracking SelectedTracking => action?.trackingWindows?.Find(item => item?.enabled == true && item.id == trackId);
        static bool BuffIsPoint(CombatBuffCue buff) => buff != null && (buff.mode == CombatBuffCueMode.PointTimed || buff.mode == CombatBuffCueMode.ActionStart);
        static string BuffTrackLabel(CombatBuffCue buff)
        {
            string timing = buff.mode == CombatBuffCueMode.ActionStart ? "启动" : buff.mode == CombatBuffCueMode.PointTimed ? "时间点" : "按键";
            string trigger = timing + CombatAbilityGUI.BuffCueOperationLabel(buff.TriggerResult);
            string name = buff.displayName?.Trim() ?? "";
            string[] prefixes = buff.mode == CombatBuffCueMode.ActionStart
                ? new[] { "动作启动时施加", "动作启动时触发", trigger, "启动施加", "动作启动" }
                : new[] { trigger, timing + "施加" };
            foreach (string prefix in prefixes)
            {
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                string remainder = name.Substring(prefix.Length);
                if (remainder.Length > 0 && remainder[0] != '：' && remainder[0] != ':' && remainder[0] != '·' && !char.IsWhiteSpace(remainder[0])) continue;
                name = remainder.TrimStart(' ', '\t', '：', ':', '·');
                break;
            }
            return string.IsNullOrWhiteSpace(name) ? trigger : trigger + " · " + name;
        }
        public bool SelectedBuffIsPoint => track == CombatTimelineItem.Buff && BuffIsPoint(SelectedBuff);
        public bool SelectedTransitionIsPoint => track == CombatTimelineItem.Transition && SelectedTransition?.IsAutomatic == true;
        public bool SelectedBuffIsStart => track == CombatTimelineItem.Buff && SelectedBuff?.mode == CombatBuffCueMode.ActionStart;
        public ActionTransition SelectedTransition => action?.transitions?.Find(item => item != null && item.id == trackId)
            ?? EffectiveTransitions.Find(item => item.id == trackId);
        public bool SelectedTransitionIsInherited => track == CombatTimelineItem.Transition && !string.IsNullOrEmpty(SelectedTransition?.inheritedComboGroupId);
        public CombatComboGroup SelectedTransitionGroup => SelectedTransitionIsInherited
            ? CombatComboRules.FindGroup(set, SelectedTransition.inheritedComboGroupId) : null;
        public ActionTransition SelectedTransitionSource => SelectedTransitionIsInherited
            ? SelectedTransitionGroup?.sharedTransitions?.Find(item => item != null && item.id == trackId) : SelectedTransition;
        public bool SelectedTransitionOverridesShared => track == CombatTimelineItem.Transition && !SelectedTransitionIsInherited &&
            ActionComboGroup?.sharedTransitions?.Exists(item => item != null && item.id == trackId) == true;
        public CombatSyncMarker SelectedSyncMarker => action?.syncMarkers?.Find(item => item != null && item.id == trackId);
        public bool SelectSustain() => SelectBehavior(CombatTimelineItem.Sustain, HasSustain);
        public bool SelectTracking(string id = null)
        {
            id ??= action?.trackingWindows?.Find(item => item?.enabled == true)?.id;
            return id != null && SelectItem(CombatTimelineItem.Tracking, id);
        }
        public bool AddTrackingAtCursor()
        {
            if (!set || action == null) return false;
            AddTracking(cursor); return true;
        }
        public bool SelectActivation() => SelectBehavior(CombatTimelineItem.Activation, HasActivation);
        public bool AddActivation()
        {
            if (!set || action == null) return false;
            var identity = BoundAbility;
            if(action.skill?.enabled != true)
                Mutate("添加动作启动配置", () =>
                {
                    action.skill = action.skill ?? new CombatActionSkill();
                    action.skill.costs=action.skill.costs??new List<CombatAbilityCost>();
                    action.skill.enabled = true;
                    if (identity != null) action.skill.abilityId = identity.id;
                    track = CombatTimelineItem.Activation; trackId = null;
                });
            else SelectActivation();
            return true;
        }
        public bool RemoveActivation()
        {
            if (!set || action?.skill?.enabled != true) return false;
            Mutate("删除启动配置", () =>
            {
                action.skill = new CombatActionSkill();
                track = CombatTimelineItem.Action;
                trackId = null;
            });
            return true;
        }
        public bool SelectComboRecordPoint() => SelectBehavior(CombatTimelineItem.ComboRecordPoint, HasRecord);
        public bool SelectComboResumeWindow() => SelectBehavior(CombatTimelineItem.ComboResumeWindow, HasResume);
        bool SelectBehavior(CombatTimelineItem kind, bool available)
        {
            if (!available) return false;
            EndDrag(); track = kind; trackId = null; canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke(); return true;
        }
        public void RevealSelection()
        {
            SyncPrimarySelection();
            RevealTimeSelection();
            revealPending = SelectionRow() >= 0;
            if (!revealPending) { revealTask?.Pause(); return; }
            RevealSelectionNow();
        }
        void RevealAfterGeometryChange()
        {
            // Resizing only reveals the existing selection. Rebuilding labels or synchronizing
            // selection here would trigger another layout and discard a multi-selection.
            revealPending = SelectionRow() >= 0;
            RevealSelectionNow();
        }
        int SelectionRow()
        {
            if (buffBranchId != null)
            {
                int index = buffBranchEntries.FindIndex(IsSelectedBranch);
                if (index >= 0) return BaseRowCount + index;
            }
            int row = track == CombatTimelineItem.Tracking ? TrackingRow(trackId) : track == CombatTimelineItem.Sustain ? SustainRow : track == CombatTimelineItem.ComboRecordPoint ? RecordRow : track == CombatTimelineItem.ComboResumeWindow ? ResumeRow : -1;
            if (track == CombatTimelineItem.Transition) { int index = EffectiveTransitions.FindIndex(item => item.id == trackId); if (index >= 0) row = FirstTransitionRow + index; }
            else if (track == CombatTimelineItem.InterruptWindow) { int index = InterruptWindows.FindIndex(item => item.id == trackId); if (index >= 0) row = FirstInterruptRow + index; }
            else if (track == CombatTimelineItem.Buff) { int index = Buffs.FindIndex(item => item.id == trackId); if (index >= 0) row = FirstBuffRow + index; }
            else if (track == CombatTimelineItem.Audio && SelectedAudio != null) row = AudioRow;
            else if (track == CombatTimelineItem.Effect && SelectedEffect != null) row = EffectRow(trackId);
            else if (track == CombatTimelineItem.CameraShot) row = CameraShotRow(trackId);
            else if (track == CombatTimelineItem.Window && SelectedWindow != null) row = WindowRow(SelectedWindow.kind);
            else if (track == CombatTimelineItem.SyncMarker) row = SyncRow;
            else if (track == CombatTimelineItem.Animation) row = 0;
            else if (track == CombatTimelineItem.Activation) row = ActivationRow;
            return row;
        }
        void ScheduleReveal()
        {
            if (revealTask?.isActive == true) return;
            revealTask = schedule.Execute(() => { revealTask = null; RevealSelectionNow(); });
        }
        void RevealSelectionNow()
        {
            if (!revealPending) return;
            int row = VisibleRow(SelectionRow());
            if (row < 0) { revealPending = false; return; }
            float height = scroll.contentViewport.contentRect.height;
            if (panel == null || resolvedStyle.display == DisplayStyle.None || float.IsNaN(height) || height <= 1) return;
            // Scroll to the whole painted lane, not the absolute-positioned label's transient bounds.
            // Labels are rebuilt during authoring and can still have zero height before the next layout.
            float origin = scroll.contentContainer.WorldToLocal(canvas.LocalToWorld(Vector2.zero)).y;
            float top = origin + Top + row * Row - 4, bottom = origin + Top + (row + 1) * Row + 4;
            if (buffBranchId == null && buffBranchEntries.Count > 0 && height >= 2 * Row + 8)
                bottom += Row;
            float maximum = Mathf.Max(0, scroll.contentContainer.layout.height - height);
            if (float.IsNaN(origin) || float.IsNaN(maximum)) return;
            float offset = scroll.scrollOffset.y, next = offset;
            if (bottom > offset + height) next = bottom - height;
            if (top < next) next = top;
            next = Mathf.Clamp(next, 0, maximum);
            // ScrollView updates its scroller limits after layout. A selection can arrive earlier.
            if (next > scroll.verticalScroller.highValue + .5f) { ScheduleReveal(); return; }
            revealPending = false;
            if (Mathf.Abs(next - offset) > .01f) scroll.scrollOffset = new Vector2(scroll.scrollOffset.x, next);
        }
        bool HasSustain => action?.sustain?.enabled == true;
        bool HasRecord => action != null && !string.IsNullOrEmpty(action.comboGroupId) && action.comboRecordMode == CombatComboRecordMode.TimelinePoint;
        bool HasResume => action != null && action.comboResumePolicy != CombatComboResumePolicy.Disabled &&
            action.comboResumePolicy == CombatComboResumePolicy.Window;
        bool HasSyncMarkers => action?.syncMarkers?.Exists(item => item != null) == true;
        CombatAbilityDefinition BoundAbility => action == null ? null : set?.abilityLibrary?.abilities?.Find(item => item != null && item.actionId == action.id);
        public bool HasActivation => action?.skill?.enabled == true;
        public string ActivationTitle => "启动配置";
        int ActivationRow => HasActivation ? 1 : -1;
        int FirstWindowRow => 1 + (HasActivation ? 1 : 0);
        bool HasWindowTrack(CombatWindowKind kind) => kind == CombatWindowKind.Hit || action?.windows?.Exists(item => item != null && item.kind == kind) == true;
        int WindowRow(CombatWindowKind kind)
        {
            int row = FirstWindowRow;
            for (int i = 0; i < CombatText.WindowNames.Length; i++)
            {
                var candidate = CombatText.WindowKinds[i];
                if (!HasWindowTrack(candidate)) continue;
                if (candidate == kind) return row;
                row++;
            }
            return -1;
        }
        int WindowRowCount
        {
            get { int count = 0; for (int i = 0; i < CombatText.WindowNames.Length; i++) if (HasWindowTrack(CombatText.WindowKinds[i])) count++; return count; }
        }
        int AudioRow => FirstWindowRow + WindowRowCount;
        int FirstEffectRow => AudioRow + 1;
        int[] EffectLanes(List<CombatEffectCue> effects) => PackLanes(effects, cue => cue.id, cue => cue.start, cue => cue.end,
            CombatTimelineItem.Effect, originalEffectLanes);
        int[] PackLanes<T>(List<T> items, Func<T, string> idOf, Func<T, float> startOf, Func<T, float> endOf,
            CombatTimelineItem kind, Dictionary<string, int> originalLanes)
        {
            if (items.Count == 0) return Array.Empty<int>();
            // Keep the dragged bar under the pointer; repack lanes once the gesture finishes.
            var lanes = new int[items.Count];
            if (dragging && (track == kind || batchDragging))
            {
                for (int i = 0; i < items.Count; i++)
                {
                    string id = idOf(items[i]);
                    if (id != null && originalLanes.TryGetValue(id, out int lane)) lanes[i] = lane;
                }
                return lanes;
            }
            var order = new List<int>();
            for (int i = 0; i < items.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                int time = startOf(items[a]).CompareTo(startOf(items[b]));
                return time != 0 ? time : a.CompareTo(b);
            });
            var ends = new List<float>();
            foreach (int index in order)
            {
                float start = startOf(items[index]), end = endOf(items[index]);
                int lane = ends.FindIndex(previousEnd => previousEnd <= start);
                if (lane < 0) { lane = ends.Count; ends.Add(end); }
                else ends[lane] = end;
                lanes[index] = lane;
            }
            return lanes;
        }
        int EffectRowCount => Mathf.Max(1, LaneCount(EffectLanes(Effects)));
        int EffectRow(string id)
        {
            var effects=Effects;int index=effects.FindIndex(item=>item.id==id);
            return index<0?-1:FirstEffectRow+EffectLanes(effects)[index];
        }
        int FirstBuffRow => FirstCameraShotRow + CameraShotRowCount;
        int BuffRowCount => Buffs.Count;
        int SyncRow => HasSyncMarkers ? FirstBuffRow + BuffRowCount : -1;
        int FirstTransitionRow => FirstBuffRow + BuffRowCount + (HasSyncMarkers ? 1 : 0);
        int FirstInterruptRow => FirstTransitionRow + EffectiveTransitions.Count;
        int BehaviorRow => FirstInterruptRow + InterruptWindows.Count;
        int FirstTrackingRow => BehaviorRow;
        int TrackingRowCount => LaneCount(TrackingLanes(TrackingWindows));
        int[] TrackingLanes(List<CombatAttackTracking> windows) => PackLanes(windows, item => item.id, item => item.start, item => item.end,
            CombatTimelineItem.Tracking, originalTrackingLanes);
        int TrackingRow(string id)
        {
            var windows = TrackingWindows;
            int index = windows.FindIndex(item => item.id == id);
            return index < 0 ? -1 : FirstTrackingRow + TrackingLanes(windows)[index];
        }
        int SustainRow => FirstTrackingRow + TrackingRowCount;
        int RecordRow => SustainRow + (HasSustain ? 1 : 0);
        int ResumeRow => RecordRow + (HasRecord ? 1 : 0);
        int BaseRowCount => ResumeRow + (HasResume ? 1 : 0);
        public bool SelectTransition(string id)
        {
            if (action == null || !EffectiveTransitions.Exists(item => item.id == id)) return false;
            EndDrag(); track = CombatTimelineItem.Transition; trackId = id;
            canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke(); return true;
        }
        public bool SelectWindow(string id)
        {
            if (action?.windows?.Find(item => item != null && item.id == id) == null) return false;
            EndDrag(); buffBranchId = null; track = CombatTimelineItem.Window; trackId = id;
            canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke(); return true;
        }
        public bool SelectInterruptWindow(string id)
        {
            if (action?.interruptWindows?.Find(item => item != null && item.id == id) == null) return false;
            EndDrag(); track = CombatTimelineItem.InterruptWindow; trackId = id;
            canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke(); return true;
        }
        public bool SelectBuff(string id)
        {
            if (action?.buffCues?.Find(item => item != null && item.id == id) == null) return false;
            EndDrag(); track = CombatTimelineItem.Buff; trackId = id;
            canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke(); return true;
        }
        public bool AddBuffAtCursor(CombatBuffCueMode mode)
        {
            if (!set || action == null || !CanCreateBuff(mode)) return false;
            AddBuff(mode, cursor); return true;
        }
        public bool SelectAudio(string id)
        {
            if(action?.audioCues?.Find(item=>item!=null&&item.id==id)==null)return false;
            EndDrag();buffBranchId=null;track=CombatTimelineItem.Audio;trackId=id;
            canvas.MarkDirtyRepaint();RevealSelection();SelectionChanged?.Invoke();return true;
        }
        public bool SelectEffect(string id)
        {
            if(action?.effectCues?.Find(item=>item!=null&&item.id==id)==null)return false;
            EndDrag();buffBranchId=null;track=CombatTimelineItem.Effect;trackId=id;
            canvas.MarkDirtyRepaint();RevealSelection();SelectionChanged?.Invoke();return true;
        }
        public bool AddHitAtCursor(){if(!set||action==null)return false;AddWindow(CombatWindowKind.Hit,cursor);return true;}
        public bool AddAudioAtCursor(){if(!set||action==null)return false;AddAudio(cursor);return true;}
        public bool AddEffectAtCursor(){if(!set||action==null)return false;AddEffect(cursor);return true;}
        public bool SelectSyncMarker(string id)
        {
            if (action?.syncMarkers?.Find(item => item != null && item.id == id) == null) return false;
            EndDrag(); track = CombatTimelineItem.SyncMarker; trackId = id;
            canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke(); return true;
        }
        public bool AddTransitionAtCursor()
        {
            if (!set || action == null) return false;
            AddTransition(cursor); return true;
        }
        public bool AddInterruptWindowAtCursor()
        {
            if (!set || action == null) return false;
            AddInterruptWindow(cursor); return true;
        }
        public Vector2 SelectedRange => track == CombatTimelineItem.Animation && action != null
            ? new Vector2(action.clipStart, action.clipStart + action.duration)
            : track == CombatTimelineItem.Window && SelectedWindow != null ? new Vector2(SelectedWindow.start, SelectedWindow.end)
            : track == CombatTimelineItem.Transition && SelectedTransition != null ? new Vector2(SelectedTransition.start, SelectedTransition.ExecutionEnd)
            : track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow != null ? new Vector2(SelectedInterruptWindow.start, SelectedInterruptWindow.end)
            : track == CombatTimelineItem.Buff && SelectedBuff != null ? new Vector2(SelectedBuff.start, SelectedBuffIsPoint ? SelectedBuff.start : SelectedBuff.end)
            : track == CombatTimelineItem.Audio && SelectedAudio != null ? Vector2.one * SelectedAudio.start
            : track == CombatTimelineItem.Effect && SelectedEffect != null ? new Vector2(SelectedEffect.start, SelectedEffect.end)
            : track == CombatTimelineItem.CameraShot ? SelectedCameraRange
            : track == CombatTimelineItem.SyncMarker && SelectedSyncMarker != null ? new Vector2(SelectedSyncMarker.time, SelectedSyncMarker.time)
            : track == CombatTimelineItem.Sustain && HasSustain ? new Vector2(action.sustain.start, action.sustain.end)
            : track == CombatTimelineItem.Tracking && SelectedTracking != null ? new Vector2(SelectedTracking.start, SelectedTracking.end)
            : track == CombatTimelineItem.ComboRecordPoint && HasRecord ? new Vector2(action.comboRecordTime, action.comboRecordTime)
            : track == CombatTimelineItem.ComboResumeWindow && HasResume ? new Vector2(action.comboResumeStart, action.comboResumeEnd) : Vector2.zero;
        public CombatTimeline()
        {
            style.flexGrow = 1; style.minHeight = 130;
            BuildWorkspaceTools();
            scroll = new ScrollView(ScrollViewMode.Vertical) { name = "时间轴滚动区" };
            scroll.style.flexGrow = 1; Add(scroll);
            scroll.RegisterCallback<GeometryChangedEvent>(_ => RevealAfterGeometryChange());
            scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(_ => RevealAfterGeometryChange());
            scroll.contentContainer.RegisterCallback<GeometryChangedEvent>(_ => RevealAfterGeometryChange());
            canvas = new VisualElement { name = "时间轴画布" };
            canvas.style.flexShrink = 0; canvas.style.backgroundColor = new Color(.09f, .105f, .13f);
            scroll.Add(canvas);
            canvas.generateVisualContent += Draw;
            canvas.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                if (Mathf.Abs(evt.newRect.width - evt.oldRect.width) > .01f) UpdateLabels();
                RevealAfterGeometryChange();
            });
            canvas.RegisterCallback<PointerDownEvent>(Down);
            canvas.RegisterCallback<PointerMoveEvent>(Move);
            canvas.RegisterCallback<PointerLeaveEvent>(_ => canvas.tooltip = "");
            canvas.RegisterCallback<PointerUpEvent>(_ => { EndDrag(); EndMarquee(); });
            canvas.RegisterCallback<PointerCaptureOutEvent>(_ => { EndDrag(); EndMarquee(); });
            canvas.RegisterCallback<PointerCancelEvent>(_ => { EndDrag(); EndMarquee(); });
            ConfigureWorkspaceGestures();
            scroll.contentViewport.AddManipulator(new ContextualMenuManipulator(evt =>
                PopulateContextMenu(evt.menu, canvas.WorldToLocal(evt.mousePosition))));
            canvas.focusable = true;
            canvas.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace)
                { if (SelectionCount > 1) DeleteWorkspaceSelection(); else DeleteSelection(); evt.StopPropagation(); }
                else if (evt.actionKey && evt.keyCode == KeyCode.C) { CopySelectedItems(); evt.StopPropagation(); }
                else if (evt.actionKey && evt.keyCode == KeyCode.V) { PasteSelectedItems(action, cursor); evt.StopPropagation(); }
                else if (evt.keyCode == KeyCode.Escape) { ClearSelection(); evt.StopPropagation(); }
            });
            RegisterCallback<AttachToPanelEvent>(_ => { if (revealPending) RevealSelectionNow(); });
            RegisterCallback<DetachFromPanelEvent>(_ => { EndDrag(); revealTask?.Pause(); });
            var hint = new Label("滚轮上下滚动 · Ctrl＋滚轮缩放 · 右键平移／添加 · Shift 多选 · Ctrl+C／V 复制粘贴 · Delete 删除") { name = "时间轴操作提示" };
            hint.style.whiteSpace = WhiteSpace.Normal; hint.style.fontSize = 11; hint.style.flexShrink = 0; Add(hint);
        }
        public void Bind(CombatActionSet value, CombatAction definition)
        {
            EndDrag();
            var previousTrack = track; string previousId = trackId;
            string previousCameraKey = cameraKeyframeId, previousBranch = buffBranchId;
            if (action?.id != definition?.id || set != value) { buffBranchId = null; track = CombatTimelineItem.Action; trackId = null; ResetWorkspaceSelection(); }
            set = value; action = definition;
            ValidateWorkspaceSelection(); ClampView();
            if (track == CombatTimelineItem.Window && SelectedWindow == null || track == CombatTimelineItem.Transition && SelectedTransition == null ||
                track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow == null ||
                track == CombatTimelineItem.Buff && SelectedBuff == null ||
                track == CombatTimelineItem.Audio && SelectedAudio == null || track == CombatTimelineItem.Effect && SelectedEffect == null ||
                track == CombatTimelineItem.CameraShot && SelectedCameraShot == null ||
                track == CombatTimelineItem.Activation && !HasActivation ||
                track == CombatTimelineItem.SyncMarker && SelectedSyncMarker == null ||
                track == CombatTimelineItem.Sustain && !HasSustain || track == CombatTimelineItem.Tracking && SelectedTracking == null || track == CombatTimelineItem.ComboRecordPoint && !HasRecord ||
                track == CombatTimelineItem.ComboResumeWindow && !HasResume)
            { track = CombatTimelineItem.Action; trackId = null; }
            UpdateLabels(); canvas.MarkDirtyRepaint();
            if (previousTrack != track || previousId != trackId || previousCameraKey != cameraKeyframeId || previousBranch != buffBranchId) SelectionChanged?.Invoke();
        }
        float Frame => 1f / Mathf.Max(1, set ? set.authoringFps : 60);
        float RangeFrame => Mathf.Min(Frame, Mathf.Max(0, action?.duration ?? Frame));
        float AudioTime(float time) => Mathf.Clamp(Snap(time), 0, Mathf.Max(0, action.duration - RangeFrame));
        float Duration => dragging ? axisDuration : Mathf.Max(Frame, action?.duration ?? 1);
        float Width => Mathf.Max(1, canvas.contentRect.width - Left - 12);
        int Ticks => Mathf.Clamp(Mathf.FloorToInt(Width / 60), 2, 8);
        float X(float time) => Left + Width * (time - viewStart) / VisibleDuration;
        float Time(float x) => Mathf.Clamp(viewStart + (x - Left) / Width * VisibleDuration, 0, action.duration);
        float Snap(float time) => Mathf.Round(time / Frame) * Frame;
        public void SetCursor(float time) { cursor = time; canvas.MarkDirtyRepaint(); }
        void UpdateLabels()
        {
            canvas.Clear();
            CollectBuffBranchEntries();
            BuildVisibleRows();
            var transitions = EffectiveTransitions;
            int extra = transitions.Count;
            canvas.style.height = Top + Row * visibleRows.Count;
            if (action == null) return;
            for (int tick = 0; tick <= Ticks; tick++)
            {
                float time = viewStart + VisibleDuration * tick / Ticks;
                var label = new Label(FormatTime(time));
                label.style.position = Position.Absolute; label.style.left = X(time) - (tick == Ticks ? 40 : tick == 0 ? 0 : 20);
                label.style.width = 40; label.style.unityTextAlign = tick == Ticks ? TextAnchor.MiddleRight : tick == 0 ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
                label.style.top = 2; label.style.fontSize = 10; label.pickingMode = PickingMode.Ignore; canvas.Add(label);
            }
            AddRowLabel("动画／动作", 0, "动画");
            if (HasActivation)
            {
                AddRowLabel(ActivationTitle, ActivationRow, "启动配置");
                AddPointLabel(ActivationLabel(), 0, ActivationRow, identity: "启动配置");
            }
            LabelBuffBranches();
            for (int i = 0; i < CombatText.WindowNames.Length; i++)
            {
                int row = WindowRow(CombatText.WindowKinds[i]);
                if (row >= 0) AddRowLabel(CombatText.WindowNames[i], row, CombatText.WindowNames[i],
                    CombatText.WindowKinds[i] == CombatWindowKind.Hit ? (Action)(() => AddHitAtCursor()) : null);
            }
            AddRowLabel("音效", AudioRow, "音效", () => AddAudioAtCursor());
            var audios = Audios;
            for (int i = 0; i < audios.Count; i++)
            {
                var cue = audios[i];
                var atTime = audios.FindAll(item => item.start.Equals(cue.start));
                var visible = atTime.Find(item => track == CombatTimelineItem.Audio && item.id == trackId) ?? atTime[atTime.Count - 1];
                if (cue != visible) continue;
                float next = Duration;
                foreach (var other in audios) if (other.start > cue.start) next = Mathf.Min(next, other.start);
                string label = CueName(cue.name, "音效") + (atTime.Count > 1 ? " · " + atTime.Count + " 项" : "");
                AddPointLabel(label, cue.start, AudioRow, next, AudioDescription(cue), "音效-" + cue.id);
            }
            var effects = Effects; var effectLanes = EffectLanes(effects);
            for (int i = 0; i < EffectRowCount; i++) AddRowLabel(i == 0 ? "特效" : "特效 " + (i + 1), FirstEffectRow + i,
                i == 0 ? "特效" : "特效-" + (i + 1), i == 0 ? (Action)(() => AddEffectAtCursor()) : null);
            for (int i = 0; i < effects.Count; i++)
            {
                var cue = effects[i];
                AddBarLabel(CueName(cue.name, "特效"), cue.start, cue.end, FirstEffectRow + effectLanes[i], EffectDescription(cue), "特效-" + cue.id);
            }
            LabelCameraShots();
            var buffs = Buffs;
            for (int i = 0; i < buffs.Count; i++)
            {
                var buff = buffs[i]; int row = FirstBuffRow + i;
                AddRowLabel("Buff " + buff.displayName, row, "Buff-" + buff.id);
                if (BuffIsPoint(buff)) AddPointLabel(BuffTrackLabel(buff), buff.start, row);
                else AddBarLabel(BuffTrackLabel(buff), buff.start, buff.end, row);
            }
            if (HasSyncMarkers) AddRowLabel("同步标记", SyncRow, "同步标记");
            for (int i = 0; i < extra; i++)
                AddRowLabel((!string.IsNullOrEmpty(transitions[i].inheritedComboGroupId) ? "共享 " : "独立 ") + transitions[i].displayName, FirstTransitionRow + i, "跳转-" + transitions[i].id);
            var interrupts = InterruptWindows;
            for (int i = 0; i < interrupts.Count; i++)
                AddRowLabel("打断 " + interrupts[i].displayName, FirstInterruptRow + i, "打断-" + interrupts[i].id);
            if (HasSustain) { AddRowLabel("持续维持", SustainRow, "持续维持"); AddBarLabel(action.sustain.playback == CombatSustainPlayback.Loop ? "循环维持" : "保持姿态", action.sustain.start, action.sustain.end, SustainRow); }
            var trackingWindows = TrackingWindows;
            var trackingLanes = TrackingLanes(trackingWindows);
            int trackingRowCount = LaneCount(trackingLanes);
            for (int i = 0; i < trackingRowCount; i++)
                AddRowLabel(i == 0 ? "攻击追踪" : "攻击追踪 " + (i + 1), FirstTrackingRow + i,
                    i == 0 ? "攻击追踪" : "攻击追踪-" + (i + 1), i == 0 ? (Action)(() => AddTrackingAtCursor()) : null);
            for (int i = 0; i < trackingWindows.Count; i++)
            {
                var window = trackingWindows[i];
                AddBarLabel("转向／接近目标", window.start, window.end, FirstTrackingRow + trackingLanes[i]);
            }
            if (HasRecord) { AddRowLabel("连招记录点", RecordRow, "连招记录点"); AddPointLabel("记录第 " + action.comboStage + " 段", action.comboRecordTime, RecordRow); }
            if (HasResume) { AddRowLabel("恢复连招", ResumeRow, "恢复连招"); AddBarLabel("允许攻击恢复连招", action.comboResumeStart, action.comboResumeEnd, ResumeRow); }
            float trimStart = dragging && track == CombatTimelineItem.Animation ? action.clipStart - originalClipStart : 0;
            AddBarLabel(action.clip ? action.clip.name : "未指定动画", trimStart, trimStart + action.duration, 0);
            if (action.windows != null) foreach (var window in action.windows)
                if (window != null && WindowRow(window.kind) >= 0) AddBarLabel(WindowTrackLabel(window), window.start, window.end, WindowRow(window.kind), WindowDescription(window));
            if (action.syncMarkers != null)
                foreach (var marker in action.syncMarkers) if (marker != null) AddMarkerLabel(marker);
            for (int i = 0; i < extra; i++)
            {
                var edge = transitions[i];
                int row = FirstTransitionRow + i;
                if (edge.IsAutomatic) AddPointLabel(edge.displayName, edge.start, row, description: AutoTransitionDescription(edge));
                else InputBarLabels(edge.displayName, edge.start, edge.end, PreInputVisible(edge) ? edge.preInput : null, row);
            }
            for (int i = 0; i < interrupts.Count; i++)
                InputBarLabels(interrupts[i].displayName, interrupts[i].start, interrupts[i].end, interrupts[i].preInput, FirstInterruptRow + i);
        }
        void AddRowLabel(string text, int row, string identity, Action add = null, float indent = 0)
        {
            if (VisibleRow(row) < 0) return;
            var label = new Label(text) { name = "时间轴轨道-" + identity, pickingMode = PickingMode.Ignore };
            label.AddToClassList("时间轴行");
            label.style.position = Position.Absolute; label.style.left = 4 + indent; label.style.top = RowY(row) + 4;
            label.style.width = Left - indent - (add == null ? 8 : 36); label.style.fontSize = 11; label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis; label.style.whiteSpace = WhiteSpace.NoWrap;
            label.tooltip = text; canvas.Add(label);
            if (add == null) return;
            var owner = set; string actionId = action.id;
            var button = new Button(() => { if (set == owner && action?.id == actionId) { add(); canvas.Focus(); } })
            { text = "＋", name = "时间轴添加" + identity, tooltip = "在当前播放位置添加" + text };
            button.style.position = Position.Absolute; button.style.left = Left - 30; button.style.top = RowY(row) + 3;
            button.style.height = Row - 6; button.style.width = 26; button.style.fontSize = 11;
            button.style.marginLeft = button.style.marginRight = button.style.marginTop = button.style.marginBottom = 0;
            button.style.paddingLeft = button.style.paddingRight = 0;
            // Adding an item must not start a canvas scrub or drag gesture.
            button.RegisterCallback<PointerDownEvent>(evt => evt.StopPropagation());
            canvas.Add(button);
        }
        static string CueName(string name, string fallback) => string.IsNullOrWhiteSpace(name) ? fallback : name;
        string AudioDescription(CombatAudioCue cue) => "音效：" + CueName(cue.name, "未命名音效") +
            "\n" + (cue.clip ? cue.clip.name + " · 音量 " + (cue.volume * 100).ToString("0.###") + "%" : "无默认音效") +
            "\n" + TimeDescription(cue.start) + "播放 · " + (cue.repeatOnLoop ? "维持段循环时重复播放" : "每次动作只播放一次") +
            "\n拖动菱形调整播放时刻；同刻多条音效可右键选择。";
        static string EffectDescription(CombatEffectCue cue) => "特效：" + CueName(cue.name, "未命名特效") +
            "\n" + (cue.prefab ? cue.prefab.name : "无默认特效") + " · " +
            (cue.attachment == CombatEffectAttachment.Bone ? "人形骨骼挂点" : cue.attachment == CombatEffectAttachment.TransformPath ? "角色内路径挂点" : "角色根节点") +
            " · " + (cue.follow ? "跟随挂点" : "保留生成位置") +
            "\n进入区间生成，离开区间或动作结束移除。拖动两端调整时间，拖动条身移动整段。";
        string ActivationLabel()
        {
            var config = action.skill;
            int costs = config?.costs?.Count ?? 0;
            int conditions = config?.conditions?.Count ?? 0;
            float cooldown = config?.cooldown ?? 0;
            return ActivationTitle + " · " + costs + " 项消耗 · 冷却 " + cooldown.ToString("0.###") + " 秒 · " + conditions + " 项条件";
        }
        static string WindowTrackLabel(CombatWindow window)
        {
            if(window.kind != CombatWindowKind.Hit) return window.displayName;
            int effects=window.effectRules?.Count??0, damage=window.damageRules?.Count??0;
            string strength = window.attack != null && window.attack.strength != CombatAttackStrength.Light
                ? " · " + StrengthLabel(window.attack.strength) : "";
            return window.displayName + strength + (effects>0?" · Buff "+effects:"") + (damage>0?" · 强化 "+damage:"");
        }
        static string StrengthLabel(CombatAttackStrength value)
            => value == CombatAttackStrength.Light ? "轻击" : value == CombatAttackStrength.Heavy ? "重击" : value == CombatAttackStrength.Launch ? "击飞" : "无效强度";
        static string WindowDescription(CombatWindow window)
        {
            if(window.kind == CombatWindowKind.Hit)
            {
                var attack = window.attack;
                var detection = window.detection;
                string shape = detection?.shape == CombatHitShape.Capsule ? "胶囊体" : detection?.shape == CombatHitShape.Box ? "盒体" : "球体";
                return "伤害 " + window.damage.ToString("0.###") + " · " + StrengthLabel(attack?.strength ?? CombatAttackStrength.Light) +
                    " · 削韧 " + (attack?.poiseDamage ?? 0).ToString("0.###") + " · 格挡资源冲击 " + (attack?.guardDamage ?? 0).ToString("0.###") +
                    "\n" + (window.blockable ? "允许格挡" : "不可格挡") + " · " + (window.parryable ? "允许弹反" : "不可弹反") +
                    (attack?.forceGuardBreak == true ? " · 强制破防" : "") +
                    (attack?.skipHitReaction == true ? " · 跳过普通受击动作" : "") +
                    "\n" + shape + "检测" + (detection?.sweep == true ? " · 前后位置扫掠" : "") +
                    "\n点击编辑攻击设置、命中效果与打击反馈。";
            }
            var defense = window.defense;
            if(window.kind == CombatWindowKind.Block)
                return "格挡角度 " + (defense?.angle ?? 120).ToString("0.###") + "° · 承受伤害 " + ((defense?.blockedDamageMultiplier ?? 0) * 100).ToString("0.###") + "%" +
                    "\n资源消耗＝攻击的格挡资源冲击 × " + (defense?.resourceMultiplier ?? 1).ToString("0.###") + "；资源耗尽时破防。";
            if(window.kind == CombatWindowKind.Parry)
                return "弹反角度 " + (defense?.angle ?? 120).ToString("0.###") + "° · 攻击方硬直 " + (defense?.parryAttackerStun ?? .2f).ToString("0.###") + " 秒";
            if(window.kind == CombatWindowKind.SuperArmor)
            {
                string mode = defense?.armorMode == CombatArmorMode.HitCount ? "第 " + defense.armorHitLimit + " 次命中破霸" :
                    defense?.armorMode == CombatArmorMode.Poise ? "独立韧性 " + defense.armorPoise.ToString("0.###") : "无限霸体";
                return "最高承受 " + StrengthLabel(defense?.maximumStrength ?? CombatAttackStrength.Launch) + " · " + mode +
                    "\n" + (string.IsNullOrEmpty(defense?.armorBreakActionId) ? "破霸时按角色受击响应处理" : "破霸时播放指定动作") +
                    "。每次进入窗口重新计算。";
            }
            if(window.kind == CombatWindowKind.PerfectDodge)
                return "额外威胁范围 " + (defense?.perfectDodgeThreatRadius ?? 0).ToString("0.###") + " 米\n需要同时持有无敌，并处于真实攻击威胁范围；同一攻击窗口只判定一次。";
            return "";
        }
        void AddPointLabel(string text, float time, int row, float? nextTime = null, string description = null, string identity = null)
        {
            if (VisibleRow(row) < 0 || time < viewStart || time > viewStart + VisibleDuration) return;
            var label = new Label(text) { tooltip = description ?? text, pickingMode = PickingMode.Ignore };
            if (identity != null) label.name = "时间轴片段-" + identity;
            label.style.position = Position.Absolute; label.style.left = X(time) + 9; label.style.top = RowY(row) + 6;
            label.style.width = Mathf.Max(0, Mathf.Min(Left + Width, X(nextTime ?? Duration)) - X(time) - 17); label.style.fontSize = 11;
            label.style.color = new Color(.87f, .76f, .45f); label.style.overflow = Overflow.Hidden;
            label.style.textOverflow=TextOverflow.Ellipsis;label.style.whiteSpace=WhiteSpace.NoWrap;canvas.Add(label);
        }
        void AddMarkerLabel(CombatSyncMarker marker)
        {
            if (VisibleRow(SyncRow) < 0 || marker.time < viewStart || marker.time > viewStart + VisibleDuration) return;
            float next = Duration;
            foreach (var other in action.syncMarkers)
                if (other != null && other.time > marker.time) next = Mathf.Min(next, other.time);
            float width = Mathf.Min(Left + Width, X(next)) - X(marker.time) - 17;
            if (width < 25) return;
            var label = new Label(marker.displayName) { tooltip = marker.displayName + " · " + TimeDescription(marker.time) + "\n" + marker.aliases, pickingMode = PickingMode.Ignore };
            label.style.position = Position.Absolute; label.style.left = X(marker.time) + 9;
            label.style.top = RowY(SyncRow) + 6; label.style.width = width;
            label.style.height = Row - 10; label.style.fontSize = 11;
            label.style.color = new Color(.87f, .76f, .45f); label.style.overflow = Overflow.Hidden;
            label.style.textOverflow = TextOverflow.Ellipsis; canvas.Add(label);
        }
        void AddBarLabel(string text, float start, float end, int row, string description = null, string identity = null, float top = 5)
        {
            if (VisibleRow(row) < 0 || end < viewStart || start > viewStart + VisibleDuration) return;
            float left = Mathf.Max(Left, X(start)), right = Mathf.Min(Left + Width, X(end));
            float width = right - left - 14;
            if (width < 26) return;
            var label = new Label(text) { tooltip = text + "\n" + RangeDescription(start, end) + (string.IsNullOrEmpty(description) ? "" : "\n" + description), pickingMode = PickingMode.Ignore };
            if (identity != null) label.name = "时间轴片段-" + identity;
            label.style.position = Position.Absolute; label.style.left = left + 7; label.style.top = RowY(row) + top;
            label.style.width = width; label.style.height = Row - 10; label.style.fontSize = 11;
            label.style.color = Color.white; label.style.overflow = Overflow.Hidden; label.style.textOverflow = TextOverflow.Ellipsis;
            canvas.Add(label);
        }
        static Color ColorFor(CombatWindowKind kind)
        {
            var colors = new[] { new Color(.93f,.33f,.29f), new Color(.25f,.7f,.9f), new Color(.3f,.65f,.4f), new Color(.9f,.65f,.25f), new Color(.6f,.4f,.9f), new Color(.24f,.67f,.65f) };
            return (int)kind >= 0 && (int)kind < colors.Length ? colors[(int)kind] : Color.gray;
        }
        void Draw(MeshGenerationContext context)
        {
            if (action == null) return;
            var p = context.painter2D; p.lineWidth = 1;
            for (int row = 0; row <= visibleRows.Count; row++)
            {
                p.strokeColor = new Color(.2f,.23f,.28f); p.BeginPath(); p.MoveTo(new Vector2(0, Top + Row * row)); p.LineTo(new Vector2(canvas.contentRect.width, Top + Row * row)); p.Stroke();
            }
            for (int i = 0; i <= Ticks; i++)
            {
                float x = Left + Width * i / Ticks;
                p.strokeColor = new Color(.19f,.22f,.26f); p.BeginPath(); p.MoveTo(new Vector2(x, Top)); p.LineTo(new Vector2(x, canvas.contentRect.height)); p.Stroke();
            }
            float trimStart = dragging && track == CombatTimelineItem.Animation ? action.clipStart - originalClipStart : 0;
            Bar(p, trimStart, trimStart + action.duration, 0, new Color(.27f,.43f,.64f), track == CombatTimelineItem.Animation);
            if(HasActivation) Marker(p, 0, track == CombatTimelineItem.Activation, ActivationRow);
            if (action.windows != null) foreach (var window in action.windows)
                if (window != null && WindowRow(window.kind) >= 0) Bar(p, window.start, window.end, WindowRow(window.kind), ColorFor(window.kind), IsWorkspaceSelected(CombatTimelineItem.Window, window.id));
            foreach (var cue in Audios)
                if (track != CombatTimelineItem.Audio || cue.id != trackId) Marker(p, cue.start, IsWorkspaceSelected(CombatTimelineItem.Audio, cue.id), AudioRow);
            if (track == CombatTimelineItem.Audio && SelectedAudio != null) Marker(p, SelectedAudio.start, buffBranchId == null, AudioRow);
            var effects = Effects; var effectLanes = EffectLanes(effects);
            for (int i = 0; i < effects.Count; i++)
            {
                var cue = effects[i];
                Bar(p, cue.start, cue.end, FirstEffectRow + effectLanes[i], new Color(.28f,.49f,.57f), IsWorkspaceSelected(CombatTimelineItem.Effect, cue.id));
            }
            DrawCameraShots(p);
            var buffs = Buffs;
            for (int i = 0; i < buffs.Count; i++)
            {
                var buff = buffs[i]; bool selected = IsWorkspaceSelected(CombatTimelineItem.Buff, buff.id);
                if (BuffIsPoint(buff)) Marker(p, buff.start, selected, FirstBuffRow + i);
                else Bar(p, buff.start, buff.end, FirstBuffRow + i,
                    new Color(.47f,.36f,.65f), selected);
            }
            if (action.syncMarkers != null)
                foreach (var marker in action.syncMarkers) if (marker != null) Marker(p, marker.time, IsWorkspaceSelected(CombatTimelineItem.SyncMarker, marker.id), SyncRow);
            var transitions = EffectiveTransitions;
            for (int i = 0; i < transitions.Count; i++)
            {
                var edge = transitions[i];
                int row = FirstTransitionRow + i;
                var color = string.IsNullOrEmpty(edge.inheritedComboGroupId) ? new Color(.2f,.68f,.62f) : new Color(.3f,.47f,.67f);
                bool selected = IsWorkspaceSelected(CombatTimelineItem.Transition, edge.id);
                if (edge.IsAutomatic) Marker(p, edge.start, selected, row, color);
                else
                {
                    Bar(p, edge.start, edge.end, row, color, selected);
                    if (PreInputVisible(edge)) PreInputBar(p, edge.preInput, edge.start, edge.end, row, new Color(.2f,.68f,.62f), selected);
                }
            }
            var interrupts = InterruptWindows;
            for (int i = 0; i < interrupts.Count; i++)
            {
                var window = interrupts[i];
                Bar(p, window.start, window.end, FirstInterruptRow + i, new Color(.72f,.43f,.24f),
                    IsWorkspaceSelected(CombatTimelineItem.InterruptWindow, window.id));
                PreInputBar(p, window.preInput, window.start, window.end, FirstInterruptRow+i, new Color(.72f,.43f,.24f),
                    IsWorkspaceSelected(CombatTimelineItem.InterruptWindow,window.id));
            }
            if (HasSustain) Bar(p, action.sustain.start, action.sustain.end, SustainRow, new Color(.44f,.35f,.66f), IsWorkspaceSelected(CombatTimelineItem.Sustain));
            var trackingWindows = TrackingWindows;
            var trackingLanes = TrackingLanes(trackingWindows);
            for (int i = 0; i < trackingWindows.Count; i++)
            {
                var window = trackingWindows[i];
                Bar(p, window.start, window.end, FirstTrackingRow + trackingLanes[i], new Color(.28f,.5f,.42f),
                    IsWorkspaceSelected(CombatTimelineItem.Tracking, window.id));
            }
            if (HasRecord) Marker(p, action.comboRecordTime, IsWorkspaceSelected(CombatTimelineItem.ComboRecordPoint), RecordRow);
            if (HasResume) Bar(p, action.comboResumeStart, action.comboResumeEnd, ResumeRow, new Color(.45f,.39f,.20f), IsWorkspaceSelected(CombatTimelineItem.ComboResumeWindow));
            if (cursor >= viewStart && cursor <= viewStart + VisibleDuration)
            { p.strokeColor = Color.white; p.lineWidth = 2; p.BeginPath(); p.MoveTo(new Vector2(X(cursor), 0)); p.LineTo(new Vector2(X(cursor), canvas.contentRect.height)); p.Stroke(); }
            DrawBuffBranches(p);
            DrawMarquee(p);
        }
        void Marker(Painter2D p, float time, bool selected, int row, Color? color = null)
        {
            if (VisibleRow(row) < 0 || time < viewStart || time > viewStart + VisibleDuration) return;
            float x = X(time), y = RowY(row) + Row * .5f;
            p.strokeColor = selected ? Color.white : color ?? new Color(.87f, .76f, .45f); p.lineWidth = selected ? 2 : 1;
            p.BeginPath(); p.MoveTo(new Vector2(x, y - 10)); p.LineTo(new Vector2(x, y + 10)); p.Stroke();
            p.fillColor = p.strokeColor; p.BeginPath(); p.MoveTo(new Vector2(x, y - 5));
            p.LineTo(new Vector2(x + 5, y)); p.LineTo(new Vector2(x, y + 5)); p.LineTo(new Vector2(x - 5, y)); p.ClosePath(); p.Fill();
        }
        string AutoTransitionDescription(ActionTransition edge) =>
            edge.displayName + "\n自动跳转 · " + TimeDescription(edge.start) +
            (string.IsNullOrEmpty(edge.inheritedComboGroupId) ? "\n拖动菱形调整跳转时间。" : "\n来自连招组，按共享进度换算。");

        void Bar(Painter2D p, float start, float end, int row, Color color, bool selected)
        {
            if (VisibleRow(row) < 0 || end < viewStart || start > viewStart + VisibleDuration) return;
            float y = RowY(row) + 4, left = Mathf.Max(Left, X(start)), right = Mathf.Min(Left + Width, X(end));
            p.fillColor = selected ? Color.Lerp(color, Color.white, .22f) : color;
            p.BeginPath(); p.MoveTo(new Vector2(left, y)); p.LineTo(new Vector2(right, y)); p.LineTo(new Vector2(right, y + Row - 8)); p.LineTo(new Vector2(left, y + Row - 8)); p.ClosePath(); p.Fill();
            p.strokeColor = selected ? Color.white : new Color(.65f,.75f,.85f); p.lineWidth = selected ? 3 : 1;
            foreach (float x in new[] { X(start) + 2, X(end) - 2 })
            { if (x < Left || x > Left + Width) continue; p.BeginPath(); p.MoveTo(new Vector2(x, y + 2)); p.LineTo(new Vector2(x, y + Row - 10)); p.Stroke(); }
        }
        bool Hit(Vector2 point, float start, float end, int row) => VisibleRow(row) >= 0 && point.x >= Left && point.x <= Left + Width + 5 &&
            end >= viewStart && start <= viewStart + VisibleDuration && point.y >= RowY(row) && point.y < RowY(row) + Row && point.x >= X(start) - 5 && point.x <= X(end) + 5;
        bool HitPointLabel(Vector2 point, int row, string identity)
        {
            if (VisibleRow(row) < 0 || point.x < Left || point.y < RowY(row) || point.y >= RowY(row) + Row) return false;
            var label = canvas.Q<Label>("时间轴片段-" + identity);
            if (label == null) return false;
            float width = Mathf.Min(label.style.width.value.value, label.MeasureTextSize(label.text, 0, MeasureMode.Undefined, 0, MeasureMode.Undefined).x);
            return point.x >= label.style.left.value.value && point.x <= label.style.left.value.value + width;
        }
        bool HitActivation(Vector2 point) => HasActivation && (Hit(point, 0, 0, ActivationRow) || HitPointLabel(point, ActivationRow, "启动配置"));
        bool HitAudio(Vector2 point, CombatAudioCue cue)
        {
            if (Hit(point, cue.start, cue.start, AudioRow)) return true;
            if (VisibleRow(AudioRow) < 0 || point.x < Left || point.y < RowY(AudioRow) || point.y >= RowY(AudioRow) + Row) return false;
            return Audios.Exists(item => item.start.Equals(cue.start) && HitPointLabel(point, AudioRow, "音效-" + item.id));
        }
        string TooltipAt(Vector2 point)
        {
            if (action == null) return "";
            if (HitActivation(point)) return ActivationLabel() + "\n点击编辑动作启动规则。";
            if (TryGetBuffBranchAt(point, out var branch)) return BuffBranchDescription(branch);
            if (Hit(point, 0, action.duration, 0)) return "动画片段：" + (action.clip ? action.clip.name : "未指定动画") + "\n拖动两端裁剪动画；点击打开配置。";
            if (action.windows != null) foreach (var window in action.windows)
                if (window != null && Hit(point, window.start, window.end, WindowRow(window.kind)))
                    return WindowTrackLabel(window) + "\n" + RangeDescription(window.start, window.end) + "\n" + WindowDescription(window);
            var audios = Audios.FindAll(cue => HitAudio(point, cue));
            if (audios.Count > 0)
            {
                var cue = audios.Find(item => track == CombatTimelineItem.Audio && item.id == trackId) ?? audios[audios.Count - 1];
                return AudioDescription(cue) + (audios.Count > 1 ? "\n此处有 " + audios.Count + " 条音效，右键可分别选择。" : "");
            }
            var effects = Effects; var effectLanes = EffectLanes(effects);
            for (int i = 0; i < effects.Count; i++)
            {
                var cue = effects[i];
                if (Hit(point, cue.start, cue.end, FirstEffectRow + effectLanes[i]))
                    return RangeDescription(cue.start, cue.end) + "\n" + EffectDescription(cue);
            }
            var shot = CameraShotAt(point, out var keyframe);
            if (keyframe != null)
                return "镜头关键帧 · " + TimeDescription(CameraKeyframeTime(shot, keyframe)) + "\n点击编辑构图，拖动调整时间。";
            if (shot != null) return RangeDescription(shot.startTime, shot.endTime) + "\n" + CameraShotDescription(shot);
            var buffs = Buffs;
            for (int i = 0; i < buffs.Count; i++)
            {
                var buff = buffs[i]; bool isPoint = BuffIsPoint(buff);
                if (!Hit(point, buff.start, isPoint ? buff.start : buff.end, FirstBuffRow + i)) continue;
                var effect = set.abilityLibrary ? set.abilityLibrary.FindEffect(buff.effectId) : null;
                string timing = buff.mode == CombatBuffCueMode.ActionStart ? "动作成功启动时（包括从中途衔接）" :
                    isPoint ? "到达 " + TimeDescription(buff.start) + " 时" :
                    RangeDescription(buff.start, buff.end) + "内新按下 " + (buff.InputPressKey ?? "（待配置按键）") + " 时";
                int stacks = Mathf.Max(1, buff.stackCount);
                string operation = buff.TriggerResult switch
                {
                    CombatBuffCueResult.Reduce => "减少 " + stacks + " 层。剩余层数保留原持续时间。",
                    CombatBuffCueResult.Clear => "清空全部层数。",
                    _ => effect?.durationMode == CombatEffectDurationMode.Instant ? "施加瞬时效果。" : "施加 " + stacks + " 层。"
                };
                if (buff.TriggerResult == CombatBuffCueResult.Apply)
                {
                    if (!isPoint) operation += "每次动作最多施加一次。";
                    if (effect?.durationMode != CombatEffectDurationMode.Instant)
                        operation += isPoint && buff.duration > 0 ? "持续 " + buff.duration.ToString("0.###") + " 秒。" : "时长沿用 Buff 定义。";
                }
                return "Buff：" + buff.displayName + "\n" + (effect?.displayName ?? "尚未选择 Buff 定义") +
                    (buff.target == CombatEffectTarget.Self ? " · 自身" : " · 当前目标") + "\n" + timing + "，满足触发条件后" + operation;
            }
            if (action.syncMarkers != null) foreach (var marker in action.syncMarkers)
                if (marker != null && Hit(point, marker.time, marker.time, SyncRow)) return marker.displayName + " · " + TimeDescription(marker.time) + "\n" + marker.aliases;
            var transitions = EffectiveTransitions;
            for (int i = 0; i < transitions.Count; i++)
            {
                var edge = transitions[i];
                if (!Hit(point, ReceiveStart(edge), edge.ExecutionEnd, FirstTransitionRow + i)) continue;
                if (edge.IsAutomatic) return AutoTransitionDescription(edge);
                return edge.displayName + "\n" + RangeDescription(edge.start, edge.end) + PreInputDescription(PreInputVisible(edge)?edge.preInput:null,edge.start,edge.end) +
                    (string.IsNullOrEmpty(edge.inheritedComboGroupId) ? "\n本动作独立窗口：可拖动调整开始／结束时间，不改变其他动作。" :
                    "\n来自连招组“" + ActionComboGroup?.displayName + "”；只对组内启用继承的动作生效。" +
                    "\n共享规则按动作进度统一配置，此处显示换算后的动作时间，不能直接拖动。" +
                    "\n右键“转为本动作独立窗口”可单独调整，也可仅在本动作禁用。");
            }
            var interrupts = InterruptWindows;
            for (int i = 0; i < interrupts.Count; i++)
            {
                var window = interrupts[i];
                if (!Hit(point, ReceiveStart(window), window.end, FirstInterruptRow + i)) continue;
                var allowed = new List<string>();
                if (window.allowMovement) allowed.Add("WASD 普通移动");
                if (window.actionIds != null) foreach (string id in window.actionIds)
                {
                    var target = set?.actions?.Find(item => item != null && item.id == id);
                    allowed.Add(target?.displayName ?? "失效动作（" + id + "）");
                }
                string defense = window.defenseRequirement == CombatInterruptDefenseRequirement.None ? "" :
                    "\n本次防守结果：" + CombatInterruptGUI.DefenseRequirementName(window.defenseRequirement);
                string hit = window.hitRequirement == CombatInterruptHitRequirement.None ? "" :
                    "\n本次命中结果：" + CombatInterruptGUI.HitRequirementName(window.hitRequirement);
                return "打断窗口：" + window.displayName + "\n" + RangeDescription(window.start, window.end) + PreInputDescription(window.preInput,window.start,window.end) + defense + hit + "\n" +
                    (allowed.Count > 0 ? "允许：" + string.Join("、", allowed) : "尚未选择可打断来源，请在右侧配置。") +
                    "\n只授权当前动作的打断时机；战斗动作沿用各自入口输入。拖动两端调整时间。";
            }
            if (HasSustain && Hit(point, action.sustain.start, action.sustain.end, SustainRow)) return "持续维持段：进入段 → 循环或保持姿态 → 退出段。";
            if (HitTracking(point) != null) return "攻击追踪：只在此区间转向或接近已选目标；拖动两端调整时间，点击编辑幅度与速度。";
            if (HasRecord && Hit(point, action.comboRecordTime, action.comboRecordTime, RecordRow)) return "连招记录点：到达此时刻才记录本段普攻。";
            if (HasResume && Hit(point, action.comboResumeStart, action.comboResumeEnd, ResumeRow)) return "此窗口允许当前动作被恢复攻击打断；是否保留连招段数由记忆策略决定。";
            return "空白处拖动预览；右键添加 Buff、动作跳转、打断窗口或其他时间窗口。";
        }
        void SelectAt(Vector2 point, bool pickCameraKeyframe = true, bool preferSelectedWindow = false)
        {
            buffBranchId = null;
            var previousKind = track; string previousId = trackId;
            track = CombatTimelineItem.Action; trackId = null; cameraKeyframeId = null; originalStart = originalEnd = 0;
            if (Hit(point, 0, action.duration, 0)) { track = CombatTimelineItem.Animation; originalStart = 0; originalEnd = action.duration; }
            if (HitActivation(point)) track = CombatTimelineItem.Activation;
            if (TryGetBuffBranchAt(point, out var branch))
            {
                track = branch.Kind; trackId = branch.ParentId; buffBranchId = branch.Branch.id;
                originalStart = branch.Start; originalEnd = branch.End;
                multiSelection.Clear();
            }
            if (track == CombatTimelineItem.Action && preferSelectedWindow && previousKind == CombatTimelineItem.Window && previousId != null)
            {
                var window = action.windows?.Find(item => item?.id == previousId);
                if (window != null && Hit(point, window.start, window.end, WindowRow(window.kind)))
                { track = CombatTimelineItem.Window; trackId = window.id; originalStart = window.start; originalEnd = window.end; }
            }
            for (int i = (action.windows?.Count ?? 0) - 1; i >= 0 && track == CombatTimelineItem.Action; i--)
            {
                var window = action.windows[i]; if (window == null || !Hit(point, window.start, window.end, WindowRow(window.kind))) continue;
                track = CombatTimelineItem.Window; trackId = window.id; originalStart = window.start; originalEnd = window.end;
            }
            var audios = Audios;
            var preferredAudio = previousKind == CombatTimelineItem.Audio ? audios.Find(cue => cue.id == previousId && HitAudio(point, cue)) : null;
            if (track == CombatTimelineItem.Action && preferredAudio != null)
            { track = CombatTimelineItem.Audio; trackId = preferredAudio.id; originalStart = originalEnd = preferredAudio.start; }
            for (int i = audios.Count - 1; i >= 0 && track == CombatTimelineItem.Action; i--)
            {
                var cue = audios[i]; if (!HitAudio(point, cue)) continue;
                track = CombatTimelineItem.Audio; trackId = cue.id; originalStart = originalEnd = cue.start;
            }
            var effects = Effects; var effectLanes = EffectLanes(effects);
            for (int i = effects.Count - 1; i >= 0 && track == CombatTimelineItem.Action; i--)
            {
                var cue = effects[i]; if (!Hit(point, cue.start, cue.end, FirstEffectRow + effectLanes[i])) continue;
                track = CombatTimelineItem.Effect; trackId = cue.id; originalStart = cue.start; originalEnd = cue.end;
            }
            if (track == CombatTimelineItem.Action) SelectCameraShotAt(point, pickCameraKeyframe);
            var buffs = Buffs;
            for (int i = 0; i < buffs.Count && track == CombatTimelineItem.Action; i++)
            {
                var buff = buffs[i]; bool isPoint = BuffIsPoint(buff);
                if (!Hit(point, buff.start, isPoint ? buff.start : buff.end, FirstBuffRow + i)) continue;
                track = CombatTimelineItem.Buff; trackId = buff.id; originalStart = buff.start; originalEnd = isPoint ? buff.start : buff.end;
            }
            if (action.syncMarkers != null)
                for (int i = action.syncMarkers.Count - 1; i >= 0 && track == CombatTimelineItem.Action; i--)
                {
                    var marker = action.syncMarkers[i];
                    if (marker == null || !Hit(point, marker.time, marker.time, SyncRow)) continue;
                    track = CombatTimelineItem.SyncMarker; trackId = marker.id; originalStart = originalEnd = marker.time;
                }
            var transitions = EffectiveTransitions;
            for (int i = 0; i < transitions.Count && track == CombatTimelineItem.Action; i++)
            {
                var edge = transitions[i]; if (!Hit(point, ReceiveStart(edge), edge.ExecutionEnd, FirstTransitionRow + i)) continue;
                track = CombatTimelineItem.Transition; trackId = edge.id; originalStart = edge.start; originalEnd = edge.ExecutionEnd;
            }
            var interrupts = InterruptWindows;
            for (int i = 0; i < interrupts.Count && track == CombatTimelineItem.Action; i++)
            {
                var window = interrupts[i]; if (!Hit(point, ReceiveStart(window), window.end, FirstInterruptRow + i)) continue;
                track = CombatTimelineItem.InterruptWindow; trackId = window.id; originalStart = window.start; originalEnd = window.end;
            }
            if (HasSustain && Hit(point, action.sustain.start, action.sustain.end, SustainRow)) { track = CombatTimelineItem.Sustain; originalStart = action.sustain.start; originalEnd = action.sustain.end; }
            if (HitTracking(point) is CombatAttackTracking tracking)
            { track = CombatTimelineItem.Tracking; trackId = tracking.id; originalStart = tracking.start; originalEnd = tracking.end; }
            if (HasRecord && Hit(point, action.comboRecordTime, action.comboRecordTime, RecordRow)) { track = CombatTimelineItem.ComboRecordPoint; originalStart = originalEnd = action.comboRecordTime; }
            if (HasResume && Hit(point, action.comboResumeStart, action.comboResumeEnd, ResumeRow)) { track = CombatTimelineItem.ComboResumeWindow; originalStart = action.comboResumeStart; originalEnd = action.comboResumeEnd; }
            UpdateLabels(); canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke();
            ScrubCameraKeyframe();
        }
        CombatAttackTracking HitTracking(Vector2 point)
        {
            var windows = TrackingWindows;
            var lanes = TrackingLanes(windows);
            for (int i = windows.Count - 1; i >= 0; i--)
                if (Hit(point, windows[i].start, windows[i].end, FirstTrackingRow + lanes[i])) return windows[i];
            return null;
        }
        public void ClearSelection()
        {
            EndDrag(); track = CombatTimelineItem.Action; trackId = null;
            ResetWorkspaceSelection();
            UpdateLabels(); canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke();
        }
        public void SelectAnimation()
        {
            if (action == null) return;
            EndDrag(); track = CombatTimelineItem.Animation; trackId = null;
            canvas.MarkDirtyRepaint(); RevealSelection(); SelectionChanged?.Invoke();
        }
        void Down(PointerDownEvent evt)
        {
            if (!set || action == null || evt.button != 0) return;
            EndDrag(); EndMarquee(); canvas.Focus(); Vector2 point = evt.localPosition;
            if (PrepareWorkspaceDown(evt, point)) return;
            float startDistance = Mathf.Abs(point.x - X(originalStart)), endDistance = Mathf.Abs(point.x - X(originalEnd));
            dragMode = Mathf.Min(startDistance, endDistance) < 8 ? (startDistance <= endDistance ? 1 : 2) : 0;
            var preInput = SelectedPreInput;
            originalPreInput = preInput?.seconds ?? 0;
            if (preInput != null && Mathf.Abs(point.x-X(preInput.Start(originalStart))) < 8 && startDistance >= 8) dragMode = 3;
            if (batchDragging) dragMode = 0;
            downX = point.x; axisDuration = Mathf.Max(Frame, action.duration); originalClipStart = action.clipStart;
            originalWindows.Clear(); originalTransitions.Clear(); originalInterruptWindows.Clear(); originalBuffs.Clear(); originalMarkers.Clear();
            if (action.windows != null) foreach (var w in action.windows) originalWindows.Add(w == null ? Vector2.zero : new Vector2(w.start, w.end));
            if (action.transitions != null) foreach (var edge in action.transitions) originalTransitions.Add(edge == null ? Vector2.zero : new Vector2(edge.start, edge.end));
            if (action.interruptWindows != null) foreach (var window in action.interruptWindows) originalInterruptWindows.Add(window == null ? Vector2.zero : new Vector2(window.start, window.end));
            if (action.buffCues != null) foreach (var buff in action.buffCues) originalBuffs.Add(buff == null ? Vector2.zero : new Vector2(buff.start, buff.end));
            if (action.syncMarkers != null) foreach (var marker in action.syncMarkers) originalMarkers.Add(marker?.time ?? 0);
            SnapshotBehaviors();
            dragging = true; pointer = evt.pointerId; canvas.CapturePointer(pointer);
            canvas.MarkDirtyRepaint();
            if (track == CombatTimelineItem.Action) Scrubbed?.Invoke(Time(point.x));
            evt.StopPropagation();
        }
        void Move(PointerMoveEvent evt)
        {
            if (UpdateMarquee(evt)) return;
            if (!dragging) { canvas.tooltip = TooltipAt(evt.localPosition); return; }
            if (!dragging || !set || action == null || !canvas.HasPointerCapture(evt.pointerId)) return;
            if (SelectedBuffBranch != null || SelectedTransitionIsInherited || SelectedBuffIsStart || track == CombatTimelineItem.Activation) { evt.StopPropagation(); return; }
            if (track == CombatTimelineItem.Action) { Scrubbed?.Invoke(Time(evt.localPosition.x)); return; }
            if (track == CombatTimelineItem.Animation && dragMode == 0) return;
            float delta = Snap((evt.localPosition.x - downX) / Width * axisDuration / viewZoom);
            if (!undoStarted && Mathf.Approximately(delta, 0)) return;
            if (SelectedCameraKeyframe is CombatCameraKeyframe cameraKey)
            {
                if (TryRetimeCameraKeyframe(originalStart + delta, out float normalizedTime))
                {
                    if (!undoStarted) { BeginUndo(); undoStarted = true; }
                    cameraKey.normalizedTime = normalizedTime;
                    NotifyChanged();
                    ScrubCameraKeyframe();
                }
                evt.StopPropagation(); return;
            }
            if (!undoStarted) { BeginUndo(); undoStarted = true; }
            if (batchDragging)
            {
                delta = ClampBatchDelta(batchOriginal, delta);
                foreach (var item in batchOriginal) SetEntryRange(action, item, item.Range + Vector2.one * delta);
            }
            else if (dragMode == 3 && SelectedPreInput != null)
                SelectedPreInput.seconds = Mathf.Clamp(originalPreInput-delta,0,originalStart);
            else if (track == CombatTimelineItem.Animation)
            {
                float start = dragMode == 1 ? Mathf.Clamp(originalClipStart + delta, 0, MaxClipStart(originalClipStart + originalEnd - Frame)) : originalClipStart;
                float end = dragMode == 2 ? Mathf.Max(start + Frame, originalClipStart + originalEnd + delta) : originalClipStart + originalEnd;
                ApplyAnimation(start, end, originalWindows, originalTransitions, originalInterruptWindows, originalBuffs, originalMarkers);
            }
            else if (track == CombatTimelineItem.Audio)
                ApplyRange(AudioTime(originalStart + delta), 0);
            else if (SelectedTransitionIsPoint)
                ApplyRange(Mathf.Clamp(originalStart + delta, 0, action.duration), 0);
            else if (track == CombatTimelineItem.SyncMarker || track == CombatTimelineItem.ComboRecordPoint || SelectedBuffIsPoint)
                ApplyRange(Mathf.Clamp(Snap(originalStart + delta), 0, action.duration), 0);
            else
            {
                float start = originalStart, end = originalEnd;
                if (dragMode == 1) start = Mathf.Clamp(Snap(start + delta), 0, Mathf.Max(0, end - RangeFrame));
                else if (dragMode == 2) end = Mathf.Clamp(Snap(end + delta), start + RangeFrame, action.duration);
                else { float length = end - start; start = Mathf.Clamp(Snap(start + delta), 0, Mathf.Max(0, action.duration - length)); end = start + length; }
                ApplyRange(start, end);
            }
            NotifyChanged(); evt.StopPropagation();
        }
        void BeginUndo()
        {
            Undo.IncrementCurrentGroup(); undoGroup = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("调整战斗轨道时间");
            Undo.RegisterCompleteObjectUndo(set, "调整战斗轨道时间");
        }
        void EndDrag()
        {
            if (!dragging) return;
            dragging = false;
            int captured = pointer; pointer = -1;
            if (canvas.HasPointerCapture(captured)) canvas.ReleasePointer(captured);
            if (undoStarted) { Undo.CollapseUndoOperations(undoGroup); Undo.IncrementCurrentGroup(); }
            undoStarted = false; undoGroup = -1; UpdateLabels(); canvas.MarkDirtyRepaint();
            batchDragging = false; batchOriginal.Clear();
        }
        void ApplyRange(float start, float end)
        {
            if (track == CombatTimelineItem.Window && SelectedWindow != null)
            {
                var window = SelectedWindow;
                window.start = start; window.end = end;
            }
            if (track == CombatTimelineItem.Transition && SelectedTransition is ActionTransition edge && !SelectedTransitionIsInherited)
            {
                edge.start = start;
                if (!edge.IsAutomatic) edge.end = end;
            }
            if (track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow != null) { SelectedInterruptWindow.start = start; SelectedInterruptWindow.end = end; }
            if (track == CombatTimelineItem.Buff && SelectedBuff != null && !SelectedBuffIsStart) { SelectedBuff.start = start; SelectedBuff.end = SelectedBuffIsPoint ? start : end; }
            if (track == CombatTimelineItem.Audio && SelectedAudio != null) SelectedAudio.start = start;
            if (track == CombatTimelineItem.Effect && SelectedEffect != null) { SelectedEffect.start = start; SelectedEffect.end = end; }
            if (track == CombatTimelineItem.CameraShot && SelectedCameraShot is CombatCameraShot shot) { shot.startTime = start; shot.endTime = end; }
            if (track == CombatTimelineItem.SyncMarker && SelectedSyncMarker != null) SelectedSyncMarker.time = start;
            if (track == CombatTimelineItem.Sustain && HasSustain) { action.sustain.start = start; action.sustain.end = end; }
            if (track == CombatTimelineItem.Tracking && SelectedTracking is CombatAttackTracking tracking) { tracking.start = start; tracking.end = end; }
            if (track == CombatTimelineItem.ComboRecordPoint && HasRecord) action.comboRecordTime = start;
            if (track == CombatTimelineItem.ComboResumeWindow && HasResume) { action.comboResumeStart = start; action.comboResumeEnd = end; }
        }
        void SnapshotBehaviors()
        {
            originalAudioTimes.Clear(); originalEffects.Clear();
            originalEffectLanes.Clear(); var effects = Effects; var lanes = EffectLanes(effects);
            for (int i = 0; i < effects.Count; i++) if (effects[i].id != null) originalEffectLanes[effects[i].id] = lanes[i];
            if (action.audioCues != null) foreach (var cue in action.audioCues) originalAudioTimes.Add(cue?.start ?? 0);
            if (action.effectCues != null) foreach (var cue in action.effectCues) originalEffects.Add(cue == null ? Vector2.zero : new Vector2(cue.start, cue.end));
            SnapshotCameraShots();
            originalSustain = action.sustain == null ? Vector2.zero : new Vector2(action.sustain.start, action.sustain.end);
            originalTrackingRanges.Clear(); originalTrackingLanes.Clear();
            var trackingWindows = TrackingWindows;
            var trackingLanes = TrackingLanes(trackingWindows);
            for (int i = 0; i < trackingWindows.Count; i++)
                if (trackingWindows[i].id != null) originalTrackingLanes[trackingWindows[i].id] = trackingLanes[i];
            if (action.trackingWindows != null) foreach (var window in action.trackingWindows)
                originalTrackingRanges.Add(window == null ? Vector2.zero : new Vector2(window.start, window.end));
            originalResume = new Vector2(action.comboResumeStart, action.comboResumeEnd); originalRecord = action.comboRecordTime;
        }
        float MaxClipStart(float maximum) => action.clip ? Mathf.Min(maximum, Mathf.Max(0, action.clip.length - Frame)) : maximum;
        void ApplyAnimation(float start, float end, List<Vector2> windows, List<Vector2> transitions, List<Vector2> interrupts, List<Vector2> buffs, List<float> markers)
        {
            action.clipStart = start; action.duration = Mathf.Max(Frame, end - start);
            // Restore from the gesture snapshot before clamping, so reversing a trim also restores the ranges.
            for (int i = 0; i < (action.windows?.Count ?? 0) && i < windows.Count; i++)
            {
                if (action.windows[i] == null) continue; Vector2 range = ClampRange(windows[i]); action.windows[i].start = range.x; action.windows[i].end = range.y;
            }
            for (int i = 0; i < (action.transitions?.Count ?? 0) && i < transitions.Count; i++)
            {
                var edge = action.transitions[i]; if (edge == null) continue;
                if (edge.IsAutomatic) edge.start = Mathf.Clamp(transitions[i].x, 0, action.duration);
                else { Vector2 range = ClampRange(transitions[i]); edge.start = range.x; edge.end = range.y; }
            }
            for (int i = 0; i < (action.interruptWindows?.Count ?? 0) && i < interrupts.Count; i++)
            { if (action.interruptWindows[i] == null) continue; Vector2 range = ClampRange(interrupts[i]); action.interruptWindows[i].start = range.x; action.interruptWindows[i].end = range.y; }
            for (int i = 0; i < (action.buffCues?.Count ?? 0) && i < buffs.Count; i++)
            {
                var buff = action.buffCues[i]; if (buff == null) continue;
                Vector2 range = buff.mode == CombatBuffCueMode.ActionStart ? Vector2.zero : BuffIsPoint(buff) ? Vector2.one * Mathf.Clamp(buffs[i].x, 0, action.duration) : ClampRange(buffs[i]);
                buff.start = range.x; buff.end = range.y;
            }
            for (int i = 0; i < (action.audioCues?.Count ?? 0) && i < originalAudioTimes.Count; i++)
                if (action.audioCues[i] != null) action.audioCues[i].start = Mathf.Clamp(originalAudioTimes[i], 0, Mathf.Max(0, action.duration - RangeFrame));
            for (int i = 0; i < (action.effectCues?.Count ?? 0) && i < originalEffects.Count; i++)
            {
                var cue = action.effectCues[i]; if (cue == null) continue;
                var range = ClampRange(originalEffects[i]); cue.start = range.x; cue.end = range.y;
            }
            ClampCameraShots();
            if (action.syncMarkers != null)
                for (int i = 0; i < action.syncMarkers.Count && i < markers.Count; i++)
                    if (action.syncMarkers[i] != null) action.syncMarkers[i].time = Mathf.Clamp(markers[i], 0, action.duration);
            if (HasSustain) { var range = ClampRange(originalSustain); action.sustain.start = range.x; action.sustain.end = range.y; }
            for (int i = 0; i < (action.trackingWindows?.Count ?? 0) && i < originalTrackingRanges.Count; i++)
            {
                var window = action.trackingWindows[i];
                if (window?.enabled != true) continue;
                var range = ClampRange(originalTrackingRanges[i]); window.start = range.x; window.end = range.y;
            }
            if (HasResume) { var range = ClampRange(originalResume); action.comboResumeStart = range.x; action.comboResumeEnd = range.y; }
            action.comboRecordTime = Mathf.Clamp(originalRecord, 0, action.duration);
        }
        Vector2 ClampRange(Vector2 range)
        {
            float end = Mathf.Clamp(range.y, RangeFrame, action.duration);
            return new Vector2(Mathf.Clamp(range.x, 0, Mathf.Max(0, end - RangeFrame)), end);
        }
        public void EditSelectionRange(float start, float end, bool editingStart)
        {
            if (SelectedBuffBranch != null || SelectedTransitionIsInherited || SelectedBuffIsStart || track == CombatTimelineItem.Activation) { SelectionChanged?.Invoke(); return; }
            if (!set || action == null || track == CombatTimelineItem.Action || float.IsNaN(start) || float.IsNaN(end) || float.IsInfinity(start) || float.IsInfinity(end)) { SelectionChanged?.Invoke(); return; }
            if (SelectedCameraKeyframe != null) { EditCameraKeyframeTime(start); return; }
            EndDrag(); BeginUndo();
            if (track == CombatTimelineItem.Animation)
            {
                if (editingStart) start = Mathf.Clamp(Snap(start), 0, MaxClipStart(Mathf.Max(0, end - Frame)));
                else end = Mathf.Max(start + Frame, Snap(end));
                var windows = action.windows?.ConvertAll(w => w == null ? Vector2.zero : new Vector2(w.start, w.end)) ?? new List<Vector2>();
                var transitions = action.transitions?.ConvertAll(edge => edge == null ? Vector2.zero : new Vector2(edge.start, edge.end)) ?? new List<Vector2>();
                var interrupts = action.interruptWindows?.ConvertAll(window => window == null ? Vector2.zero : new Vector2(window.start, window.end)) ?? new List<Vector2>();
                var buffs = action.buffCues?.ConvertAll(buff => buff == null ? Vector2.zero : new Vector2(buff.start, buff.end)) ?? new List<Vector2>();
                var markers = action.syncMarkers?.ConvertAll(marker => marker?.time ?? 0) ?? new List<float>();
                SnapshotBehaviors();
                ApplyAnimation(start, end, windows, transitions, interrupts, buffs, markers);
            }
            else if (track == CombatTimelineItem.Audio) ApplyRange(AudioTime(start), 0);
            else if (SelectedTransitionIsPoint) ApplyRange(Mathf.Clamp(start, 0, action.duration), 0);
            else if (track == CombatTimelineItem.SyncMarker || track == CombatTimelineItem.ComboRecordPoint || SelectedBuffIsPoint) ApplyRange(Mathf.Clamp(Snap(start), 0, action.duration), 0);
            else
            {
                if (editingStart) start = Mathf.Clamp(Snap(start), 0, Mathf.Max(0, end - RangeFrame));
                else end = Mathf.Clamp(Snap(end), start + RangeFrame, action.duration);
                ApplyRange(start, end);
            }
            Undo.CollapseUndoOperations(undoGroup); Undo.IncrementCurrentGroup(); undoGroup = -1;
            UpdateLabels(); NotifyChanged();
        }
        void NotifyChanged() { EditorUtility.SetDirty(set); ValidateWorkspaceSelection(); UpdateLabels(); canvas.MarkDirtyRepaint(); Changed?.Invoke(); }
        public void PopulateContextMenu(DropdownMenu menu, Vector2 point)
        {
            if (!set || action == null) return;
            EndDrag();
            int clickedRow = RowAt(point.y);
            float clickedRowY = RowY(clickedRow);
            var selectedBeforeMenu = new HashSet<string>(multiSelection);
            preserveWorkspaceSelection = true;
            try { SelectAt(point, preferSelectedWindow: true); } finally { preserveWorkspaceSelection = false; }
            if (track == CombatTimelineItem.Action || SelectedBuffBranch != null || SelectedCameraKeyframe != null || !selectedBeforeMenu.Contains(track + ":" + trackId))
            { multiSelection.Clear(); SyncPrimarySelection(); }
            // Selecting a parent can move the clicked lane as another parent's branches collapse.
            if (clickedRow >= 0) point.y += RowY(clickedRow) - clickedRowY;
            var owner = set; string actionId = action.id;
            bool CurrentAction() => set == owner && action?.id == actionId;
            var kind = track; string id = trackId;
            if (SelectedBuffBranch is CombatBuffBranch branch)
            {
                string branchId = branch.id;
                menu.AppendAction("编辑 Buff 分支", _ => { if (CurrentAction()) SelectBuffBranch(kind, id, branchId); });
                menu.AppendAction("删除 Buff 分支", _ => { if (CurrentAction() && SelectBuffBranch(kind, id, branchId)) DeleteSelection(); });
                return;
            }
            if (SelectedCameraKeyframe is CombatCameraKeyframe keyframe)
            {
                AddSelectedCameraKeyframeMenu(menu, CurrentAction, id, keyframe.id);
                return;
            }
            if (kind != CombatTimelineItem.Action && SelectionCount > 1)
            {
                menu.AppendAction("复制所选", _ => { if (CurrentAction()) CopySelectedItems(); });
                menu.AppendAction("删除所选", _ => { if (CurrentAction()) DeleteWorkspaceSelection(); });
                AddOverlappingSelectionMenu(menu, point, CurrentAction);
                return;
            }
            if (kind != CombatTimelineItem.Action)
            {
                menu.AppendAction("编辑所选" + (kind == CombatTimelineItem.Activation ? ActivationTitle : kind == CombatTimelineItem.Animation ? "动画" : kind == CombatTimelineItem.Window ? "窗口" : kind == CombatTimelineItem.Buff ? " Buff" : kind == CombatTimelineItem.Audio ? "音效" : kind == CombatTimelineItem.Effect ? "特效" : kind == CombatTimelineItem.CameraShot ? "演出镜头" : kind == CombatTimelineItem.InterruptWindow ? "打断窗口" : kind == CombatTimelineItem.SyncMarker ? "同步标记" : kind == CombatTimelineItem.Tracking ? "攻击追踪" : kind == CombatTimelineItem.Sustain ? "持续维持段" : kind == CombatTimelineItem.ComboRecordPoint ? "连招记录点" : kind == CombatTimelineItem.ComboResumeWindow ? "连招恢复窗口" : "跳转"), _ =>
                { if (CurrentAction()) { track = kind; trackId = id; cameraKeyframeId = null; SelectionChanged?.Invoke(); canvas.MarkDirtyRepaint(); } });
                if (kind == CombatTimelineItem.Window && SelectedWindow?.kind == CombatWindowKind.Hit)
                {
                    var window = SelectedWindow;
                    AddBuffBranchMenu(menu, () => CurrentAction() && SelectWindow(id), window.buffBranches,
                        () => window.buffBranches ??= new List<CombatHitBuffBranch>(),
                        () => new CombatHitBuffBranch
                        {
                            radius = window.radius, height = window.detection?.height ?? 1.2f,
                            size = window.detection?.size ?? Vector3.one, damage = window.damage, feedback = window.feedback
                        });
                }
                else if (kind == CombatTimelineItem.Audio && SelectedAudio is CombatAudioCue audio)
                    AddBuffBranchMenu(menu, () => CurrentAction() && SelectAudio(id), audio.buffBranches,
                        () => audio.buffBranches ??= new List<CombatAudioBuffBranch>(),
                        () => new CombatAudioBuffBranch { clip = audio.clip, volume = audio.volume });
                else if (kind == CombatTimelineItem.Effect && SelectedEffect is CombatEffectCue effect)
                    AddBuffBranchMenu(menu, () => CurrentAction() && SelectEffect(id), effect.buffBranches,
                        () => effect.buffBranches ??= new List<CombatEffectBuffBranch>(),
                        () => new CombatEffectBuffBranch { prefab = effect.prefab });
                if (kind == CombatTimelineItem.Transition && SelectedTransitionIsInherited)
                {
                    menu.AppendAction("转为本动作独立窗口", _ => { if (CurrentAction()) { track = kind; trackId = id; OverrideSelectedSharedTransition(); } });
                    menu.AppendAction("本动作禁用此共享窗口", _ => { if (CurrentAction()) { track = kind; trackId = id; DisableSelectedSharedTransition(); } });
                }
                else if (kind == CombatTimelineItem.Window || kind == CombatTimelineItem.Transition || kind == CombatTimelineItem.InterruptWindow || kind == CombatTimelineItem.SyncMarker || kind == CombatTimelineItem.Buff || kind == CombatTimelineItem.Audio || kind == CombatTimelineItem.Effect || kind == CombatTimelineItem.CameraShot || kind == CombatTimelineItem.Tracking)
                {
                    menu.AppendAction("复制所选", _ => { if (CurrentAction()) { track = kind; trackId = id; cameraKeyframeId = null; DuplicateSelection(); } });
                    menu.AppendAction("删除所选", _ => { if (CurrentAction()) { track = kind; trackId = id; cameraKeyframeId = null; DeleteSelection(); } });
                    if (kind == CombatTimelineItem.Transition && SelectedTransitionOverridesShared)
                        menu.AppendAction("恢复组内共享窗口", _ => { if (CurrentAction()) { track = kind; trackId = id; RestoreSelectedSharedTransition(); } });
                }
                if (kind == CombatTimelineItem.Activation && action.skill?.enabled == true)
                    menu.AppendAction("删除启动配置", _ => { if (CurrentAction()) RemoveActivation(); });
                if (kind == CombatTimelineItem.Sustain || kind == CombatTimelineItem.ComboRecordPoint || kind == CombatTimelineItem.ComboResumeWindow)
                    menu.AppendAction("删除所选", _ => { if (CurrentAction()) { track = kind; trackId = id; DeleteSelection(); } });
                if (kind == CombatTimelineItem.CameraShot) AddCameraKeyframeMenu(menu, point, CurrentAction, id);
                AddOverlappingSelectionMenu(menu, point, CurrentAction);
                return;
            }
            float time = point.x < Left ? cursor : Time(point.x);
            menu.AppendAction("添加动作跳转", _ => { if (CurrentAction()) AddTransition(time); });
            if (action.skill?.enabled != true) menu.AppendAction("添加动作启动配置", _ => { if (CurrentAction()) AddActivation(); });
            menu.AppendAction("添加同步标记", _ => { if (CurrentAction()) AddSyncMarker(time); });
            if (!HasSustain) menu.AppendAction("添加持续维持段", _ => { if (CurrentAction()) AddSustain(time); });
            if (!HasRecord && !string.IsNullOrEmpty(action.comboGroupId)) menu.AppendAction("添加连招记录点", _ => { if (CurrentAction()) Mutate("添加连招记录点", () => { action.comboRecordMode = CombatComboRecordMode.TimelinePoint; action.comboRecordTime = Snap(time); track = CombatTimelineItem.ComboRecordPoint; }); });
            for (int i = 0; i < CombatText.WindowNames.Length; i++)
            {
                var windowKind = CombatText.WindowKinds[i];
                if (windowKind == CombatWindowKind.Hit) continue;
                menu.AppendAction("添加窗口/" + CombatText.WindowNames[i], _ => { if (CurrentAction()) AddWindow(windowKind, time); });
            }
            menu.AppendAction("添加窗口/打断", _ => { if (CurrentAction()) AddInterruptWindow(time); });
            menu.AppendAction("添加窗口/攻击追踪", _ => { if (CurrentAction()) AddTracking(time); });
            menu.AppendAction("添加窗口/演出镜头", _ => { if (CurrentAction()) AddCameraShot(time); });
            menu.AppendAction("添加窗口/Buff/时间点触发", _ => { if (CurrentAction()) AddBuff(CombatBuffCueMode.PointTimed, time); });
            menu.AppendAction("添加窗口/Buff/区间触发", _ => { if (CurrentAction()) AddBuff(CombatBuffCueMode.ConditionRange, time); });
            menu.AppendAction("添加窗口/Buff/动作启动时触发", _ => { if (CurrentAction()) AddBuff(CombatBuffCueMode.ActionStart, time); });
            if (!HasResume) menu.AppendAction("添加窗口/连招恢复", _ => { if (CurrentAction()) Mutate("添加连招恢复窗口", () => { var range = NewRange(time); action.comboResumePolicy = CombatComboResumePolicy.Window; action.comboResumeStart = range.x; action.comboResumeEnd = range.y; track = CombatTimelineItem.ComboResumeWindow; }); });
            menu.AppendSeparator();
            menu.AppendAction("返回动作概要", _ => { if (CurrentAction()) ClearSelection(); });
        }
        void AddOverlappingSelectionMenu(DropdownMenu menu, Vector2 point, Func<bool> currentAction)
        {
            var windows = action.windows?.FindAll(item => item != null && Hit(point, item.start, item.end, WindowRow(item.kind)));
            if (windows?.Count > 1)
            {
                for (int i = 0; i < windows.Count; i++)
                {
                    var window = windows[i]; string id = window.id;
                    string label = (i + 1) + " · " + (window.displayName ?? "未命名窗口").Replace("/", "／") + "（" + RangeDescription(window.start, window.end) + "）";
                    menu.AppendAction("选择重叠窗口/" + label, _ => { if (currentAction()) SelectWindow(id); });
                }
                menu.AppendSeparator();
            }
            var markers = action.syncMarkers?.FindAll(item => item != null && Hit(point, item.time, item.time, SyncRow));
            var audios = Audios.FindAll(item => HitAudio(point, item));
            if (audios.Count > 1)
            {
                for (int i = 0; i < audios.Count; i++)
                {
                    var cue = audios[i]; string id = cue.id;
                    string label = (i + 1) + " · " + CueName(cue.name, "未命名音效").Replace("/", "／") + "（" + TimeDescription(cue.start) + "）";
                    menu.AppendAction("选择重叠音效/" + label, _ => { if (currentAction()) SelectAudio(id); });
                }
                menu.AppendSeparator();
            }
            var effects = Effects; var lanes = EffectLanes(effects);
            var overlap = new List<CombatEffectCue>();
            for (int i = 0; i < effects.Count; i++) if (Hit(point, effects[i].start, effects[i].end, FirstEffectRow + lanes[i])) overlap.Add(effects[i]);
            if (overlap.Count > 1)
            {
                for (int i = 0; i < overlap.Count; i++)
                {
                    var cue = overlap[i]; string id = cue.id;
                    string label = (i + 1) + " · " + CueName(cue.name, "未命名特效").Replace("/", "／") + "（" + RangeDescription(cue.start, cue.end) + "）";
                    menu.AppendAction("选择重叠特效/" + label, _ => { if (currentAction()) SelectEffect(id); });
                }
                menu.AppendSeparator();
            }
            if (markers == null || markers.Count <= 1) return;
            for (int i = 0; i < markers.Count; i++)
            {
                var marker = markers[i]; string id = marker.id;
                string label = (i + 1) + " · " + (marker.displayName ?? "未命名同步标记").Replace("/", "／") + "（" + TimeDescription(marker.time) + "）";
                menu.AppendAction("选择重叠标记/" + label, _ => { if (currentAction()) SelectSyncMarker(id); });
            }
            menu.AppendSeparator();
        }
        public bool OverrideSelectedSharedTransition()
        {
            if (!set || !SelectedTransitionIsInherited) return false;
            var copy = SelectedTransition.Copy(); copy.inheritedComboGroupId = null;
            Mutate("转为本动作独立窗口", () =>
            {
                action.transitions = action.transitions ?? new List<ActionTransition>();
                action.transitions.Add(copy); track = CombatTimelineItem.Transition; trackId = copy.id;
            });
            return true;
        }
        public bool DisableSelectedSharedTransition()
        {
            if (!set || !SelectedTransitionIsInherited) return false;
            string id = trackId;
            Mutate("本动作禁用共享窗口", () =>
            {
                action.disabledSharedTransitionIds = action.disabledSharedTransitionIds ?? new List<string>();
                if (!action.disabledSharedTransitionIds.Contains(id)) action.disabledSharedTransitionIds.Add(id);
                track = CombatTimelineItem.Action; trackId = null;
            });
            return true;
        }
        public bool RestoreSelectedSharedTransition()
        {
            if (!set || !SelectedTransitionOverridesShared) return false;
            string id = trackId;
            Mutate("恢复组内共享窗口", () =>
            {
                action.transitions.RemoveAll(item => item != null && item.id == id);
                action.disabledSharedTransitionIds?.RemoveAll(item => item == id);
                if (!EffectiveTransitions.Exists(item => item.id == id)) { track = CombatTimelineItem.Action; trackId = null; }
            });
            return true;
        }
        Vector2 NewRange(float time)
        {
            float start = Mathf.Clamp(Snap(time), 0, Mathf.Max(0, action.duration - RangeFrame));
            return new Vector2(start, Mathf.Min(action.duration, start + Mathf.Max(RangeFrame, Snap(.15f))));
        }
        void Mutate(string label, Action change)
        {
            EndDrag(); Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup();
            Undo.RegisterCompleteObjectUndo(set, label); change();
            Undo.CollapseUndoOperations(group); Undo.IncrementCurrentGroup();
            NotifyChanged(); SelectionChanged?.Invoke();
            RevealSelection();
        }
        void AddWindow(CombatWindowKind kind, float time)
        {
            Vector2 range = kind == CombatWindowKind.SuperArmor ? new Vector2(0, action.duration) : NewRange(time);
            Mutate("添加" + CombatText.WindowName(kind) + "窗口", () =>
            {
                var item = new CombatWindow { kind = kind, displayName = CombatText.WindowName(kind) + "窗口", start = range.x, end = range.y };
                action.windows = action.windows ?? new List<CombatWindow>(); action.windows.Add(item); track = CombatTimelineItem.Window; trackId = item.id;
            });
        }
        void AddTransition(float time)
        {
            Vector2 range = NewRange(time);
            Mutate("添加动作跳转", () =>
            {
                var item = new ActionTransition { displayName = "新动作跳转", start = range.x, end = range.y, targetId = "",
                    sequence = new List<InputToken> { new InputToken { gesture = InputGesture.Press } } };
                action.transitions = action.transitions ?? new List<ActionTransition>(); action.transitions.Add(item); track = CombatTimelineItem.Transition; trackId = item.id;
            });
        }
        void AddInterruptWindow(float time)
        {
            Vector2 range = NewRange(time);
            Mutate("添加打断窗口", () =>
            {
                var item = new CombatInterruptWindow { displayName = "新打断窗口", start = range.x, end = range.y };
                action.interruptWindows = action.interruptWindows ?? new List<CombatInterruptWindow>();
                action.interruptWindows.Add(item); track = CombatTimelineItem.InterruptWindow; trackId = item.id;
            });
        }
        void AddAudio(float time)
        {
            float start = AudioTime(time);
            Mutate("添加音效事件", () =>
            {
                var item = new CombatAudioCue { name = "新音效", start = start };
                action.audioCues = action.audioCues ?? new List<CombatAudioCue>(); action.audioCues.Add(item);
                track = CombatTimelineItem.Audio; trackId = item.id;
            });
        }
        void AddEffect(float time)
        {
            var range = NewRange(time);
            Mutate("添加特效区间", () =>
            {
                var item = new CombatEffectCue { name = "新特效", start = range.x, end = range.y };
                action.effectCues = action.effectCues ?? new List<CombatEffectCue>(); action.effectCues.Add(item);
                track = CombatTimelineItem.Effect; trackId = item.id;
            });
        }
        static bool CanCreateBuff(CombatBuffCueMode mode) =>
            mode == CombatBuffCueMode.PointTimed || mode == CombatBuffCueMode.ConditionRange || mode == CombatBuffCueMode.ActionStart;
        void AddBuff(CombatBuffCueMode mode, float time)
        {
            if (!CanCreateBuff(mode)) return;
            Vector2 range = mode == CombatBuffCueMode.ActionStart ? Vector2.zero :
                mode == CombatBuffCueMode.ConditionRange ? NewRange(time) : Vector2.one * Mathf.Clamp(Snap(time), 0, action.duration);
            Mutate("添加 Buff", () =>
            {
                var item = new CombatBuffCue
                {
                    displayName = mode == CombatBuffCueMode.PointTimed ? "新时间点 Buff" : mode == CombatBuffCueMode.ActionStart ? "新启动 Buff" : "新区间 Buff",
                    mode = mode, start = range.x, end = range.y, target = CombatEffectTarget.Self
                };
                if (mode == CombatBuffCueMode.ConditionRange)
                {
                    var bindings = set.inputProfile?.bindings;
                    string key = bindings?.Find(binding => binding?.key == "attack")?.key ??
                        bindings?.Find(binding => !string.IsNullOrWhiteSpace(binding?.key))?.key ?? "attack";
                    item.conditions.Add(new CombatCondition { kind = CombatConditionKind.InputPress, key = key });
                }
                action.buffCues = action.buffCues ?? new List<CombatBuffCue>(); action.buffCues.Add(item);
                track = CombatTimelineItem.Buff; trackId = item.id;
            });
        }
        readonly struct BuffBranchEntry
        {
            public readonly CombatTimelineItem Kind;
            public readonly string ParentId, ParentName;
            public readonly float Start, End;
            public readonly CombatBuffBranch Branch;

            public BuffBranchEntry(CombatTimelineItem kind, string parentId, string parentName, float start, float end, CombatBuffBranch branch)
            {
                Kind = kind; ParentId = parentId; ParentName = parentName;
                Start = start; End = end; Branch = branch;
            }
        }
        IReadOnlyList<CombatBuffBranch> BuffBranchesFor(CombatTimelineItem kind, string parentId) => kind switch
        {
            CombatTimelineItem.Window => action?.windows?.Find(item => item?.kind == CombatWindowKind.Hit && item.id == parentId)?.buffBranches,
            CombatTimelineItem.Audio => action?.audioCues?.Find(item => item != null && item.id == parentId)?.buffBranches,
            CombatTimelineItem.Effect => action?.effectCues?.Find(item => item != null && item.id == parentId)?.buffBranches,
            _ => null
        };
        CombatBuffBranch FindBuffBranch(CombatTimelineItem kind, string parentId, string branchId)
        {
            if (branchId == null || BuffBranchesFor(kind, parentId) is not IReadOnlyList<CombatBuffBranch> branches) return null;
            foreach (var branch in branches)
                if (branch?.id == branchId) return branch;
            return null;
        }
        int BuffBranchParentRow => track switch
        {
            CombatTimelineItem.Window => WindowRow(CombatWindowKind.Hit),
            CombatTimelineItem.Audio => AudioRow,
            CombatTimelineItem.Effect => EffectRow(trackId),
            _ => -1
        };
        void CollectBuffBranchEntries()
        {
            buffBranchEntries.Clear();
            if (marqueeActive || BuffBranchesFor(track, trackId) is not IReadOnlyList<CombatBuffBranch> branches || branches.Count == 0) return;
            var range = SelectedRange;
            string parentName = track switch
            {
                CombatTimelineItem.Window => CueName(SelectedWindow.displayName, "命中窗口"),
                CombatTimelineItem.Audio => CueName(SelectedAudio.name, "音效"),
                _ => CueName(SelectedEffect.name, "特效")
            };
            foreach (var branch in branches)
                if (branch != null) buffBranchEntries.Add(new BuffBranchEntry(track, trackId, parentName, range.x, range.y, branch));
        }
        bool IsSelectedBranch(BuffBranchEntry entry) => track == entry.Kind && trackId == entry.ParentId && buffBranchId == entry.Branch.id;
        string BuffBranchDescription(BuffBranchEntry entry) => CueName(entry.Branch.displayName, "Buff 分支") + "\n" +
            "原条目  " + entry.ParentName + "\n继承时间  " + (entry.Kind == CombatTimelineItem.Audio ?
                TimeDescription(entry.Start) : RangeDescription(entry.Start, entry.End));
        static string BuffBranchLabelKey(int row) => "Buff分支-" + row;
        void LabelBuffBranches()
        {
            for (int i = 0, firstRow = BaseRowCount; i < buffBranchEntries.Count; i++)
            {
                int row = firstRow + i;
                var entry = buffBranchEntries[i];
                string identity = BuffBranchLabelKey(row);
                AddRowLabel("Buff 分支", row, identity, indent: 12);
                string label = CueName(entry.Branch.displayName, "Buff 分支") + " · " + entry.ParentName;
                if (entry.Kind == CombatTimelineItem.Audio) AddPointLabel(label, entry.Start, row, description: BuffBranchDescription(entry), identity: identity);
                else AddBarLabel(label, entry.Start, entry.End, row, BuffBranchDescription(entry), identity);
            }
        }
        void DrawBuffBranches(Painter2D painter)
        {
            var color = new Color(.51f, .35f, .66f);
            for (int i = 0, firstRow = BaseRowCount; i < buffBranchEntries.Count; i++)
            {
                var entry = buffBranchEntries[i]; int row = firstRow + i;
                if (entry.Kind == CombatTimelineItem.Audio) Marker(painter, entry.Start, IsSelectedBranch(entry), row, color);
                else Bar(painter, entry.Start, entry.End, row, color, IsSelectedBranch(entry));
            }
        }
        bool TryGetBuffBranchAt(Vector2 point, out BuffBranchEntry entry)
        {
            int row = RowAt(point.y);
            int index = row - BaseRowCount;
            if (index >= 0 && index < buffBranchEntries.Count)
            {
                entry = buffBranchEntries[index];
                return Hit(point, entry.Start, entry.End, row) ||
                    entry.Kind == CombatTimelineItem.Audio && HitPointLabel(point, row, BuffBranchLabelKey(row));
            }
            entry = default;
            return false;
        }
        internal bool SelectBuffBranch(CombatTimelineItem kind, string parentId, string branchId)
        {
            if (FindBuffBranch(kind, parentId, branchId) == null) return false;
            EndDrag(); ResetWorkspaceSelection();
            track = kind; trackId = parentId; buffBranchId = branchId;
            RevealSelection(); canvas.MarkDirtyRepaint(); SelectionChanged?.Invoke();
            return true;
        }
        void AddBuffBranchMenu<T>(DropdownMenu menu, Func<bool> select, List<T> branches, Func<List<T>> getOrCreate, Func<T> create) where T : CombatBuffBranch
        {
            menu.AppendAction("创建 Buff 分支", _ =>
            {
                if (!select()) return;
                Mutate("创建 Buff 分支", () =>
                {
                    var item = create();
                    getOrCreate().Add(item);
                    multiSelection.Clear();
                    buffBranchId = item.id;
                });
            });
            if (branches == null) return;
            for (int index = 0; index < branches.Count; index++)
            {
                var branch = branches[index];
                if (branch == null) continue;
                string branchId = branch.id;
                string label = (index + 1) + " · " + branch.displayName?.Replace("/", "／");
                menu.AppendAction("编辑 Buff 分支/" + label, _ =>
                {
                    if (!select()) return;
                    SelectBuffBranch(track, trackId, branchId);
                });
                menu.AppendAction("删除 Buff 分支/" + label, _ =>
                {
                    if (!select()) return;
                    if (SelectBuffBranch(track, trackId, branchId)) DeleteSelection();
                });
            }
        }

        void AddSyncMarker(float time)
        {
            float value = Mathf.Clamp(Snap(time), 0, action.duration);
            Mutate("添加同步标记", () =>
            {
                var marker = new CombatSyncMarker
                {
                    displayName = "新同步标记",
                    aliases = "sync marker",
                    time = value
                };
                if (action.syncMarkers == null) action.syncMarkers = new List<CombatSyncMarker>();
                action.syncMarkers.Add(marker); track = CombatTimelineItem.SyncMarker; trackId = marker.id;
            });
        }
        void AddSustain(float time)
        {
            var range = NewRange(time);
            Mutate("添加持续维持段", () =>
            {
                action.sustain = action.sustain ?? new CombatSustainDefinition(); action.sustain.enabled = true;
                action.sustain.start = range.x; action.sustain.end = range.y; track = CombatTimelineItem.Sustain; trackId = null;
            });
        }
        void AddTracking(float time)
        {
            var range = NewRange(time);
            Mutate("添加攻击追踪", () =>
            {
                var window = new CombatAttackTracking { enabled = true, start = range.x, end = range.y };
                (action.trackingWindows ??= new List<CombatAttackTracking>()).Add(window);
                track = CombatTimelineItem.Tracking; trackId = window.id;
            });
        }
        void DuplicateSelection()
        {
            if (SelectedBuffBranch != null) return;
            if (track == CombatTimelineItem.Window && SelectedWindow != null)
            {
                var copy = CopyWindow(SelectedWindow, Guid.NewGuid().ToString("N"));
                copy.displayName += " 副本";
                Mutate("复制窗口", () => { action.windows.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.Transition && SelectedTransition != null)
            {
                var copy = SelectedTransition.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += " 副本";
                Mutate("复制派生", () => { action.transitions.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow != null)
            {
                var copy = SelectedInterruptWindow.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += " 副本";
                Mutate("复制打断窗口", () => { action.interruptWindows.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.Buff && SelectedBuff != null)
            {
                var copy = SelectedBuff.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += " 副本";
                Mutate("复制 Buff", () => { action.buffCues.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.Audio && SelectedAudio != null)
            {
                var copy = SelectedAudio.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.name = CueName(copy.name, "音效") + " 副本";
                Mutate("复制音效", () => { action.audioCues.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.Effect && SelectedEffect != null)
            {
                var copy = SelectedEffect.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.name = CueName(copy.name, "特效") + " 副本";
                Mutate("复制特效", () => { action.effectCues.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.Tracking && SelectedTracking != null)
            {
                var copy = SelectedTracking.Copy(); copy.id = Guid.NewGuid().ToString("N");
                Mutate("复制攻击追踪", () => { action.trackingWindows.Add(copy); trackId = copy.id; });
            }
            else if (track == CombatTimelineItem.CameraShot && SelectedCameraShot != null)
                DuplicateCameraShot(SelectedCameraShot);
            else if (track == CombatTimelineItem.SyncMarker && SelectedSyncMarker != null)
            {
                var copy = SelectedSyncMarker.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += " 副本";
                Mutate("复制同步标记", () => { action.syncMarkers.Add(copy); trackId = copy.id; });
            }
        }
        void DeleteSelection()
        {
            if (!set || action == null) return;
            if (SelectedBuffBranch is CombatBuffBranch branch)
            {
                Mutate("删除 Buff 分支", () =>
                {
                    switch (track)
                    {
                        case CombatTimelineItem.Window: SelectedWindow.buffBranches.RemoveAll(item => item?.id == branch.id); break;
                        case CombatTimelineItem.Audio: SelectedAudio.buffBranches.RemoveAll(item => item?.id == branch.id); break;
                        case CombatTimelineItem.Effect: SelectedEffect.buffBranches.RemoveAll(item => item?.id == branch.id); break;
                    }
                    buffBranchId = null;
                });
                return;
            }
            if (DeleteSelectedCameraKeyframe()) return;
            if (track == CombatTimelineItem.Activation) { RemoveActivation(); return; }
            if (SelectedTransitionIsInherited) { DisableSelectedSharedTransition(); return; }
            if (track == CombatTimelineItem.Window && SelectedWindow != null)
                Mutate("删除窗口", () => { action.windows.Remove(SelectedWindow); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.Transition && SelectedTransition != null)
                Mutate("删除派生", () => { action.transitions.Remove(SelectedTransition); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.InterruptWindow && SelectedInterruptWindow != null)
                Mutate("删除打断窗口", () => { action.interruptWindows.Remove(SelectedInterruptWindow); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.Buff && SelectedBuff != null)
                Mutate("删除 Buff", () => { action.buffCues.Remove(SelectedBuff); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.Audio && SelectedAudio != null)
                Mutate("删除音效", () => { action.audioCues.Remove(SelectedAudio); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.Effect && SelectedEffect != null)
                Mutate("删除特效", () => { action.effectCues.Remove(SelectedEffect); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.CameraShot && SelectedCameraShot != null)
                Mutate("删除演出镜头", () => { action.cameraShots.Remove(SelectedCameraShot); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.SyncMarker && SelectedSyncMarker != null)
                Mutate("删除同步标记", () => { action.syncMarkers.Remove(SelectedSyncMarker); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.Sustain && HasSustain)
                Mutate("删除持续维持段", () => { action.sustain.enabled = false; track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.Tracking && SelectedTracking != null)
                Mutate("删除攻击追踪", () => { action.trackingWindows.Remove(SelectedTracking); track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.ComboRecordPoint && HasRecord)
                Mutate("删除连招记录点", () => { action.comboRecordMode = CombatComboRecordMode.Started; track = CombatTimelineItem.Action; trackId = null; });
            else if (track == CombatTimelineItem.ComboResumeWindow && HasResume)
                Mutate("删除连招恢复窗口", () => { action.comboResumePolicy = CombatComboResumePolicy.Disabled; track = CombatTimelineItem.Action; trackId = null; });
        }
    }
}
