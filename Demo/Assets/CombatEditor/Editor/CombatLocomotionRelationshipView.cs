using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed class CombatLocomotionRelationshipView : VisualElement
    {
        readonly VisualElement viewport, canvas, edgeLabels;
        readonly Label percent;
        readonly Button focus;
        readonly Toggle relatedOnly;
        readonly List<Button> nodes = new List<Button>();
        readonly Dictionary<VisualElement, CombatGraphLayout.Connection> labelConnections = new Dictionary<VisualElement, CombatGraphLayout.Connection>();
        readonly CombatGraphNavigation navigation;
        CombatLocomotionProfile profile;
        CombatActionSet set; // Transient geometry adapter; never an asset.
        CombatGraphLayout graphLayout;
        CombatLocomotionGraphDocument document;
        readonly Dictionary<string, Vector2> sessionPositions = new Dictionary<string, Vector2>();
        readonly Dictionary<string, Vector2> dragOriginalPositions = new Dictionary<string, Vector2>();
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
        bool undoAttached;
        int Active => hovered >= 0 ? hovered : selected;
        public event Action<string> StateSelected;
        public event Action<string> TransitionSelected;
        public event Action<string, string> ConnectionRequested;
        public event Action<string> DeleteTransitionRequested;
        public event Action<string> DuplicateTransitionRequested;
        public string SelectedStateId => ValidState(selected) ? profile.states[selected].id : null;
        public string SelectedTransitionId => selectedTransitionId;
        public float Zoom => zoom;
        public Vector2 Pan => pan;
        public Rect NodeBounds { get; private set; }
        public CombatLocomotionRelationshipView()
        {
            style.flexGrow = 1; style.minHeight = 130;
            var toolbar = new VisualElement(); toolbar.style.flexDirection = FlexDirection.Row; toolbar.style.flexWrap = Wrap.Wrap; Add(toolbar);
            toolbar.Add(new Button(() => SetZoom(zoom / 1.2f, viewport.contentRect.center)) { text = "缩小" });
            percent = new Label("100%"); percent.style.minWidth = 42; percent.style.unityTextAlign = TextAnchor.MiddleCenter; toolbar.Add(percent);
            toolbar.Add(new Button(() => SetZoom(zoom * 1.2f, viewport.contentRect.center)) { text = "放大" });
            toolbar.Add(new Button(() => SetZoom(1, viewport.contentRect.center)) { text = "原始比例" });
            toolbar.Add(new Button(FrameAll) { text = "查看全貌" });
            focus = new Button(FrameSelection) { text = "聚焦所选", name = "聚焦所选移动状态" }; toolbar.Add(focus);
            var find = new Button { text = "查找", name = "移动关系图节点查找", tooltip = "用中文名称、英文别名或动画状态路径查找并定位" };
            find.clicked += () => UnityEditor.PopupWindow.Show(find.worldBound, new CombatGraphSearchPopup(SearchItems, id => FocusNode(id)));
            toolbar.Add(find);
            toolbar.Add(new Button(ResetLayout) { text = "重新布局", tooltip = "清除手动位置，按连接关系重新排列" });
            relatedOnly = new Toggle { text = "仅看关联", name = "仅看关联移动状态" }; toolbar.Add(relatedOnly);
            relatedOnly.RegisterValueChangedCallback(_ => { RefreshEmphasis(); FrameAll(); });
            var help = new Label("左键选择、拖动节点或端口连线；滚轮缩放；右键拖动平移，右键单击管理节点或转换。");
            help.style.whiteSpace = WhiteSpace.Normal; help.style.fontSize = 11; Add(help);
            viewport = new VisualElement { name = "移动关系图视口", focusable = true }; viewport.style.flexGrow = 1;
            viewport.style.overflow = Overflow.Hidden; viewport.style.backgroundColor = new Color(.065f, .08f, .105f); Add(viewport);
            canvas = new VisualElement { name = "移动关系图画布" }; canvas.style.position = Position.Absolute;
            canvas.style.transformOrigin = new TransformOrigin(0, 0); viewport.Add(canvas);
            canvas.generateVisualContent += Draw;
            edgeLabels = new VisualElement { name = "移动转换连线标签", pickingMode = PickingMode.Ignore };
            edgeLabels.style.position = Position.Absolute; edgeLabels.style.left = 0; edgeLabels.style.top = 0;
            var legend = new Label("青色：从所选状态出发　金色：进入所选状态　灰色：其他转换") { name = "关系图图例" };
            legend.style.whiteSpace = WhiteSpace.Normal; legend.style.fontSize = 10; Add(legend);
            viewport.RegisterCallback<WheelEvent>(evt =>
            { SetZoom(zoom * Mathf.Exp(-evt.delta.y * .08f), evt.localMousePosition); evt.StopPropagation(); });
            navigation = new CombatGraphNavigation(viewport, () => pan, value => { pan = value; ApplyTransform(); SaveView(); },
                () => { EndNodeDrag(); EndEdgeDrag(); }, ShowContextMenu);
            viewport.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                if (evt.target is VisualElement labelTarget && labelTarget.ClassListContains("移动转换标签")) return;
                bool node = evt.target is VisualElement target && target.GetFirstAncestorOfType<Button>() != null || evt.target is Button;
                if (!node)
                {
                    var link = HitConnection((Vector2)evt.localPosition);
                    if (link != null)
                    {
                        viewport.Focus(); ChooseTransition(link, false); evt.StopImmediatePropagation(); return;
                    }
                    selectedTransitionId = selectedTransitionSource = null; RefreshEmphasis(); viewport.Focus();
                }
            }, TrickleDown.TrickleDown);
            viewport.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (movingNode < 0) UpdateEdgeTooltip((Vector2)evt.localPosition);
            });
            viewport.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape) { CancelInteraction(); evt.StopPropagation(); }
                else if ((evt.keyCode == KeyCode.Delete || evt.keyCode == KeyCode.Backspace) && !string.IsNullOrEmpty(selectedTransitionId))
                { RequestDeleteTransition(selectedTransitionId); evt.StopPropagation(); }
            });
            RegisterCallback<AttachToPanelEvent>(_ =>
            {
                if (!undoAttached) { Undo.undoRedoPerformed += OnUndoRedo; undoAttached = true; }
                if (profile && graphLayout == null) Bind(profile, SelectedStateId, selectedTransitionId);
            });
            RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
            viewport.RegisterCallback<GeometryChangedEvent>(_ => { if (fitPending) FrameAll(); });
        }

        public void Bind(CombatLocomotionProfile value, string selectedStateId = null, string selectedRuleId = null)
        {
            EndPan(); EndNodeDrag(); EndEdgeDrag();
            int previousSelection = selected;
            bool changedAsset = profile != value;
            if (changedAsset)
            {
                SavePendingView(); fitPending = true; sessionPositions.Clear();
                document = CombatLocomotionGraphDocument.For(value);
                selectedTransitionId = selectedTransitionSource = null;
                if (document && document.hasView && Finite(document.zoom) && document.zoom > 0 && Finite(document.pan.x) && Finite(document.pan.y))
                { zoom = Mathf.Clamp(document.zoom, .01f, 2.5f); pan = document.pan; fitPending = false; }
            }
            else RememberPositions();
            DestroyGeometry(); profile = value;
            // Reuse geometry without coupling movement assets to executable combat actions.
            set = ScriptableObject.CreateInstance<CombatActionSet>(); set.hideFlags = HideFlags.HideAndDontSave;
            if (profile?.states != null)
                foreach (var state in profile.states)
                    set.actions.Add(state == null ? null : new CombatAction
                    { id = state.id, displayName = state.displayName, aliases = state.aliases, module = "动画层 " + state.layer });
            if (profile?.transitions != null)
                foreach (var rule in profile.transitions)
                {
                    if (rule == null) continue;
                    var source = set.Find(rule.sourceId);
                    if (source != null) source.transitions.Add(new ActionTransition { id = rule.id, targetId = rule.targetId, displayName = RuleLabel(rule) });
                }
            selected = FindSource(selectedStateId); hovered = -1;
            var selectedRule = profile && !string.IsNullOrEmpty(selectedRuleId) ? profile.FindTransition(selectedRuleId) : null;
            if (selectedRule != null && ValidState(FindSource(selectedRule.sourceId)))
            {
                selected = FindSource(selectedRule.sourceId);
                selectedTransitionId = selectedRule.id; selectedTransitionSource = selectedRule.sourceId;
            }
            else selectedTransitionId = selectedTransitionSource = null;
            graphLayout = new CombatGraphLayout(set); RestorePositions();
            canvas.Clear(); nodes.Clear();
            for (int i = 0; i < set.actions.Count; i++) AddNode(i);
            canvas.Add(edgeLabels); UpdateCanvasBounds(); RefreshEmphasis();
            if (fitPending || relatedOnly.value && previousSelection != selected) FrameAll(); else ApplyTransform();
        }

        public void Dispose()
        {
            if (undoAttached) { Undo.undoRedoPerformed -= OnUndoRedo; undoAttached = false; }
            EndPan(); EndNodeDrag(); EndEdgeDrag(); RememberPositions(); SavePendingView(); DestroyGeometry();
        }

        public void CancelInteraction()
        { EndPan(); EndNodeDrag(); EndEdgeDrag(); }

        void DestroyGeometry()
        {
            if (set) UnityEngine.Object.DestroyImmediate(set);
            set = null; graphLayout = null;
        }

        void AddNode(int index)
        {
            var action = set.actions[index]; Rect rect = graphLayout.NodeRect(index);
            var node = new Button(() => SelectState(action?.id)) { name = "移动状态节点-" + index, userData = action?.id };
            node.style.position = Position.Absolute; node.style.left = rect.x; node.style.top = rect.y;
            node.style.width = rect.width; node.style.height = rect.height;
            node.style.marginLeft = node.style.marginRight = node.style.marginTop = node.style.marginBottom = 0;
            node.style.paddingLeft = node.style.paddingRight = 9; node.style.paddingTop = node.style.paddingBottom = 6;
            node.style.borderTopLeftRadius = node.style.borderTopRightRadius = node.style.borderBottomLeftRadius = node.style.borderBottomRightRadius = 5;
            node.style.borderLeftWidth = node.style.borderRightWidth = node.style.borderTopWidth = node.style.borderBottomWidth = 1;
            var title = new Label(action?.displayName ?? "无效状态") { pickingMode = PickingMode.Ignore, name = "节点名称" };
            title.style.fontSize = 12; title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.overflow = Overflow.Hidden; title.style.textOverflow = TextOverflow.Ellipsis; node.Add(title);
            var subtitle = new Label(action?.module ?? "") { pickingMode = PickingMode.Ignore, name = "节点动画层" };
            subtitle.style.fontSize = 10; subtitle.style.overflow = Overflow.Hidden; subtitle.style.textOverflow = TextOverflow.Ellipsis; node.Add(subtitle);
            var counts = new Label($"跳入 {graphLayout.Incoming[index]} · 跳出 {graphLayout.Outgoing[index]}") { pickingMode = PickingMode.Ignore, name = "节点连接数" };
            counts.style.fontSize = 9; node.Add(counts);
            node.tooltip = $"{action?.displayName}\n{action?.module}\n{action?.aliases}\n跳入 {graphLayout.Incoming[index]} 条 · 跳出 {graphLayout.Outgoing[index]} 条";
            AddPort(node, index, false); AddPort(node, index, true);
            node.RegisterCallback<PointerEnterEvent>(_ => { hovered = index; RefreshEmphasis(); });
            node.RegisterCallback<PointerLeaveEvent>(_ => { if (hovered == index) { hovered = -1; RefreshEmphasis(); } });
            node.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (IsPort(evt.target as VisualElement)) return;
                if (evt.button != 0) return;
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
                if (nodeMoved) SavePositions("移动状态节点", dragOriginalPositions);
                EndNodeDrag(); evt.StopImmediatePropagation();
                if (click) SelectState(action?.id);
            }, TrickleDown.TrickleDown);
            node.RegisterCallback<PointerCancelEvent>(_ => EndNodeDrag());
            node.RegisterCallback<PointerCaptureOutEvent>(_ => { if (capturedNode == node) EndNodeDrag(); });
            nodes.Add(node); canvas.Add(node);
        }

        Vector2 GraphPoint(Vector3 position) => ((Vector2)viewport.WorldToLocal(position) - pan) / zoom;
        bool Neighbour(int index, int center) => index == center || graphLayout.Connections.Any(link => link.source == center && link.target == index || link.target == center && link.source == index);
        bool VisibleNode(int index) => !relatedOnly.value || selected < 0 || Neighbour(index, selected);
        bool VisibleLink(CombatGraphLayout.Connection link) => VisibleNode(link.source) && VisibleNode(link.target);
        bool TransitionSelectedOn(CombatGraphLayout.Connection link) => set.actions[link.source]?.id == selectedTransitionSource && link.transitions.Any(edge => edge.id == selectedTransitionId);
        bool Emphasized(CombatGraphLayout.Connection link) => TransitionSelectedOn(link) || link.source == Active || link.target == Active;
        static readonly Color OutColor = new Color(.25f, .82f, .74f), InColor = new Color(1, .72f, .35f);
        Color LinkColor(CombatGraphLayout.Connection link) => TransitionSelectedOn(link) ? new Color(.48f, .76f, 1) : link.source == Active ? OutColor : link.target == Active ? InColor : new Color(.38f, .45f, .53f, Active < 0 ? .8f : .3f);

        void RefreshEmphasis()
        {
            if (graphLayout == null) return;
            focus.SetEnabled(selected >= 0); relatedOnly.SetEnabled(selected >= 0);
            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i]; bool active = i == Active, related = Active < 0 || Neighbour(i, Active);
                Color border = i == edgeTarget ? OutColor : i == selected ? new Color(.38f, .66f, .94f) : active ? Color.white : new Color(.25f, .3f, .37f);
                node.style.borderTopColor = node.style.borderBottomColor = node.style.borderLeftColor = node.style.borderRightColor = border;
                node.style.backgroundColor = i == selected ? new Color(.13f, .25f, .36f) : active ? new Color(.17f, .22f, .29f) : new Color(.105f, .13f, .17f);
                node.Q<Label>("节点名称").style.color = related ? new Color(.92f, .95f, 1) : new Color(.55f, .6f, .68f);
                node.Q<Label>("节点动画层").style.color = new Color(.6f, .7f, .8f);
                node.Q<Label>("节点连接数").style.color = new Color(.48f, .57f, .67f);
                node.style.display = VisibleNode(i) ? DisplayStyle.Flex : DisplayStyle.None;
            }
            UpdateCanvasBounds(); RefreshEdgeLabels(); canvas.MarkDirtyRepaint();
        }

        void UpdateCanvasBounds()
        {
            if (graphLayout == null) { NodeBounds = new Rect(0, 0, 1, 1); return; }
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
        public void FrameAll() => Fit(NodeBounds);
        public void FrameSelection() { if (selected >= 0) Fit(BoundsFor(true)); }
        public void ResetLayout()
        {
            EndNodeDrag();
            document = CombatLocomotionGraphDocument.For(profile, true);
            if (document)
            {
                Undo.RecordObject(document, "重新排列移动关系图"); document.positions.Clear(); document.hasView = false;
                EditorUtility.SetDirty(document); AssetDatabase.SaveAssetIfDirty(document);
            }
            sessionPositions.Clear(); graphLayout = null; fitPending = true; Bind(profile, SelectedStateId, selectedTransitionId);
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
            var node = target as Button ?? target?.GetFirstAncestorOfType<Button>();
            int index = nodes.IndexOf(node);
            if (index >= 0) { SelectState(profile.states[index]?.id); ChooseStateMenu(index); return; }
            var link = HitConnection(point);
            if (link != null) { ChooseTransition(link, true); return; }
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("查看全貌"), false, FrameAll);
            menu.AddItem(new GUIContent("重新布局"), false, ResetLayout);
            menu.ShowAsContext();
        }
        void EndNodeDrag()
        {
            var node = capturedNode; int captured = nodePointer; capturedNode = null; nodePointer = -1; movingNode = -1;
            if (node != null && captured >= 0 && node.HasPointerCapture(captured)) node.ReleasePointer(captured);
        }

        static bool IsPort(VisualElement element)
        {
            for (var current = element; current != null; current = current.parent)
                if (current.ClassListContains("移动状态端口")) return true;
            return false;
        }

        void AddPort(Button node, int index, bool output)
        {
            var port = new VisualElement
            {
                name = (output ? "移动状态输出端口-" : "移动状态输入端口-") + index,
                tooltip = output ? "拖到目标状态，创建新的转换规则" : "接收其他状态的转换规则"
            };
            port.AddToClassList("移动状态端口");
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
                if (target >= 0) RequestConnection(set.actions[source]?.id, set.actions[target]?.id);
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

        bool ValidState(int index) => profile && profile.states != null && index >= 0 && index < profile.states.Count && profile.states[index] != null;
        int FindSource(string id) => set && !string.IsNullOrEmpty(id) ? set.actions.FindIndex(action => action != null && action.id == id) : -1;

        public bool SelectState(string id)
        {
            int index = FindSource(id); if (!ValidState(index)) return false;
            selected = index; selectedTransitionId = selectedTransitionSource = null;
            RefreshEmphasis(); StateSelected?.Invoke(id); return true;
        }

        IEnumerable<CombatGraphSearchItem> SearchItems()
        {
            foreach (var state in profile?.states ?? new List<CombatLocomotionStateBinding>())
                if (state != null) yield return new CombatGraphSearchItem(state.id, state.displayName ?? "未命名移动状态",
                    state.aliases + " " + state.stateFullPath + " " + state.footstepProfile?.displayName + " " + state.footstepProfile?.aliases + " " + state.id);
        }
        public IReadOnlyList<string> SearchNodes(string query) => CombatGraphSearchPopup.Match(SearchItems(), query).Select(item => item.Id).ToList();
        public bool FocusNode(string id)
        {
            if (!SelectState(id)) return false;
            int index = FindSource(id); if (ValidState(index) && graphLayout != null) Fit(graphLayout.NodeRect(index));
            return true;
        }

        public bool SelectTransition(string id)
        {
            var rule = profile && !string.IsNullOrEmpty(id) ? profile.FindTransition(id) : null;
            int source = rule == null ? -1 : FindSource(rule.sourceId);
            if (!ValidState(source)) return false;
            selected = source; selectedTransitionSource = rule.sourceId; selectedTransitionId = id;
            RefreshEmphasis(); TransitionSelected?.Invoke(id); return true;
        }

        public bool RequestConnection(string sourceId, string targetId)
        {
            if (!ValidState(FindSource(sourceId)) || !ValidState(FindSource(targetId))) return false;
            ConnectionRequested?.Invoke(sourceId, targetId); return true;
        }

        public bool RequestDeleteTransition(string id)
        {
            if (!profile || string.IsNullOrEmpty(id) || profile.FindTransition(id) == null) return false;
            DeleteTransitionRequested?.Invoke(id); return true;
        }

        public bool RequestDuplicateTransition(string id)
        {
            if (!profile || string.IsNullOrEmpty(id) || profile.FindTransition(id) == null) return false;
            DuplicateTransitionRequested?.Invoke(id); return true;
        }

        void ChooseTransition(CombatGraphLayout.Connection link, bool context)
        {
            if (link.transitions.Count == 1 && !context) { SelectTransition(link.transitions[0].id); return; }
            var menu = new GenericMenu();
            for (int i = 0; i < link.transitions.Count; i++)
            {
                var edge = link.transitions[i]; string name = (edge.displayName ?? "未命名转换").Replace("/", "／");
                string prefix = link.transitions.Count > 1 ? (i + 1) + " · " + name + "/" : ""; string id = edge.id;
                menu.AddItem(new GUIContent(context ? prefix + "编辑转换" : (i + 1) + " · " + name), selectedTransitionId == id, () => SelectTransition(id));
                if (!context) continue;
                menu.AddItem(new GUIContent(prefix + "复制转换"), false, () => RequestDuplicateTransition(id));
                menu.AddItem(new GUIContent(prefix + "删除转换"), false, () => RequestDeleteTransition(id));
            }
            menu.ShowAsContext();
        }

        void ChooseStateMenu(int source)
        {
            if (!ValidState(source)) return;
            var menu = new GenericMenu(); string sourceId = profile.states[source].id;
            for (int i = 0; i < profile.states.Count; i++)
            {
                var target = profile.states[i]; if (target == null || string.IsNullOrEmpty(target.id)) continue; string targetId = target.id;
                menu.AddItem(new GUIContent("添加转换到/" + (i + 1) + " · " + (target.displayName ?? "未命名状态").Replace("/", "／")), false,
                    () => RequestConnection(sourceId, targetId));
            }
            if (profile.transitions != null)
            {
                int number = 0;
                foreach (var rule in profile.transitions.Where(rule => rule != null && rule.sourceId == sourceId))
                {
                    string id = rule.id, prefix = "已有出口/" + (++number) + " · " + RuleLabel(rule).Replace("/", "／") + "/";
                    menu.AddItem(new GUIContent(prefix + "编辑转换"), id == selectedTransitionId, () => SelectTransition(id));
                    menu.AddItem(new GUIContent(prefix + "复制转换"), false, () => RequestDuplicateTransition(id));
                    menu.AddItem(new GUIContent(prefix + "删除转换"), false, () => RequestDeleteTransition(id));
                }
            }
            menu.ShowAsContext();
        }

        static string IntentName(string intent)
        {
            switch ((intent ?? "").Trim().ToLowerInvariant())
            {
                case "walk": return "走路";
                case "run": return "跑步";
                case "sprint": return "冲刺";
                case "turn": case "turnaround": return "转身";
                case "crouch": return "下蹲";
                case "stand": case "standup": return "站起";
                case "stop": case "idle": return "停止移动";
                case "jump": return "跳跃";
                case "dodge": return "闪避";
                case "land": return "落地";
                case "": return "任意意图";
                default: return intent;
            }
        }

        static string RuleLabel(CombatLocomotionTransitionRule rule) => (rule.enabled ? "" : "停用 · ") +
            (string.IsNullOrEmpty(rule.displayName) ? IntentName(rule.intentId) : rule.displayName);

        void RememberPositions()
        {
            if (graphLayout == null || !set) return;
            for (int i = 0; i < nodes.Count && i < set.actions.Count; i++)
                if (nodes[i].userData is string id && !string.IsNullOrEmpty(id)) sessionPositions[id] = graphLayout.NodeRect(i).position;
        }

        void RestorePositions()
        {
            if (!set) return;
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
            document = CombatLocomotionGraphDocument.For(profile, true);
            if (document)
            {
                // Seed the first document with the pre-drag geometry so the first drag can be undone.
                if (document.positions.Count == 0 && original != null)
                    foreach (var pair in original) document.positions.Add(new CombatLocomotionGraphDocument.NodePosition { stateId = pair.Key, position = pair.Value });
                Undo.RecordObject(document, undoName);
            }
            RememberPositions();
            if (!document) return;
            foreach (var pair in sessionPositions)
            {
                var saved = document.positions.FirstOrDefault(item => item.stateId == pair.Key);
                if (saved == null) { saved = new CombatLocomotionGraphDocument.NodePosition { stateId = pair.Key }; document.positions.Add(saved); }
                saved.position = pair.Value;
            }
            EditorUtility.SetDirty(document); AssetDatabase.SaveAssetIfDirty(document);
        }

        void SaveView()
        {
            if (fitPending || !Finite(zoom) || !Finite(pan.x) || !Finite(pan.y)) return;
            document = CombatLocomotionGraphDocument.For(profile, true);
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
            document = CombatLocomotionGraphDocument.For(profile);
            if (document) sessionPositions.Clear(); else RememberPositions();
            graphLayout = null;
            Bind(profile, SelectedStateId, selectedTransitionId);
        }

        void RefreshEdgeLabels()
        {
            edgeLabels.Clear(); labelConnections.Clear(); if (graphLayout == null) return;
            var placed = new List<Rect>();
            foreach (var link in graphLayout.Connections.Where(link => VisibleLink(link) && Emphasized(link)))
            {
                string text = link.transitions.Count == 1 ? link.transitions[0].displayName : link.transitions.Count + " 条转换";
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
                label.AddToClassList("移动转换标签");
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
            string.Join("\n", link.transitions.Select(edge =>
            {
                var rule = profile.FindTransition(edge.id);
                return rule == null ? "未找到转换规则" : RuleLabel(rule) + " · 意图：" + IntentName(rule.intentId) + " · 优先级：" + rule.priority;
            }));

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
