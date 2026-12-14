using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed class CombatRelationshipView : VisualElement
    {
        readonly VisualElement viewport, canvas, edgeLabels;
        readonly Label percent;
        readonly Button focus, newWindow;
        readonly VisualElement externalLinks;
        readonly Toggle relatedOnly;
        readonly List<Button> nodes = new List<Button>();
        readonly Dictionary<VisualElement, CombatGraphLayout.Connection> labelConnections = new Dictionary<VisualElement, CombatGraphLayout.Connection>();
        readonly CombatGraphNavigation navigation;
        CombatActionSet set;
        CombatGraphLayout graphLayout;
        CombatGraphDocument document;
        readonly Dictionary<string, Vector2> sessionPositions = new Dictionary<string, Vector2>();
        readonly Dictionary<string, Vector2> dragOriginalPositions = new Dictionary<string, Vector2>();
        string topology;
        string selectedTransitionId, selectedTransitionSource;
        float zoom = 1;
        Vector2 pan, nodeDown, nodeStart;
        int selected = -1, hovered = -1, nodePointer = -1, movingNode = -1;
        Button capturedNode;
        VisualElement capturedPort;
        IVisualElementScheduledItem viewSave;
        int edgePointer = -1, edgeSource = -1, edgeTarget = -1;
        Vector2 edgeEnd;
        bool fitPending = true, nodeMoved;
        int Active => hovered >= 0 ? hovered : selected;
        public event Action<int> Selected;
        public event Action<int, string> TransitionSelected;
        public event Action SelectionCleared;
        public event Action Changed;
        public event Action OpenInNewWindowRequested;
        public event Action<string> ExternalTargetRequested;
        public Func<string, string> ExternalTargetNameResolver { get; set; }
        public Func<string, string> ExternalTargetDescriptionResolver { get; set; }
        public string SelectedTransitionId => selectedTransitionId;
        public float Zoom => zoom;
        public Vector2 Pan => pan;
        public Rect NodeBounds { get; private set; }
        public CombatRelationshipView()
        {
            style.flexGrow = 1; style.minHeight = 130;
            var toolbar = new VisualElement(); toolbar.style.flexDirection = FlexDirection.Row; toolbar.style.flexWrap = Wrap.Wrap; Add(toolbar);
            toolbar.Add(new Button(() => SetZoom(zoom / 1.2f, viewport.contentRect.center)) { text = "缩小" });
            percent = new Label("100%"); percent.style.minWidth = 42; percent.style.unityTextAlign = TextAnchor.MiddleCenter; toolbar.Add(percent);
            toolbar.Add(new Button(() => SetZoom(zoom * 1.2f, viewport.contentRect.center)) { text = "放大" });
            toolbar.Add(new Button(() => SetZoom(1, viewport.contentRect.center)) { text = "原始比例" });
            toolbar.Add(new Button(FitAll) { text = "查看全貌" });
            focus = new Button(FocusSelected) { text = "聚焦所选", name = "聚焦所选动作" }; toolbar.Add(focus);
            var find = new Button { text = "查找", name = "动作关系图节点查找", tooltip = "用中文名称、英文别名或模组查找并定位动作" };
            find.clicked += () => UnityEditor.PopupWindow.Show(find.worldBound, new CombatGraphSearchPopup(SearchItems, id => FocusNode(id)));
            toolbar.Add(find);
            toolbar.Add(new Button(Relayout) { text = "重新布局", tooltip = "清除手动位置，按连接关系重新排列" });
            newWindow = new Button(() => OpenInNewWindowRequested?.Invoke()) { text = "在新窗口中打开", name = "动作关系图新窗口", tooltip = "在独立窗口中放大和编辑当前动作关系图" };
            newWindow.SetEnabled(false); toolbar.Add(newWindow);
            relatedOnly = new Toggle { text = "仅看关联", name = "仅看关联动作" }; toolbar.Add(relatedOnly);
            relatedOnly.RegisterValueChangedCallback(_ => { RefreshEmphasis(); FitAll(); });
            var help = new Label("左键选择、拖动节点或端口连线；滚轮缩放；右键拖动平移，右键单击连线管理规则。") { name = "关系图操作说明" };
            help.style.whiteSpace = WhiteSpace.Normal; help.style.fontSize = 11; Add(help);
            externalLinks = new VisualElement { name = "跨模组连接" };
            externalLinks.style.flexDirection = FlexDirection.Row; externalLinks.style.flexWrap = Wrap.Wrap;
            externalLinks.style.display = DisplayStyle.None; Add(externalLinks);
            viewport = new VisualElement { name = "关系图视口", focusable = true }; viewport.style.flexGrow = 1;
            viewport.style.overflow = Overflow.Hidden; viewport.style.backgroundColor = new Color(.065f, .08f, .105f); Add(viewport);
            canvas = new VisualElement { name = "关系图画布" }; canvas.style.position = Position.Absolute;
            canvas.style.transformOrigin = new TransformOrigin(0, 0); viewport.Add(canvas);
            canvas.generateVisualContent += Draw;
            edgeLabels = new VisualElement { name = "派生连线标签", pickingMode = PickingMode.Ignore };
            edgeLabels.style.position = Position.Absolute; edgeLabels.style.left = 0; edgeLabels.style.top = 0;
            var legend = new Label("青色：跳出所选　金色：跳入所选　灰色：其他派生") { name = "关系图图例" };
            legend.style.whiteSpace = WhiteSpace.Normal; legend.style.fontSize = 10; Add(legend);
            viewport.RegisterCallback<WheelEvent>(evt =>
            { SetZoom(zoom * Mathf.Exp(-evt.delta.y * .08f), evt.localMousePosition); evt.StopPropagation(); });
            navigation = new CombatGraphNavigation(viewport, () => pan, value => { pan = value; ApplyTransform(); SaveView(); },
                () => { EndNodeDrag(); EndEdgeDrag(); }, ShowContextMenu);
            viewport.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.target is VisualElement labelTarget && labelTarget.ClassListContains("派生标签")) return;
                bool node = evt.target is VisualElement target && target.GetFirstAncestorOfType<Button>() != null || evt.target is Button;
                if (!node)
                {
                    var link = HitConnection((Vector2)evt.localPosition);
                    if (link != null)
                    {
                        viewport.Focus(); ChooseTransition(link, false); evt.StopImmediatePropagation(); return;
                    }
                    ClearTransitionSelection(); viewport.Focus();
                }
            }, TrickleDown.TrickleDown);
            viewport.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (movingNode < 0) UpdateEdgeTooltip((Vector2)evt.localPosition);
            });
            viewport.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape)
                {
                    if (edgePointer >= 0) EndEdgeDrag();
                    else { EndPan(); ClearTransitionSelection(); }
                    evt.StopPropagation();
                }
                else if ((evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace) && !string.IsNullOrEmpty(selectedTransitionId))
                { DeleteTransition(FindSource(selectedTransitionSource), selectedTransitionId); evt.StopPropagation(); }
            });
            RegisterCallback<AttachToPanelEvent>(_ => Undo.undoRedoPerformed += OnUndoRedo);
            RegisterCallback<DetachFromPanelEvent>(_ => { Undo.undoRedoPerformed -= OnUndoRedo; EndPan(); EndNodeDrag(); EndEdgeDrag(); SavePendingView(); });
            viewport.RegisterCallback<GeometryChangedEvent>(_ => { if (fitPending) FitAll(); });
        }

        public void Bind(CombatActionSet value, int selectedIndex = -1)
        {
            EndPan(); EndNodeDrag(); EndEdgeDrag();
            int previousSelection = selected;
            bool changedAsset = set != value;
            if (changedAsset)
            {
                SavePendingView();
                fitPending = true; sessionPositions.Clear();
                document = CombatGraphDocument.For(value);
                selectedTransitionId = selectedTransitionSource = null;
                if (document && document.hasView && Finite(document.zoom) && document.zoom > 0 && Finite(document.pan.x) && Finite(document.pan.y))
                { zoom = Mathf.Clamp(document.zoom, .01f, 2.5f); pan = document.pan; fitPending = false; }
            }
            else RememberPositions();
            string next = value ? string.Join(";", (value.actions ?? new List<CombatAction>()).Select(action => action == null ? "空" : action.id + ":" + string.Join(",", EffectiveTransitions(value, action).Select(edge => edge.targetId)))) : "";
            bool changedTopology = changedAsset || topology != next || graphLayout == null;
            set = value; selected = set && selectedIndex >= 0 && selectedIndex < (set.actions?.Count ?? 0) ? selectedIndex : -1; hovered = -1;
            newWindow.SetEnabled(set);
            if (changedTopology)
            {
                graphLayout = new CombatGraphLayout(set); topology = next;
                RestorePositions();
                if (!document || !document.hasView) fitPending = true;
            }
            else
            {
                // Keep positions, but refresh data after Undo replaces serialized instances.
                foreach (var link in graphLayout.Connections)
                {
                    link.transitions.Clear();
                    link.transitions.AddRange(EffectiveTransitions(set, set.actions[link.source]).Where(edge => edge.targetId == set.actions[link.target].id));
                }
            }
            if (selected < 0 || set.actions[selected]?.id != selectedTransitionSource ||
                !EffectiveTransitions(set, set.actions[selected]).Any(edge => edge.id == selectedTransitionId))
                selectedTransitionId = selectedTransitionSource = null;
            canvas.Clear(); nodes.Clear();
            if (set) for (int i = 0; i < (set.actions?.Count ?? 0); i++) AddNode(i);
            canvas.Add(edgeLabels);
            UpdateCanvasBounds(); RefreshEmphasis();
            if (fitPending || relatedOnly.value && previousSelection != selected) FitAll(); else ApplyTransform();
        }

        public void ReloadLayout()
        {
            // Layout is shared between hosts; each host keeps its own camera position.
            float currentZoom = zoom; Vector2 currentPan = pan; bool currentFitPending = fitPending;
            EndNodeDrag(); EndEdgeDrag();
            sessionPositions.Clear(); document = CombatGraphDocument.For(set); graphLayout = null;
            Bind(set, selected);
            zoom = currentZoom; pan = currentPan; fitPending = currentFitPending; ApplyTransform();
        }

        void AddNode(int index)
        {
            var action = set.actions[index]; Rect rect = graphLayout.NodeRect(index);
            var node = new Button(() => SelectNode(index)) { name = "动作节点-" + index, userData = action?.id };
            node.style.position = Position.Absolute; node.style.left = rect.x; node.style.top = rect.y;
            node.style.width = rect.width; node.style.height = rect.height;
            node.style.marginLeft = node.style.marginRight = node.style.marginTop = node.style.marginBottom = 0;
            node.style.paddingLeft = node.style.paddingRight = 9; node.style.paddingTop = node.style.paddingBottom = 6;
            node.style.borderTopLeftRadius = node.style.borderTopRightRadius = node.style.borderBottomLeftRadius = node.style.borderBottomRightRadius = 5;
            node.style.borderLeftWidth = node.style.borderRightWidth = node.style.borderTopWidth = node.style.borderBottomWidth = 1;
            var title = new Label(action?.displayName ?? "无效动作") { pickingMode = PickingMode.Ignore, name = "节点名称" };
            title.style.fontSize = 12; title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.overflow = Overflow.Hidden; title.style.textOverflow = TextOverflow.Ellipsis; node.Add(title);
            var subtitle = new Label(action?.module ?? "") { pickingMode = PickingMode.Ignore, name = "节点模组" };
            subtitle.style.fontSize = 10; subtitle.style.overflow = Overflow.Hidden; subtitle.style.textOverflow = TextOverflow.Ellipsis; node.Add(subtitle);
            var counts = new Label($"跳入 {graphLayout.Incoming[index]} · 跳出 {graphLayout.Outgoing[index]}") { pickingMode = PickingMode.Ignore, name = "节点连接数" };
            counts.style.fontSize = 9; node.Add(counts);
            node.tooltip = $"{action?.displayName}\n{action?.module}\n{action?.aliases}\n跳入 {graphLayout.Incoming[index]} 条 · 跳出 {graphLayout.Outgoing[index]} 条";
            AddPort(node, index, false); AddPort(node, index, true);
            node.RegisterCallback<PointerEnterEvent>(_ => { hovered = index; RefreshEmphasis(); });
            node.RegisterCallback<PointerLeaveEvent>(_ => { if (hovered == index) { hovered = -1; RefreshEmphasis(); } });
            node.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 || IsPort(evt.target as VisualElement)) return;
                EndNodeDrag(); movingNode = index; nodePointer = evt.pointerId; capturedNode = node; nodeMoved = false;
                dragOriginalPositions.Clear();
                for (int i = 0; i < set.actions.Count; i++) if (set.actions[i] != null) dragOriginalPositions[set.actions[i].id] = graphLayout.NodeRect(i).position;
                nodeDown = GraphPoint(evt.position); nodeStart = graphLayout.NodeRect(index).position;
                node.Focus(); node.CapturePointer(nodePointer); evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            node.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (movingNode != index || !node.HasPointerCapture(evt.pointerId)) return;
                Vector2 delta = GraphPoint(evt.position) - nodeDown;
                if (!nodeMoved && (delta * zoom).sqrMagnitude < 16) return;
                nodeMoved = true; graphLayout.MoveNode(index, nodeStart + delta); Rect moved = graphLayout.NodeRect(index);
                node.style.left = moved.x; node.style.top = moved.y;
                UpdateCanvasBounds(); RefreshEdgeLabels(); canvas.MarkDirtyRepaint(); evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            node.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (movingNode != index || evt.button != 0) return;
                bool click = !nodeMoved;
                EndNodeDrag(); evt.StopImmediatePropagation();
                if (click) SelectNode(index);
                else { SavePositions("移动动作节点", dragOriginalPositions); NotifyChanged(); }
            }, TrickleDown.TrickleDown);
            node.RegisterCallback<PointerCancelEvent>(_ => EndNodeDrag());
            node.RegisterCallback<PointerCaptureOutEvent>(_ => { if (capturedNode == node) EndNodeDrag(); });
            nodes.Add(node); canvas.Add(node);
        }

        Vector2 GraphPoint(Vector3 position) => ((Vector2)viewport.WorldToLocal(position) - pan) / zoom;
        static List<ActionTransition> EffectiveTransitions(CombatActionSet owner, CombatAction action)
            => CombatComboRules.EffectiveTransitions(action, CombatComboRules.FindGroup(owner, action?.comboGroupId)).Where(edge => edge != null).ToList();
        void SelectNode(int index) { ClearTransitionSelection(); Selected?.Invoke(index); }
        IEnumerable<CombatGraphSearchItem> SearchItems()
        {
            foreach (var action in set?.actions ?? new List<CombatAction>())
                if (action != null) yield return new CombatGraphSearchItem(action.id, action.displayName ?? "未命名动作",
                    action.aliases + " " + action.module + " " + action.id);
        }
        public IReadOnlyList<string> SearchNodes(string query) => CombatGraphSearchPopup.Match(SearchItems(), query).Select(item => item.Id).ToList();
        public bool FocusNode(string id)
        {
            int index = FindSource(id); if (!ValidAction(index)) return false;
            selected = index; hovered = -1; ClearTransitionSelection(); RefreshEmphasis(); Selected?.Invoke(index);
            // Selection can synchronously rebind the graph from its host.
            index = FindSource(id); if (ValidAction(index) && graphLayout != null) Fit(graphLayout.NodeRect(index));
            return true;
        }
        public void ClearTransitionSelection()
        {
            bool changed = !string.IsNullOrEmpty(selectedTransitionId);
            selectedTransitionId = selectedTransitionSource = null;
            if (changed) RefreshEmphasis();
            SelectionCleared?.Invoke();
        }
        bool Neighbour(int index, int center) => index == center || graphLayout.Connections.Any(link => link.source == center && link.target == index || link.target == center && link.source == index);
        bool VisibleNode(int index) => !relatedOnly.value || selected < 0 || Neighbour(index, selected);
        bool VisibleLink(CombatGraphLayout.Connection link) => VisibleNode(link.source) && VisibleNode(link.target);
        bool TransitionSelectedOn(CombatGraphLayout.Connection link) => set.actions[link.source]?.id == selectedTransitionSource && link.transitions.Any(edge => edge.id == selectedTransitionId);
        bool Emphasized(CombatGraphLayout.Connection link) => TransitionSelectedOn(link) || link.source == Active || link.target == Active;
        static readonly Color OutColor = new Color(.25f, .82f, .74f), InColor = new Color(1, .72f, .35f);
        Color LinkColor(CombatGraphLayout.Connection link) => TransitionSelectedOn(link) ? new Color(.48f, .76f, 1) : link.source == Active ? OutColor : link.target == Active ? InColor : new Color(.38f, .45f, .53f, Active < 0 ? .8f : .3f);

        void RefreshEmphasis()
        {
            focus.SetEnabled(selected >= 0); relatedOnly.SetEnabled(selected >= 0);
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i]; bool active = i == Active, related = Active < 0 || Neighbour(i, Active);
                Color border = i == edgeTarget ? OutColor : i == selected ? new Color(.38f, .66f, .94f) : active ? Color.white : new Color(.25f, .3f, .37f);
                node.style.borderTopColor = node.style.borderBottomColor = node.style.borderLeftColor = node.style.borderRightColor = border;
                node.style.backgroundColor = i == selected ? new Color(.13f, .25f, .36f) : active ? new Color(.17f, .22f, .29f) : new Color(.105f, .13f, .17f);
                node.Q<Label>("节点名称").style.color = related ? new Color(.92f, .95f, 1) : new Color(.55f, .6f, .68f);
                node.Q<Label>("节点模组").style.color = new Color(.6f, .7f, .8f);
                node.Q<Label>("节点连接数").style.color = new Color(.48f, .57f, .67f);
                node.style.display = VisibleNode(i) ? DisplayStyle.Flex : DisplayStyle.None;
            }
            UpdateCanvasBounds(); RefreshEdgeLabels(); RefreshExternalTransitions(); canvas.MarkDirtyRepaint();
        }

        void UpdateCanvasBounds()
        {
            NodeBounds = BoundsFor(false);
            canvas.style.width = Mathf.Max(1, Mathf.Max(graphLayout.Bounds.xMax, NodeBounds.xMax) + 48); canvas.style.height = Mathf.Max(1, Mathf.Max(graphLayout.Bounds.yMax, NodeBounds.yMax) + 48);
        }

        Rect BoundsFor(bool selection)
        {
            bool first = true; Rect bounds = new Rect(0, 0, 1, 1);
            void Include(Vector2 min, Vector2 max)
            { bounds = first ? Rect.MinMaxRect(min.x, min.y, max.x, max.y) : Rect.MinMaxRect(Mathf.Min(bounds.xMin, min.x), Mathf.Min(bounds.yMin, min.y), Mathf.Max(bounds.xMax, max.x), Mathf.Max(bounds.yMax, max.y)); first = false; }
            for (int i = 0; i < nodes.Count; i++)
            {
                if (!VisibleNode(i) || selection && !Neighbour(i, selected)) continue;
                Rect rect = graphLayout.NodeRect(i); Include(rect.min, rect.max);
            }
            foreach (var link in graphLayout.Connections)
                if (VisibleLink(link) && (!selection || link.source == selected || link.target == selected))
                    foreach (Vector2 point in link.path) Include(point - Vector2.one * 12, point + Vector2.one * 12);
            foreach (var child in edgeLabels.Children()) if (child.userData is Rect rect) Include(rect.min, rect.max);
            return bounds;
        }

        public void SetZoom(float value, Vector2 anchor)
        {
            if (!Finite(value) || !Finite(anchor.x) || !Finite(anchor.y)) return;
            fitPending = false; value = Mathf.Clamp(value, .05f, 2.5f);
            Vector2 world = (anchor - pan) / zoom; zoom = value; pan = anchor - world * zoom; ApplyTransform();
            SaveView();
        }
        public void FitAll() => Fit(NodeBounds);
        public void FocusSelected() { if (selected >= 0) Fit(BoundsFor(true)); }
        public void Relayout()
        {
            EndNodeDrag();
            document = CombatGraphDocument.For(set, true);
            if (document)
            {
                Undo.RecordObject(document, "重新排列动作关系图"); document.positions.Clear(); document.hasView = false;
                EditorUtility.SetDirty(document); AssetDatabase.SaveAssetIfDirty(document);
            }
            sessionPositions.Clear(); graphLayout = null; fitPending = true; Bind(set, selected);
            NotifyChanged();
        }
        void Fit(Rect bounds)
        {
            Rect view = viewport.contentRect;
            // A hidden tab can report NaN geometry before its first layout. Wait for GeometryChanged.
            if (viewport.panel == null || !Finite(view) || !Finite(bounds) || view.width <= 1 || view.height <= 1)
            { fitPending = true; return; }
            fitPending = false;
            zoom = Mathf.Clamp(Mathf.Min(Mathf.Max(1, view.width - 32) / Mathf.Max(1, bounds.width), Mathf.Max(1, view.height - 32) / Mathf.Max(1, bounds.height)), .01f, 1);
            pan = view.center - bounds.center * zoom; ApplyTransform();
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Rect value) => Finite(value.x) && Finite(value.y) && Finite(value.width) && Finite(value.height);
        void ApplyTransform()
        {
            canvas.style.scale = new Scale(new Vector2(zoom, zoom)); canvas.style.translate = new Translate(pan.x, pan.y);
            percent.text = Mathf.RoundToInt(zoom * 100) + "%"; canvas.MarkDirtyRepaint();
        }
        void EndPan()
        { navigation?.Cancel(); }

        void ShowContextMenu(VisualElement target, Vector2 point)
        {
            if (target != null && labelConnections.TryGetValue(target, out var labelLink))
            { ChooseTransition(labelLink, true); return; }
            if (target is Button || target?.GetFirstAncestorOfType<Button>() != null) return;
            var link = HitConnection(point);
            if (link != null) ChooseTransition(link, true);
        }
        void EndNodeDrag()
        {
            var node = capturedNode; int captured = nodePointer; capturedNode = null; nodePointer = -1; movingNode = -1;
            if (node != null && captured >= 0 && node.HasPointerCapture(captured)) node.ReleasePointer(captured);
        }

        static bool IsPort(VisualElement element)
        {
            for (var current = element; current != null; current = current.parent)
                if (current.ClassListContains("动作端口")) return true;
            return false;
        }

        void AddPort(Button node, int index, bool output)
        {
            var port = new VisualElement
            {
                name = (output ? "动作输出端口-" : "动作输入端口-") + index,
                tooltip = output ? "拖到目标动作，创建新的派生" : "接收其他动作的派生"
            };
            port.AddToClassList("动作端口");
            port.style.position = Position.Absolute; port.style.top = 25; port.style.width = port.style.height = 12;
            if (output) port.style.right = -6; else port.style.left = -6;
            port.style.backgroundColor = output ? OutColor : InColor;
            port.style.borderTopLeftRadius = port.style.borderTopRightRadius = port.style.borderBottomLeftRadius = port.style.borderBottomRightRadius = 6;
            port.style.borderLeftWidth = port.style.borderRightWidth = port.style.borderTopWidth = port.style.borderBottomWidth = 1;
            port.style.borderLeftColor = port.style.borderRightColor = port.style.borderTopColor = port.style.borderBottomColor = new Color(.07f, .1f, .14f);
            node.Add(port);
            port.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                evt.StopImmediatePropagation();
                if (!output) return;
                EndPan(); EndNodeDrag(); EndEdgeDrag();
                edgeSource = index; edgePointer = evt.pointerId; capturedPort = port; edgeEnd = GraphPoint(evt.position);
                port.CapturePointer(edgePointer); viewport.Focus(); canvas.MarkDirtyRepaint();
            }, TrickleDown.TrickleDown);
            port.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (edgePointer != evt.pointerId || capturedPort != port) return;
                edgeEnd = GraphPoint(evt.position); edgeTarget = TargetAt(edgeEnd);
                RefreshEmphasis(); evt.StopImmediatePropagation();
            });
            port.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (edgePointer != evt.pointerId || capturedPort != port || evt.button != 0) return;
                int source = edgeSource, target = TargetAt(GraphPoint(evt.position));
                EndEdgeDrag(); evt.StopImmediatePropagation();
                if (target >= 0) CreateTransition(source, target);
            });
            port.RegisterCallback<PointerCancelEvent>(_ => EndEdgeDrag());
            port.RegisterCallback<PointerCaptureOutEvent>(_ => { if (capturedPort == port) EndEdgeDrag(); });
        }

        int TargetAt(Vector2 point)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                if (!VisibleNode(i) || set.actions[i] == null) continue;
                Rect rect = graphLayout.NodeRect(i); rect.xMin -= 12; rect.xMax += 12;
                if (rect.Contains(point)) return i;
            }
            return -1;
        }

        void EndEdgeDrag()
        {
            bool wasDragging = edgePointer >= 0;
            var port = capturedPort; int captured = edgePointer;
            capturedPort = null; edgePointer = edgeSource = edgeTarget = -1;
            if (port != null && captured >= 0 && port.HasPointerCapture(captured)) port.ReleasePointer(captured);
            if (wasDragging && graphLayout != null) RefreshEmphasis();
        }

        bool ValidAction(int index) => set && index >= 0 && index < (set.actions?.Count ?? 0) && set.actions[index] != null;
        int FindSource(string id) => set ? set.actions?.FindIndex(action => action != null && action.id == id) ?? -1 : -1;

        public ActionTransition CreateTransition(int source, int target)
        {
            if (!ValidAction(source) || !ValidAction(target)) return null;
            var action = set.actions[source];
            Undo.RecordObject(set, "添加动作派生");
            float duration = Finite(action.duration) && action.duration > 0 ? action.duration : .8f;
            var transition = new ActionTransition
            {
                displayName = "衔接“" + set.actions[target].displayName + "”", targetId = set.actions[target].id,
                start = duration * .35f, end = duration,
                sequence = new List<InputToken> { new InputToken { gesture = InputGesture.Press } }
            };
            action.transitions = action.transitions ?? new List<ActionTransition>(); action.transitions.Add(transition); EditorUtility.SetDirty(set);
            Bind(set, source); NotifyChanged(); SelectTransition(source, transition.id);
            return transition;
        }

        public bool DeleteTransition(int source, string id)
        {
            if (!ValidAction(source)) return false;
            var action = set.actions[source]; var transitions = action.transitions;
            int index = transitions?.FindIndex(edge => edge != null && edge.id == id) ?? -1;
            var inherited = index < 0 ? EffectiveTransitions(set, action).Find(edge => edge.id == id && !string.IsNullOrEmpty(edge.inheritedComboGroupId)) : null;
            if (index < 0 && inherited == null) return false;
            Undo.RecordObject(set, inherited == null ? "删除动作派生" : "本动作禁用共享窗口");
            if (index >= 0) transitions.RemoveAt(index);
            else
            {
                action.disabledSharedTransitionIds = action.disabledSharedTransitionIds ?? new List<string>();
                if (!action.disabledSharedTransitionIds.Contains(id)) action.disabledSharedTransitionIds.Add(id);
            }
            EditorUtility.SetDirty(set);
            if (selectedTransitionId == id) selectedTransitionId = selectedTransitionSource = null;
            Bind(set, source); NotifyChanged(); return true;
        }

        public bool SelectTransition(int source, string id)
        {
            if (!SetTransitionSelectionWithoutNotify(source, id)) return false;
            TransitionSelected?.Invoke(source, id); return true;
        }

        internal bool SetTransitionSelectionWithoutNotify(int source, string id)
        {
            if (!ValidAction(source) || !EffectiveTransitions(set, set.actions[source]).Any(edge => edge.id == id)) return false;
            selected = source; selectedTransitionSource = set.actions[source].id; selectedTransitionId = id;
            RefreshEmphasis(); return true;
        }

        public ActionTransition DuplicateTransition(int source, string id)
        {
            if (!ValidAction(source)) return null;
            var original = set.actions[source].transitions?.Find(edge => edge != null && edge.id == id);
            if (original == null) return null;
            Undo.RecordObject(set, "复制动作派生");
            var copy = original.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += "（副本）";
            set.actions[source].transitions.Add(copy); EditorUtility.SetDirty(set);
            Bind(set, source); NotifyChanged(); SelectTransition(source, copy.id); return copy;
        }
        public ActionTransition OverrideSharedTransition(int source, string id)
        {
            if (!ValidAction(source)) return null;
            var action = set.actions[source];
            var inherited = EffectiveTransitions(set, action).Find(edge => edge.id == id && !string.IsNullOrEmpty(edge.inheritedComboGroupId));
            if (inherited == null) return null;
            Undo.RecordObject(set, "转为本动作独立窗口");
            var copy = inherited.Copy(); copy.inheritedComboGroupId = null;
            action.transitions = action.transitions ?? new List<ActionTransition>(); action.transitions.Add(copy);
            EditorUtility.SetDirty(set); Bind(set, source); NotifyChanged(); SelectTransition(source, id); return copy;
        }
        public bool RestoreSharedTransition(int source, string id)
        {
            if (!ValidAction(source)) return false;
            var action = set.actions[source];
            var group = CombatComboRules.FindGroup(set, action.comboGroupId);
            if (group?.sharedTransitions?.Exists(edge => edge != null && edge.id == id) != true || action.transitions?.Exists(edge => edge != null && edge.id == id) != true) return false;
            Undo.RecordObject(set, "恢复组内共享窗口");
            action.transitions.RemoveAll(edge => edge != null && edge.id == id); action.disabledSharedTransitionIds?.RemoveAll(item => item == id);
            EditorUtility.SetDirty(set); Bind(set, source); NotifyChanged(); SelectTransition(source, id); return true;
        }

        void ChooseTransition(CombatGraphLayout.Connection link, bool context)
        {
            if (link.transitions.Count == 1 && !context) { SelectTransition(link.source, link.transitions[0].id); return; }
            var menu = new GenericMenu();
            var owner = set;
            for (int i = 0; i < link.transitions.Count; i++)
            {
                var edge = link.transitions[i]; string name = (edge.displayName ?? "未命名派生").Replace("/", "／"); string prefix = link.transitions.Count > 1 ? (i + 1) + " · " + name + "/" : "";
                int source = link.source; string id = edge.id;
                string sourceId = set.actions[source]?.id;
                bool CurrentSource() => set == owner && ValidAction(source) && set.actions[source].id == sourceId;
                bool shared = !string.IsNullOrEmpty(edge.inheritedComboGroupId);
                menu.AddItem(new GUIContent(context ? prefix + (shared ? "编辑组内共享窗口" : "编辑本动作独立窗口") : (i + 1) + " · " + name + (shared ? "（共享）" : "（独立）")), selectedTransitionId == id, () => { if (CurrentSource()) SelectTransition(source, id); });
                if (!context) continue;
                if (shared)
                    menu.AddItem(new GUIContent(prefix + "转为本动作独立窗口"), false, () => { if (CurrentSource()) OverrideSharedTransition(source, id); });
                else
                {
                    menu.AddItem(new GUIContent(prefix + "复制派生"), false, () => { if (CurrentSource()) DuplicateTransition(source, id); });
                    var group = CombatComboRules.FindGroup(set, set.actions[source].comboGroupId);
                    if (group?.sharedTransitions?.Exists(item => item != null && item.id == id) == true)
                        menu.AddItem(new GUIContent(prefix + "恢复组内共享窗口"), false, () => { if (CurrentSource()) RestoreSharedTransition(source, id); });
                }
                menu.AddItem(new GUIContent(prefix + (shared ? "本动作禁用此共享窗口" : "删除派生")), false, () => { if (CurrentSource()) DeleteTransition(source, id); });
            }
            menu.ShowAsContext();
        }

        IEnumerable<(int source, ActionTransition edge)> ExternalTransitions()
        {
            if (!set || set.actions == null) yield break;
            var ids = new HashSet<string>(set.actions.Where(action => action != null).Select(action => action.id));
            for (int i = 0; i < set.actions.Count; i++)
                if (set.actions[i] != null)
                    foreach (var edge in EffectiveTransitions(set, set.actions[i]))
                        if (edge != null && !ids.Contains(edge.targetId ?? "")) yield return (i, edge);
        }

        string ExternalName(string id) => string.IsNullOrEmpty(id) ? "未设置目标" : ExternalTargetNameResolver?.Invoke(id) ?? "未找到目标";

        void RefreshExternalTransitions()
        {
            externalLinks.Clear();
            var external = ExternalTransitions().Where(item => !relatedOnly.value || selected < 0 || item.source == selected).ToList();
            externalLinks.style.display = external.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            if (external.Count == 0) return;
            var title = new Label("外部／待配置连接："); title.style.unityTextAlign = TextAnchor.MiddleLeft; title.style.fontSize = 11; externalLinks.Add(title);
            foreach (var item in external)
            {
                int source = item.source; string id = item.edge.id, targetId = item.edge.targetId;
                string text = set.actions[source].displayName + " → " + ExternalName(targetId);
                string description = DescribeEdge(source, item.edge) + "\n" +
                    (string.IsNullOrEmpty(targetId) ? "尚未设置目标；点击编辑本派生。" : ExternalTargetNameResolver?.Invoke(targetId) == null ? "目标不存在或未装配；点击检查目标配置。" :
                    ExternalTargetDescriptionResolver?.Invoke(targetId) ?? "目标动作来自其他动作集；点击编辑本派生。");
                var group = new VisualElement(); group.style.flexDirection = FlexDirection.Row; externalLinks.Add(group);
                group.Add(new Button(() => SelectTransition(source, id)) { text = text, name = "跨模组派生-" + id, tooltip = description });
                if (ExternalTargetRequested != null && ExternalTargetNameResolver?.Invoke(targetId) != null)
                    group.Add(new Button(() => ExternalTargetRequested?.Invoke(targetId)) { text = "打开", name = "打开跨模组目标-" + id, tooltip = "打开目标动作所属的动作集" });
            }
        }

        void RememberPositions()
        {
            if (graphLayout == null) return;
            for (int i = 0; i < nodes.Count; i++)
                if (nodes[i].userData is string id && !string.IsNullOrEmpty(id)) sessionPositions[id] = graphLayout.NodeRect(i).position;
        }

        void RestorePositions()
        {
            if (!set || set.actions == null) return;
            var fixedNodes = new HashSet<int>();
            for (int i = 0; i < set.actions.Count; i++)
            {
                string id = set.actions[i]?.id; Vector2 position = Vector2.zero;
                if (string.IsNullOrEmpty(id)) continue;
                bool restored = document && document.TryGetPosition(id, out position);
                if (!restored) restored = sessionPositions.TryGetValue(id, out position);
                if (!restored || !Finite(position.x) || !Finite(position.y)) continue;
                graphLayout.MoveNode(i, position); fixedNodes.Add(i);
            }
            // Keep saved nodes where the author put them. Only a new node needs a free position.
            if (fixedNodes.Count == 0) return;
            for (int i = 0; i < set.actions.Count; i++)
            {
                if (fixedNodes.Contains(i)) continue;
                Vector2 origin = graphLayout.NodeRect(i).position, position = origin;
                for (int attempt = 0; attempt < 240; attempt++)
                {
                    var candidate = new Rect(position - Vector2.one * 12, CombatGraphLayout.NodeSize + Vector2.one * 24);
                    if (!fixedNodes.Any(other => candidate.Overlaps(graphLayout.NodeRect(other)))) break;
                    float angle = attempt * 2.399963f, radius = 80 * Mathf.Sqrt(attempt + 1);
                    position = origin + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                }
                graphLayout.MoveNode(i, position); fixedNodes.Add(i);
            }
        }

        void SavePositions(string undoName, IReadOnlyDictionary<string, Vector2> original)
        {
            document = CombatGraphDocument.For(set, true);
            if (document)
            {
                // Seed the first document with the pre-drag geometry so the first drag can be undone.
                if (document.positions.Count == 0 && original != null)
                    foreach (var pair in original) document.positions.Add(new CombatGraphDocument.NodePosition { actionId = pair.Key, position = pair.Value });
                Undo.RecordObject(document, undoName);
            }
            RememberPositions();
            if (!document) return;
            foreach (var pair in sessionPositions)
            {
                var saved = document.positions.FirstOrDefault(item => item.actionId == pair.Key);
                if (saved == null) { saved = new CombatGraphDocument.NodePosition { actionId = pair.Key }; document.positions.Add(saved); }
                saved.position = pair.Value;
            }
            EditorUtility.SetDirty(document); AssetDatabase.SaveAssetIfDirty(document);
        }

        void SaveView()
        {
            if (fitPending || !Finite(zoom) || !Finite(pan.x) || !Finite(pan.y)) return;
            document = CombatGraphDocument.For(set, true);
            if (!document) return;
            document.zoom = zoom; document.pan = pan; document.hasView = true;
            EditorUtility.SetDirty(document);
            // Wheel and pan events can arrive many times per frame; avoid an asset write for each one.
            viewSave?.Pause(); viewSave = schedule.Execute(SavePendingView).StartingIn(250);
        }

        void SavePendingView()
        {
            viewSave?.Pause(); viewSave = null;
            if (document && EditorUtility.IsDirty(document)) AssetDatabase.SaveAssetIfDirty(document);
        }

        void OnUndoRedo()
        {
            ReloadLayout(); NotifyChanged();
        }

        void NotifyChanged()
        {
            var changedSet = set;
            Changed?.Invoke(); CombatGraphChanges.Publish(changedSet, this);
        }

        void RefreshEdgeLabels()
        {
            edgeLabels.Clear(); labelConnections.Clear(); if (graphLayout == null) return;
            var placed = new List<Rect>();
            foreach (var link in graphLayout.Connections.Where(link => VisibleLink(link) && Emphasized(link)))
            {
                string text = link.transitions.Count == 1 ? (link.transitions[0].displayName ?? "未命名派生") + (string.IsNullOrEmpty(link.transitions[0].inheritedComboGroupId) ? "（独立）" : "（共享）") : link.transitions.Count + " 条派生";
                float width = Mathf.Clamp(text.Length * 11 + 16, 76, 154); Rect position = Rect.zero; bool found = false;
                foreach (float offset in new[] { 0f, -28, 28, -48, 48 })
                {
                    foreach (float fraction in new[] { .5f, .35f, .65f, .2f, .8f })
                    {
                        Vector2 point = PointOnPath(link.path, fraction);
                        Vector2 tangent = (PointOnPath(link.path, Mathf.Min(1, fraction + .01f)) - PointOnPath(link.path, Mathf.Max(0, fraction - .01f))).normalized;
                        point += new Vector2(-tangent.y, tangent.x) * offset;
                        position = new Rect(point.x - width * .5f, point.y - 10, width, 20);
                        if (Enumerable.Range(0, nodes.Count).Any(i => VisibleNode(i) && graphLayout.NodeRect(i).Overlaps(position)) || placed.Any(rect => rect.Overlaps(position))) continue;
                        found = true; break;
                    }
                    if (found) break;
                }
                if (!found) continue;
                var label = new Label(text) { tooltip = Describe(link), userData = position };
                label.AddToClassList("派生标签");
                label.style.position = Position.Absolute; label.style.left = position.x; label.style.top = position.y;
                label.style.width = width; label.style.height = 20; label.style.fontSize = 10;
                label.style.color = LinkColor(link); label.style.backgroundColor = new Color(.065f, .08f, .105f, .95f);
                label.style.unityTextAlign = TextAnchor.MiddleCenter; label.style.overflow = Overflow.Hidden; label.style.textOverflow = TextOverflow.Ellipsis;
                label.RegisterCallback<PointerDownEvent>(evt =>
                {
                    if (evt.button != 0) return;
                    viewport.Focus(); ChooseTransition(link, false); evt.StopImmediatePropagation();
                });
                labelConnections[label] = link;
                edgeLabels.Add(label); placed.Add(position);
            }
            UpdateCanvasBounds();
        }
        static Vector2 PointOnPath(Vector2[] path, float fraction)
        {
            float total = 0; for (int i = 1; i < path.Length; i++) total += Vector2.Distance(path[i - 1], path[i]);
            float remaining = total * fraction;
            for (int i = 1; i < path.Length; i++)
            {
                float length = Vector2.Distance(path[i - 1], path[i]);
                if (remaining <= length) return Vector2.Lerp(path[i - 1], path[i], remaining / Mathf.Max(.001f, length)); remaining -= length;
            }
            return path[path.Length - 1];
        }
        string Describe(CombatGraphLayout.Connection link) => set.actions[link.source].displayName + " → " + set.actions[link.target].displayName + "\n" +
            string.Join("\n", link.transitions.Select(edge => DescribeEdge(link.source, edge)));
        string DescribeEdge(int source, ActionTransition edge)
        {
            string input = string.Join(" → ", (edge.sequence ?? new List<InputToken>()).Where(token => token != null).Select(token =>
                token.gesture == InputGesture.Automatic ? CombatText.AutomaticTransitionName : InputName(token.key) + " " +
                ((int)token.gesture >= 0 && (int)token.gesture < CombatText.GestureNames.Length ? CombatText.GestureNames[(int)token.gesture] : "无效输入方式")));
            if (string.IsNullOrEmpty(input)) input = "未配置输入";
            string groupName = CombatComboRules.FindGroup(set, edge.inheritedComboGroupId)?.displayName;
            string scope = string.IsNullOrEmpty(edge.inheritedComboGroupId) ? "（本动作独立跳转）" : "（连招组“" + groupName + "”共享跳转）";
            string time = edge.IsAutomatic ? $"{edge.start:F3} 秒触发" : $"{edge.start:F2}～{edge.end:F2} 秒";
            return (edge.displayName ?? "未命名派生") + scope + "：" + input + " · " + time;
        }
        string InputName(string key)
        {
            var binding = set?.inputProfile?.bindings?.Find(item => item != null && item.key == key);
            if (string.IsNullOrWhiteSpace(key)) return "未设置输入";
            string name = !string.IsNullOrWhiteSpace(binding?.displayName) ? binding.displayName :
                key == "attack" ? "攻击" : key == "guard" ? "防御" : key == "dodge" ? "闪避" : key == "dash" ? "冲刺" : "自定义输入";
            return name + "（" + key + "）";
        }

        CombatGraphLayout.Connection HitConnection(Vector2 position)
        {
            if (graphLayout == null) return null; Vector2 point = (position - pan) / zoom;
            foreach (var link in graphLayout.Connections.Where(VisibleLink).OrderByDescending(TransitionSelectedOn).ThenByDescending(Emphasized))
                for (int i = 1; i < link.path.Length; i++)
                {
                    Vector2 from = link.path[i - 1], delta = link.path[i] - from;
                    float fraction = Mathf.Clamp01(Vector2.Dot(point - from, delta) / Mathf.Max(.001f, delta.sqrMagnitude));
                    if (Vector2.Distance(point, from + delta * fraction) * zoom > 6) continue;
                    return link;
                }
            return null;
        }

        void UpdateEdgeTooltip(Vector2 position)
        { var link = HitConnection(position); viewport.tooltip = link == null ? "" : Describe(link); }

        void Draw(MeshGenerationContext context)
        {
            if (!set || graphLayout == null) return;
            var painter = context.painter2D;
            foreach (var link in graphLayout.Connections.Where(VisibleLink).OrderBy(Emphasized))
            {
                Vector2[] path = link.path; bool active = Emphasized(link);
                painter.strokeColor = LinkColor(link); painter.lineWidth = active ? Mathf.Clamp(2.2f / zoom, 2, 5) : Mathf.Clamp(1.2f / zoom, 1, 3);
                painter.BeginPath(); painter.MoveTo(path[0]);
                for (int i = 1; i < path.Length - 1; i++)
                {
                    Vector2 corner = path[i]; float radius = Mathf.Min(8, Vector2.Distance(path[i - 1], corner) * .3f, Vector2.Distance(corner, path[i + 1]) * .3f);
                    Vector2 from = corner + (path[i - 1] - corner).normalized * radius, to = corner + (path[i + 1] - corner).normalized * radius;
                    painter.LineTo(from); painter.BezierCurveTo(Vector2.Lerp(from, corner, .65f), Vector2.Lerp(to, corner, .65f), to);
                }
                Vector2 end = path[path.Length - 1]; painter.LineTo(end); painter.Stroke();
                Vector2 direction = (end - path[path.Length - 2]).normalized, normal = new Vector2(-direction.y, direction.x);
                float arrow = Mathf.Clamp(9 / zoom, 9, 16);
                painter.fillColor = LinkColor(link); painter.BeginPath(); painter.MoveTo(end);
                painter.LineTo(end - direction * arrow + normal * arrow * .4f); painter.LineTo(end - direction * arrow - normal * arrow * .4f); painter.ClosePath(); painter.Fill();
            }
            if (edgeSource >= 0)
            {
                Rect source = graphLayout.NodeRect(edgeSource); Vector2 start = new Vector2(source.xMax, source.center.y);
                painter.strokeColor = edgeTarget >= 0 ? OutColor : new Color(.65f, .75f, .86f);
                painter.lineWidth = Mathf.Clamp(2 / zoom, 2, 5); painter.BeginPath(); painter.MoveTo(start);
                float distance = Mathf.Max(70, Mathf.Abs(edgeEnd.x - start.x) * .5f);
                painter.BezierCurveTo(start + Vector2.right * distance, edgeEnd - Vector2.right * distance, edgeEnd); painter.Stroke();
            }
        }
    }
}
