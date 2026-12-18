using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatTimeline
    {
        float viewZoom = 1, viewStart;
        bool displayInFrames, onlySelectedGroup;
        readonly bool[] shownGroups = { true, true, true, true };
        readonly List<int> visibleRows = new List<int>();
        readonly string[] groupNames = { "启动、同步与追踪", "命中与防御", "音效、特效、镜头与 Buff", "跳转、打断与连招" };
        Label zoomLabel, selectionCount;
        ToolbarToggle frameToggle;
        CombatGraphNavigation timelineNavigation;
        public event Action TimeUnitChanged;
        public bool DisplayInFrames
        {
            get => displayInFrames;
            set
            {
                if (displayInFrames == value) return;
                displayInFrames = value; frameToggle?.SetValueWithoutNotify(value);
                UpdateLabels(); canvas.MarkDirtyRepaint(); TimeUnitChanged?.Invoke();
            }
        }
        public int AuthoringFps => Mathf.Max(1, set ? set.authoringFps : 60);
        public float Zoom => viewZoom;
        public float ViewStart => viewStart;
        float VisibleDuration => Mathf.Max(Frame, Duration / viewZoom);
        public float ToDisplayTime(float seconds) => DisplayInFrames ? seconds * AuthoringFps : seconds;
        public float FromDisplayTime(float value) => DisplayInFrames ? value / AuthoringFps : value;
        string FormatTime(float seconds) => DisplayInFrames ? Mathf.RoundToInt(seconds * AuthoringFps) + " 帧" : seconds.ToString("0.###");
        string TimeDescription(float seconds) => DisplayInFrames ? FormatTime(seconds) + "（" + seconds.ToString("0.###") + " 秒）" : seconds.ToString("0.###") + " 秒";
        string RangeDescription(float start, float end) => DisplayInFrames ? Mathf.RoundToInt(start * AuthoringFps) + "～" + Mathf.RoundToInt(end * AuthoringFps) + " 帧（" + start.ToString("0.###") + "～" + end.ToString("0.###") + " 秒）" : start.ToString("0.###") + "～" + end.ToString("0.###") + " 秒";

        void BuildWorkspaceTools()
        {
            var tools = new Toolbar { name = "时间轴视图工具" };
            tools.style.flexWrap = Wrap.Wrap; tools.style.height = StyleKeyword.Auto; tools.style.flexShrink = 0;
            tools.Add(new ToolbarButton(FitTimeline) { text = "全段", tooltip = "恢复整个动作的时间范围" });
            tools.Add(new ToolbarButton(FocusSelection) { text = "聚焦", tooltip = "放大所选窗口；多选时查看整组" });
            zoomLabel = new Label("100%"); zoomLabel.style.minWidth = 42; tools.Add(zoomLabel);
            frameToggle = new ToolbarToggle { text = "帧", name = "时间轴帧数显示", tooltip = "切换标尺和右侧时间输入的秒／帧单位；帧率沿用动作集制作帧率" };
            frameToggle.RegisterValueChangedCallback(evt => DisplayInFrames = evt.newValue); tools.Add(frameToggle);
            var tracks = new ToolbarMenu { text = "显示轨道", name = "时间轴轨道筛选" };
            for (int i = 0; i < groupNames.Length; i++)
            {
                int group = i;
                tracks.menu.AppendAction(groupNames[i], _ => SetGroupVisible(group, !shownGroups[group]),
                    _ => shownGroups[group] ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            tracks.menu.AppendSeparator();
            tracks.menu.AppendAction("只看所选类别", _ => { onlySelectedGroup = !onlySelectedGroup; RefreshWorkspaceView(); },
                _ => onlySelectedGroup ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            tracks.menu.AppendAction("显示全部", _ => { onlySelectedGroup = false; for (int i = 0; i < shownGroups.Length; i++) shownGroups[i] = true; RefreshWorkspaceView(); });
            tools.Add(tracks);
            selectionCount = new Label { name = "时间轴多选摘要" }; selectionCount.style.marginLeft = 5; tools.Add(selectionCount);
            Add(tools);
        }
        void ConfigureWorkspaceGestures()
        {
            canvas.style.overflow = Overflow.Hidden;
            canvas.RegisterCallback<WheelEvent>(evt =>
            {
                if (action == null || evt.localMousePosition.x < Left) return;
                if (dragging || marqueeActive) { evt.StopPropagation(); return; }
                if (!evt.actionKey) return;
                SetZoom(viewZoom * Mathf.Exp(-evt.delta.y * .08f), evt.localMousePosition.x);
                evt.StopPropagation();
            });
            timelineNavigation = new CombatGraphNavigation(canvas,
                () => new Vector2(-viewStart / VisibleDuration * Width, 0),
                pan => { viewStart = -pan.x / Width * VisibleDuration; ClampView(); RefreshWorkspaceView(); },
                CancelWorkspaceGesture, (_, point) => ShowTimelineContextMenu(point));
            RegisterCallback<DetachFromPanelEvent>(_ => { timelineNavigation.Cancel(); CancelWorkspaceGesture(); });
        }
        void ShowTimelineContextMenu(Vector2 point)
        {
            var source = new DropdownMenu(); PopulateContextMenu(source, point);
            source.PrepareForDisplay(null);
            var menu = new GenericMenu();
            foreach (var item in source.MenuItems())
            {
                if (item is DropdownMenuSeparator separator) { menu.AddSeparator(separator.subMenuPath); continue; }
                if (!(item is DropdownMenuAction entry) || (entry.status & DropdownMenuAction.Status.Hidden) != 0) continue;
                if ((entry.status & DropdownMenuAction.Status.Disabled) != 0) menu.AddDisabledItem(new GUIContent(entry.name));
                else menu.AddItem(new GUIContent(entry.name), (entry.status & DropdownMenuAction.Status.Checked) != 0, () => entry.Execute());
            }
            if (source.MenuItems().Count > 0) menu.ShowAsContext();
        }
        void CancelWorkspaceGesture() { EndDrag(); EndMarquee(); }
        public void SetZoom(float value, float anchorX)
        {
            if (action == null || float.IsNaN(value) || float.IsInfinity(value)) return;
            EndDrag(); float anchor = Time(anchorX), proportion = Mathf.Clamp01((anchorX - Left) / Width);
            viewZoom = Mathf.Clamp(value, 1, Mathf.Max(1, Mathf.Min(64, action.duration / Frame)));
            viewStart = anchor - proportion * VisibleDuration; ClampView(); RefreshWorkspaceView();
        }
        public void PanTime(float seconds)
        { if (float.IsNaN(seconds) || float.IsInfinity(seconds)) return; EndDrag(); viewStart += seconds; ClampView(); RefreshWorkspaceView(); }
        public void FitTimeline() { EndDrag(); viewZoom = 1; viewStart = 0; RefreshWorkspaceView(); }
        public void FocusSelection()
        {
            if (action == null) return;
            var items = SelectedItems();
            bool focusEntries = items.Count > 0 && SelectedCameraKeyframe == null;
            float start = focusEntries ? items.Min(item => item.VisualStart) : track == CombatTimelineItem.Animation ? 0 : SelectedVisualRange.x;
            float end = focusEntries ? items.Max(item => item.Range.y) : track == CombatTimelineItem.Animation ? action.duration : SelectedVisualRange.y;
            float length = Mathf.Max(Frame * 6, (end - start) * 1.4f);
            viewZoom = Mathf.Clamp(action.duration / length, 1, 64);
            viewStart = (start + end - VisibleDuration) * .5f; ClampView();
            foreach (var item in items) shownGroups[GroupForRow(item.Row)] = true;
            EnsureSelectionTrackVisible(); RefreshWorkspaceView();
        }
        void ClampView()
        {
            if (action == null) { viewZoom = 1; viewStart = 0; return; }
            viewZoom = Mathf.Clamp(viewZoom, 1, Mathf.Max(1, Mathf.Min(64, action.duration / Frame)));
            viewStart = Mathf.Clamp(viewStart, 0, Mathf.Max(0, Duration - VisibleDuration));
        }
        void RefreshWorkspaceView()
        { if (canvas == null) return; UpdateLabels(); canvas.MarkDirtyRepaint(); }
        public void SetGroupVisible(int group, bool visible)
        {
            if (group < 0 || group >= shownGroups.Length) return;
            EndDrag(); shownGroups[group] = visible; RefreshWorkspaceView();
        }
        int GroupForRow(int row)
        {
            int branchIndex = row - BaseRowCount;
            if (branchIndex >= 0 && branchIndex < buffBranchEntries.Count)
                return buffBranchEntries[branchIndex].Kind == CombatTimelineItem.Window ? 1 : 2;
            if (row == ActivationRow || row == SyncRow || row >= FirstTrackingRow && row < SustainRow) return 0;
            if (row >= FirstWindowRow && row < AudioRow) return 1;
            if (row >= AudioRow && row < FirstBuffRow + BuffRowCount) return 2;
            return 3;
        }
        void BuildVisibleRows()
        {
            visibleRows.Clear();
            if (action == null) return;
            int selection = SelectionRow(), selectedGroup = selection > 0 ? GroupForRow(selection) : -1;
            var selectedGroups = new HashSet<int>(SelectedItems().Select(item => GroupForRow(item.Row)));
            if (selectedGroup >= 0) selectedGroups.Add(selectedGroup);
            int parentRow = buffBranchEntries.Count > 0 ? BuffBranchParentRow : -1;
            int baseRowCount = BaseRowCount;
            for (int row = 0; row < baseRowCount; row++)
            {
                int group = GroupForRow(row);
                if (row != 0 && (!shownGroups[group] || onlySelectedGroup && selectedGroups.Count > 0 && !selectedGroups.Contains(group))) continue;
                visibleRows.Add(row);
                // Branch rows have separate IDs and share their parent's position in the track order.
                if (row == parentRow)
                    for (int i = 0; i < buffBranchEntries.Count; i++) visibleRows.Add(baseRowCount + i);
            }
            if (zoomLabel != null) zoomLabel.text = Mathf.RoundToInt(viewZoom * 100) + "%";
            if (selectionCount != null) selectionCount.text = multiSelection.Count > 1 ? "已选 " + multiSelection.Count + " 项" : "";
        }
        int VisibleRow(int row) => visibleRows.IndexOf(row);
        float RowY(int row) => Top + VisibleRow(row) * Row;
        int RowAt(float y)
        {
            int index = Mathf.FloorToInt((y - Top) / Row);
            return index >= 0 && index < visibleRows.Count ? visibleRows[index] : -1;
        }
        void EnsureSelectionTrackVisible()
        {
            int row = SelectionRow(); if (row <= 0) return;
            int group = GroupForRow(row); if (shownGroups[group]) return;
            shownGroups[group] = true; UpdateLabels(); canvas.MarkDirtyRepaint();
        }
        void RevealTimeSelection()
        {
            if (action == null || track == CombatTimelineItem.Action || track == CombatTimelineItem.Animation || track == CombatTimelineItem.Activation) return;
            var range = SelectedVisualRange;
            if (range.y >= viewStart && range.x <= viewStart + VisibleDuration) return;
            viewStart = (range.x + range.y - VisibleDuration) * .5f; ClampView(); UpdateLabels();
        }
    }
}
