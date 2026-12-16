using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    internal sealed class CombatFieldHighlight
    {
        object target;
        string field;
        bool pending;
        double until;
        IVisualElementScheduledItem repaint;
        VisualElement overlay;

        public void Clear()
        {
            target = null;
            repaint?.Pause();
            overlay?.RemoveFromHierarchy();
            overlay = null;
        }

        public void Begin(IMGUIContainer inspector, object item, string name)
        {
            Clear();
            if (inspector == null || item == null || name == null) return;
            target = item;
            field = name;
            pending = true;
            until = EditorApplication.timeSinceStartup + 3;
            repaint = inspector.schedule.Execute(() =>
            {
                if (EditorApplication.timeSinceStartup >= until) Clear();
                inspector.MarkDirtyRepaint();
            }).Every(33);
        }

        public void Draw(IMGUIContainer inspector, object item, string name, ref Vector2 scroll)
        {
            if (Event.current.type != EventType.Repaint || target == null || !ReferenceEquals(item, target) || field != name) return;
            DrawLast(inspector, until, ref pending, ref scroll);
        }

        public static void DrawLast(IMGUIContainer inspector, double until, ref bool pending, ref Vector2 scroll)
        {
            var rect = GUILayoutUtility.GetLastRect();
            if (pending && inspector.contentRect.height > 0)
            {
                scroll.y = Mathf.Max(0, rect.center.y - inspector.contentRect.height * .5f);
                pending = false;
            }
            EditorGUI.DrawRect(rect, Pulse(until));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 3, rect.height), new Color(1f, .68f, .1f));
        }

        static Color Pulse(double end) => new Color(1f, .68f, .1f,
            .22f + .1f * Mathf.Cos((float)(end - EditorApplication.timeSinceStartup) * 10));

        public void Flash(VisualElement control)
        {
            Clear();
            if (control == null) return;
            overlay = new VisualElement { name = "配置定位高亮", pickingMode = PickingMode.Ignore };
            var style = overlay.style;
            style.position = Position.Absolute;
            style.left = style.right = style.top = style.bottom = 0;
            style.borderLeftWidth = 3;
            style.borderLeftColor = new Color(1f, .68f, .1f);
            control.hierarchy.Add(overlay);
            until = EditorApplication.timeSinceStartup + 3;
            repaint = overlay.schedule.Execute(() =>
            {
                if (EditorApplication.timeSinceStartup >= until) Clear();
                else style.backgroundColor = Pulse(until);
            }).Every(33);
        }
    }

    public enum CombatDiagnosticSeverity { Information, Warning, Error }

    /// <summary>A current authoring diagnostic. Replacing a group removes resolved messages.</summary>
    public sealed class CombatDiagnosticEntry
    {
        public string Id { get; }
        public CombatDiagnosticSeverity Severity { get; }
        public string Source { get; }
        public string Message { get; }
        public UnityEngine.Object Context { get; }
        public Action Locate { get; }
        public CombatDiagnosticEntry(string id, CombatDiagnosticSeverity severity, string source, string message,
            UnityEngine.Object context = null, Action locate = null)
        {
            if (!Enum.IsDefined(typeof(CombatDiagnosticSeverity), severity)) throw new ArgumentOutOfRangeException(nameof(severity));
            Message = message ?? ""; Source = source ?? ""; Id = string.IsNullOrEmpty(id) ? Source + "\n" + Message : id;
            Severity = severity; Context = context; Locate = locate;
        }
        public static CombatDiagnosticEntry Info(string id, string source, string message, UnityEngine.Object context = null, Action locate = null)
            => new CombatDiagnosticEntry(id, CombatDiagnosticSeverity.Information, source, message, context, locate);
        public static CombatDiagnosticEntry Warning(string id, string source, string message, UnityEngine.Object context = null, Action locate = null)
            => new CombatDiagnosticEntry(id, CombatDiagnosticSeverity.Warning, source, message, context, locate);
        public static CombatDiagnosticEntry Error(string id, string source, string message, UnityEngine.Object context = null, Action locate = null)
            => new CombatDiagnosticEntry(id, CombatDiagnosticSeverity.Error, source, message, context, locate);
        internal string Fingerprint => Id + "\n" + (int)Severity + "\n" + Source + "\n" + Message;
    }

    /// <summary>Console-style diagnostics with current-result groups, severity filters and full details.</summary>
    public sealed class CombatDiagnosticsPanel : VisualElement
    {
        sealed class Item
        {
            public string Group;
            public CombatDiagnosticEntry Entry;
            public string Key => Group + "\n" + Entry.Id;
        }
        readonly Dictionary<string, List<CombatDiagnosticEntry>> groups = new Dictionary<string, List<CombatDiagnosticEntry>>(StringComparer.Ordinal);
        readonly bool[] shown = { true, true, true };
        readonly ToolbarButton expand, all, information, warning, error;
        readonly Label summary, detailSource;
        readonly Image summaryIcon;
        readonly VisualElement body;
        readonly ScrollView rows;
        readonly TextField detailMessage;
        readonly Button locate, copy;
        readonly Dictionary<string, Button> rowViews = new Dictionary<string, Button>(StringComparer.Ordinal);
        string scope, selectedKey;
        bool expanded;
        VisualElement detailHost;
        List<Item> entries = new List<Item>();
        List<Item> visible = new List<Item>();
        public event Action<bool> ExpandedChanged;
        public event Action EntriesChanged;
        internal event Action ConfigurationLocated;
        public bool Expanded => expanded;
        internal bool AutoExpandOnProblems { get; set; } = true;
        public string Scope => scope;
        public int InformationCount => entries.Count(item => item.Entry.Severity == CombatDiagnosticSeverity.Information);
        public int WarningCount => entries.Count(item => item.Entry.Severity == CombatDiagnosticSeverity.Warning);
        public int ErrorCount => entries.Count(item => item.Entry.Severity == CombatDiagnosticSeverity.Error);
        public int TotalCount => entries.Count;
        public IReadOnlyList<CombatDiagnosticEntry> Entries => entries.Select(item => item.Entry).ToArray();
        public IReadOnlyList<CombatDiagnosticEntry> VisibleEntries => visible.Select(item => item.Entry).ToArray();
        public CombatDiagnosticEntry SelectedEntry => entries.FirstOrDefault(item => item.Key == selectedKey)?.Entry;

        public CombatDiagnosticsPanel()
        {
            name = "提示与问题面板";
            style.flexGrow = 1; style.minHeight = 26; style.flexShrink = 1;
            style.borderTopWidth = 1; style.borderTopColor = new Color(.3f, .3f, .3f);
            var toolbar = new Toolbar { name = "提示与问题工具栏" }; toolbar.style.flexShrink = 0; toolbar.style.minHeight = 26;
            expand = new ToolbarButton(() => SetExpanded(!expanded)) { name = "展开提示与问题", text = "Console ▸" };
            toolbar.Add(expand);
            all = new ToolbarButton(ShowAll) { name = "显示全部提示", text = "全部", tooltip = "显示所有等级的当前提示" }; toolbar.Add(all);
            information = Counter(CombatDiagnosticSeverity.Information, "信息", "信息提示计数"); toolbar.Add(information);
            warning = Counter(CombatDiagnosticSeverity.Warning, "警告", "黄色警告计数"); toolbar.Add(warning);
            error = Counter(CombatDiagnosticSeverity.Error, "错误", "红色错误计数"); toolbar.Add(error);
            summaryIcon = Icon(CombatDiagnosticSeverity.Information, 16); summaryIcon.name = "当前提示图标"; toolbar.Add(summaryIcon);
            summary = new Label { name = "当前提示摘要", tooltip = "点击消息行可查看完整原因，双击可定位配置" };
            summary.style.flexGrow = 1; summary.style.minWidth = 30; summary.style.overflow = Overflow.Hidden;
            summary.style.flexShrink = 1; summary.style.whiteSpace = WhiteSpace.NoWrap;
            summary.style.textOverflow = TextOverflow.Ellipsis; summary.style.unityTextAlign = TextAnchor.MiddleLeft;
            summary.RegisterCallback<PointerDownEvent>(evt => { if (evt.button == 0) { SetExpanded(true); evt.StopPropagation(); } });
            toolbar.Add(summary); Add(toolbar);
            body = CombatWorkbench.Split("提示列表详情分隔", 0, 380, TwoPaneSplitViewOrientation.Horizontal);
            body.style.flexGrow = 1; body.style.minHeight = 100;
            rows = new ScrollView { name = "提示与问题列表" }; rows.style.minWidth = 180; body.Add(rows);
            var details = new VisualElement { name = "提示与问题详情" }; details.style.minWidth = 180; details.style.paddingLeft = 7; details.style.paddingRight = 7;
            details.style.minHeight = 88; details.style.paddingBottom = 2;
            detailSource = new Label { name = "所选提示来源" }; detailSource.style.whiteSpace = WhiteSpace.NoWrap;
            detailSource.style.flexShrink = 0; detailSource.style.overflow = Overflow.Hidden; detailSource.style.textOverflow = TextOverflow.Ellipsis;
            detailSource.style.unityFontStyleAndWeight = FontStyle.Bold; detailSource.style.marginTop = 4; detailSource.style.height = 18; details.Add(detailSource);
            // Reserve the source and action rows; long multiline text scrolls within the remaining space.
            var messageArea = new VisualElement { name = "提示完整内容区域" };
            messageArea.style.flexGrow = 1; messageArea.style.flexBasis = 0; messageArea.style.minHeight = 40;
            messageArea.style.overflow = Overflow.Hidden; details.Add(messageArea);
            detailMessage = new TextField { name = "完整提示内容", multiline = true, isReadOnly = true };
            detailMessage.style.flexGrow = 1; detailMessage.style.flexBasis = 0; detailMessage.style.flexShrink = 1;
            detailMessage.style.minHeight = 0; detailMessage.style.maxHeight = Length.Percent(100); detailMessage.style.overflow = Overflow.Hidden;
            detailMessage.Q(className: "unity-text-field__input").style.minHeight = 0; messageArea.Add(detailMessage);
            var actions = new VisualElement { name = "提示详情操作" }; actions.style.flexDirection = FlexDirection.Row; actions.style.flexShrink = 0; actions.style.height = 24;
            locate = new Button(LocateSelected) { name = "定位提示配置", text = "定位配置", tooltip = "双击消息行也可定位" }; actions.Add(locate);
            copy = new Button(() => { if (SelectedEntry != null) EditorGUIUtility.systemCopyBuffer = SelectedEntry.Message; }) { name = "复制完整提示", text = "复制内容" }; actions.Add(copy);
            details.Add(actions); body.Add(details); Add(body);
            body.style.display = DisplayStyle.None; Refresh();
        }

        ToolbarButton Counter(CombatDiagnosticSeverity severity, string label, string elementName)
        {
            var button = new ToolbarButton(() => ShowSeverity(severity)) { name = elementName, tooltip = "展开并只显示" + label };
            button.style.flexDirection = FlexDirection.Row; button.style.alignItems = Align.Center;
            button.Add(Icon(severity, 14)); var count = new Label(label + " 0") { name = elementName + "文字" }; count.style.color = ColorFor(severity); button.Add(count);
            return button;
        }
        static string LevelName(CombatDiagnosticSeverity severity) => severity == CombatDiagnosticSeverity.Error ? "错误" : severity == CombatDiagnosticSeverity.Warning ? "警告" : "信息";
        static Color ColorFor(CombatDiagnosticSeverity severity)
            => severity == CombatDiagnosticSeverity.Error ? new Color(.95f, .4f, .38f) : severity == CombatDiagnosticSeverity.Warning ? new Color(.95f, .73f, .2f) : new Color(.58f, .75f, .94f);
        static Texture IconFor(CombatDiagnosticSeverity severity)
            => EditorGUIUtility.IconContent(severity == CombatDiagnosticSeverity.Error ? "console.erroricon.sml" : severity == CombatDiagnosticSeverity.Warning ? "console.warnicon.sml" : "console.infoicon.sml").image;
        static Image Icon(CombatDiagnosticSeverity severity, int size)
        {
            var image = new Image { image = IconFor(severity), scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            image.style.width = size; image.style.height = size; image.style.flexShrink = 0; image.style.marginRight = 4; return image;
        }
        bool InScope(string key) => string.IsNullOrEmpty(scope) || key.StartsWith(scope, StringComparison.Ordinal);

        public void SetGroup(string key, IEnumerable<CombatDiagnosticEntry> values)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("提示分组标识不能为空。", nameof(key));
            var replacement = (values ?? Enumerable.Empty<CombatDiagnosticEntry>()).Where(entry => entry != null && !string.IsNullOrWhiteSpace(entry.Message))
                .GroupBy(entry => entry.Id, StringComparer.Ordinal).Select(group => group.Last()).ToList();
            groups.TryGetValue(key, out var previous);
            var old = previous == null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(previous.Select(entry => entry.Fingerprint), StringComparer.Ordinal);
            bool same = previous != null && previous.Count == replacement.Count && previous.Zip(replacement, (before, after) =>
                before.Fingerprint == after.Fingerprint && ReferenceEquals(before.Context, after.Context) && (before.Locate != null) == (after.Locate != null)).All(value => value);
            if (same)
            {
                // Preserve row controls during repeated preview evaluations, while refreshing locate callbacks.
                groups[key] = replacement;
                var byId = replacement.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
                foreach (var item in entries.Where(item => item.Group == key))
                {
                    item.Entry = byId[item.Entry.Id];
                    if (rowViews.TryGetValue(item.Key, out var row)) row.userData = item.Entry;
                }
                return;
            }
            var newSevere = InScope(key) ? replacement
                .Where(entry => entry.Severity != CombatDiagnosticSeverity.Information && !old.Contains(entry.Fingerprint))
                .OrderByDescending(entry => entry.Severity).FirstOrDefault() : null;
            groups[key] = replacement;
            if (!InScope(key)) { EntriesChanged?.Invoke(); return; }
            if (newSevere != null)
            {
                // A hidden filter must not conceal a newly reported warning or error.
                foreach (var entry in replacement.Where(entry => entry.Severity != CombatDiagnosticSeverity.Information && !old.Contains(entry.Fingerprint))) shown[(int)entry.Severity] = true;
                selectedKey = key + "\n" + newSevere.Id;
            }
            Refresh();
            if (newSevere != null && AutoExpandOnProblems) SetExpanded(true);
            EntriesChanged?.Invoke();
        }
        public void ClearGroup(string key)
        {
            if (key != null && groups.Remove(key)) { if (InScope(key)) Refresh(); EntriesChanged?.Invoke(); }
        }
        public IReadOnlyList<CombatDiagnosticEntry> GetGroup(string key)
            => key != null && groups.TryGetValue(key, out var value) ? value.ToArray() : Array.Empty<CombatDiagnosticEntry>();
        public void SetScope(string prefix = null)
        {
            prefix = string.IsNullOrEmpty(prefix) ? null : prefix;
            if (scope == prefix) return;
            scope = prefix; selectedKey = null; ShowAll(false);
            if (AutoExpandOnProblems && (WarningCount > 0 || ErrorCount > 0)) SetExpanded(true);
            EntriesChanged?.Invoke();
        }
        public void SetExpanded(bool value)
        {
            if (expanded == value) return;
            expanded = value; body.style.display = value ? DisplayStyle.Flex : DisplayStyle.None;
            style.minHeight = value && detailHost == null ? 126 : 26;
            expand.text = value ? "Console ▾" : "Console ▸";
            ExpandedChanged?.Invoke(value);
        }
        // Reparent the existing details so filters, selection and locate callbacks stay in one panel.
        internal void SetDetailHost(VisualElement host)
        {
            detailHost=host;
            (host??this).Add(body);
            style.minHeight=expanded&&host==null?126:26;
        }
        public void SetSeverityVisible(CombatDiagnosticSeverity severity, bool value)
        {
            if (!Enum.IsDefined(typeof(CombatDiagnosticSeverity), severity)) throw new ArgumentOutOfRangeException(nameof(severity));
            shown[(int)severity] = value; Refresh();
        }
        public void ShowSeverity(CombatDiagnosticSeverity severity)
        {
            if (!Enum.IsDefined(typeof(CombatDiagnosticSeverity), severity)) throw new ArgumentOutOfRangeException(nameof(severity));
            for (int i = 0; i < shown.Length; i++) shown[i] = i == (int)severity;
            Refresh(); SetExpanded(true);
        }
        public void ShowAll() => ShowAll(true);
        void ShowAll(bool open)
        {
            for (int i = 0; i < shown.Length; i++) shown[i] = true;
            Refresh(); if (open) SetExpanded(true);
        }
        public bool SelectEntry(string group, string id)
        {
            string key = group + "\n" + id;
            if (!visible.Any(item => item.Key == key)) return false;
            selectedKey = key; RefreshSelection(); return true;
        }
        public void LocateSelected()
        {
            var entry = SelectedEntry; if (entry == null) return;
            if (entry.Locate != null)
            {
                entry.Locate();
                ConfigurationLocated?.Invoke();
            }
            else if (entry.Context) { Selection.activeObject = entry.Context; EditorGUIUtility.PingObject(entry.Context); }
        }

        void Refresh()
        {
            entries = groups.Where(pair => InScope(pair.Key)).OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .SelectMany(pair => pair.Value.Select(entry => new Item { Group = pair.Key, Entry = entry }))
                .OrderByDescending(item => item.Entry.Severity).ToList();
            visible = entries.Where(item => shown[(int)item.Entry.Severity]).ToList();
            information.Q<Label>("信息提示计数文字").text = "信息 " + InformationCount;
            warning.Q<Label>("黄色警告计数文字").text = "警告 " + WarningCount;
            error.Q<Label>("红色错误计数文字").text = "错误 " + ErrorCount;
            bool showingAll = shown.All(value => value);
            all.style.unityFontStyleAndWeight = showingAll ? FontStyle.Bold : FontStyle.Normal;
            information.Q<Label>("信息提示计数文字").style.unityFontStyleAndWeight = !showingAll && shown[0] ? FontStyle.Bold : FontStyle.Normal;
            warning.Q<Label>("黄色警告计数文字").style.unityFontStyleAndWeight = !showingAll && shown[1] ? FontStyle.Bold : FontStyle.Normal;
            error.Q<Label>("红色错误计数文字").style.unityFontStyleAndWeight = !showingAll && shown[2] ? FontStyle.Bold : FontStyle.Normal;
            var first = entries.FirstOrDefault();
            summary.text = first == null ? "暂无提示或问题" : LevelName(first.Entry.Severity) + " · " + first.Entry.Source + "：" + FirstLine(first.Entry.Message);
            summary.tooltip = first?.Entry.Message ?? "校验与预览结果显示在这里";
            summary.style.color = first == null ? new Color(.7f, .7f, .7f) : ColorFor(first.Entry.Severity);
            summaryIcon.style.display = first == null ? DisplayStyle.None : DisplayStyle.Flex;
            if (first != null) summaryIcon.image = IconFor(first.Entry.Severity);
            rows.Clear(); rowViews.Clear();
            if (!visible.Any(item => item.Key == selectedKey)) selectedKey = visible.FirstOrDefault()?.Key;
            for (int i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                var row = new Button(() => { selectedKey = item.Key; RefreshSelection(); }) { name = "诊断条目-" + i, userData = item.Entry, tooltip = item.Entry.Message };
                row.style.flexDirection = FlexDirection.Row; row.style.alignItems = Align.Center; row.style.minHeight = 30; row.style.overflow = Overflow.Hidden;
                row.style.marginTop = 0; row.style.marginBottom = 0; row.style.borderBottomWidth = 1; row.style.borderBottomColor = new Color(.23f, .23f, .23f);
                row.Add(Icon(item.Entry.Severity, 18));
                var text = new Label(LevelName(item.Entry.Severity) + " · " + item.Entry.Source + "：" + FirstLine(item.Entry.Message));
                text.style.flexGrow = 1; text.style.flexShrink = 1; text.style.minWidth = 0; text.style.whiteSpace = WhiteSpace.NoWrap;
                text.style.textOverflow = TextOverflow.Ellipsis; text.style.overflow = Overflow.Hidden;
                text.style.color = ColorFor(item.Entry.Severity); text.pickingMode = PickingMode.Ignore; row.Add(text);
                row.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button == 0 && evt.clickCount == 2) { selectedKey = item.Key; RefreshSelection(); LocateSelected(); evt.StopPropagation(); }
                });
                rows.Add(row); rowViews[item.Key] = row;
            }
            if (visible.Count == 0)
            {
                var empty = new Label(entries.Count == 0 ? "当前页面没有提示或问题。" : "当前等级没有提示，点击“全部”查看其他等级。") { name = "提示列表空状态" };
                empty.style.whiteSpace = WhiteSpace.Normal; empty.style.paddingLeft = 8; empty.style.paddingTop = 7; rows.Add(empty);
            }
            RefreshSelection();
        }
        static string FirstLine(string message) => (message ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        void RefreshSelection()
        {
            foreach (var row in rowViews)
            {
                if (row.Key == selectedKey) row.Value.style.backgroundColor = new Color(.19f, .29f, .37f);
                else row.Value.style.backgroundColor = StyleKeyword.Null;
            }
            var entry = SelectedEntry;
            detailSource.text = entry == null ? "选择消息查看完整原因" : LevelName(entry.Severity) + " · " + entry.Source;
            detailSource.tooltip = detailSource.text;
            detailSource.style.color = entry == null ? new Color(.7f, .7f, .7f) : ColorFor(entry.Severity);
            detailMessage.SetValueWithoutNotify(entry?.Message ?? "");
            locate.SetEnabled(entry != null && (entry.Context || entry.Locate != null)); copy.SetEnabled(entry != null);
        }
    }
}
