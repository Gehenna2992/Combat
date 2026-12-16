using System;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    // Each window owns its views and selection, while edits use the original assets.
    internal sealed class CombatGraphWindow : EditorWindow
    {
        [SerializeField] CombatActionSet actionSet;
        [SerializeField] CombatBehaviorTree behaviorTree;
        [SerializeField] bool treeMode;
        [SerializeField] string actionId, transitionId, nodeId;
        [SerializeField] bool showInspector = true;
        CombatRelationshipView relationships;
        CombatBehaviorTreeView tree;
        CombatTimeline selection;
        IMGUIContainer inspector;
        Label heading, context;
        TwoPaneSplitView split;
        VisualElement config;
        CombatDiagnosticsPanel diagnostics;
        readonly CombatFieldHighlight highlight = new CombatFieldHighlight();
        Vector2 scroll;

        internal static CombatGraphWindow OpenRelationships(CombatActionSet set, string actionId = null, string transitionId = null)
        {
            var window = CreateInstance<CombatGraphWindow>();
            window.actionSet = set; window.actionId = actionId; window.transitionId = transitionId;
            window.OpenGraph(); return window;
        }

        internal static CombatGraphWindow OpenBehaviorTree(CombatBehaviorTree tree, CombatActionSet actions, string nodeId = null)
        {
            var window = CreateInstance<CombatGraphWindow>();
            window.treeMode = true; window.behaviorTree = tree; window.actionSet = actions; window.nodeId = nodeId;
            window.OpenGraph(); return window;
        }

        void OpenGraph()
        {
            minSize = new Vector2(640, 420);
            titleContent = new GUIContent(treeMode ? "行为树" : "动作关系图");
            position = new Rect(100, 100, 1200, 800);
            Show();
        }

        void OnEnable()
        {
            CombatGraphChanges.Changed += OnGraphChanged;
            Undo.undoRedoPerformed += OnUndoRedo;
            ChineseInspector.ReferenceChanged += OnReferenceChanged;
        }

        void OnDisable()
        {
            CombatGraphChanges.Changed -= OnGraphChanged;
            Undo.undoRedoPerformed -= OnUndoRedo;
            ChineseInspector.ReferenceChanged -= OnReferenceChanged;
            rootVisualElement.Clear();
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            minSize = new Vector2(640, 420);
            titleContent = new GUIContent(treeMode ? "行为树" : "动作关系图");
            var toolbar = new Toolbar { name = "图窗口工具栏" };
            toolbar.style.flexWrap = Wrap.Wrap; toolbar.style.height = StyleKeyword.Auto;
            context = new Label(); context.style.flexGrow = 1; context.style.unityTextAlign = TextAnchor.MiddleLeft;
            toolbar.Add(context);
            toolbar.Add(new ToolbarButton(Save) { text = "保存与校验" });
            toolbar.Add(new ToolbarButton(() => { var asset = treeMode ? (UnityEngine.Object)behaviorTree : actionSet; if (asset) EditorGUIUtility.PingObject(asset); }) { text = "定位资产" });
            var toggle = new ToolbarToggle { text = "配置", value = showInspector, name = "显示图配置" };
            toggle.RegisterValueChangedCallback(e => { showInspector = e.newValue; UpdateInspectorVisibility(); }); toolbar.Add(toggle);
            CombatWindowControls.Add(this, toolbar);
            rootVisualElement.Add(toolbar);

            split = new TwoPaneSplitView(1, 330, TwoPaneSplitViewOrientation.Horizontal) { name = "图窗口配置分隔" };
            split.style.flexGrow = 1; rootVisualElement.Add(split);
            var canvas = new VisualElement(); canvas.style.minWidth = 240; split.Add(canvas);
            config = new VisualElement { name = "图窗口配置" }; config.style.minWidth = 280; split.Add(config);
            heading = new Label(); heading.style.unityFontStyleAndWeight = FontStyle.Bold; heading.style.whiteSpace = WhiteSpace.Normal;
            heading.style.marginLeft = 8; heading.style.marginTop = 8; config.Add(heading);
            inspector = new IMGUIContainer(DrawInspector); inspector.style.flexGrow = 1; config.Add(inspector);

            if (treeMode)
            {
                tree = new CombatBehaviorTreeView(); canvas.Add(tree);
                tree.Q("行为树新窗口").style.display = DisplayStyle.None;
                tree.schedule.Execute(tree.ObservePlay).Every(70);
                tree.Selected += id => { ShowInspector(); nodeId = id; tree.SetSelectionWithoutNotify(id); scroll = Vector2.zero; UpdateHeader(); };
                tree.Changed += () => { nodeId = tree.SelectedId; Refresh(); };
            }
            else
            {
                selection = new CombatTimeline();
                selection.Changed += () => { transitionId = selection.SelectionKind == CombatTimelineItem.Transition ? selection.SelectionId : null; Refresh(); CombatGraphChanges.Publish(actionSet, this); };
                relationships = new CombatRelationshipView { name = "动作关系图" }; canvas.Add(relationships);
                relationships.Q("动作关系图新窗口").style.display = DisplayStyle.None;
                relationships.Selected += index => SelectAction(index);
                relationships.TransitionSelected += (index, id) => SelectAction(index, id);
                relationships.SelectionCleared += () => { transitionId = null; selection.ClearSelection(); UpdateHeader(); };
                relationships.Changed += () => { transitionId = relationships.SelectedTransitionId; Refresh(); };
                relationships.ExternalTargetNameResolver = id => CombatConfigurationValidation.CollectActions(actionSet, new System.Collections.Generic.List<string>()).Find(item => item != null && item.id == id)?.displayName;
                relationships.ExternalTargetRequested += OpenExternalTarget;
            }
            diagnostics = new CombatDiagnosticsPanel(); diagnostics.style.flexGrow = 0;
            diagnostics.ExpandedChanged += expanded => diagnostics.style.height = expanded ? 190 : 28;
            diagnostics.style.height = 28; rootVisualElement.Add(diagnostics);
            Refresh(); UpdateInspectorVisibility();
        }

        int ActionIndex => actionSet ? actionSet.actions?.FindIndex(item => item != null && item.id == actionId) ?? -1 : -1;
        CombatAction Action => ActionIndex >= 0 ? actionSet.actions[ActionIndex] : null;

        void SelectAction(int index, string edge = null)
        {
            if (!actionSet || index < 0 || index >= (actionSet.actions?.Count ?? 0)) return;
            actionId = actionSet.actions[index]?.id; transitionId = edge; scroll = Vector2.zero;
            selection.Bind(actionSet, Action);
            if (!string.IsNullOrEmpty(edge)) selection.SelectTransition(edge); else selection.ClearSelection();
            relationships.Bind(actionSet, ActionIndex);
            if (!string.IsNullOrEmpty(edge)) relationships.SetTransitionSelectionWithoutNotify(ActionIndex, edge);
            UpdateHeader();
        }

        void Refresh(bool reloadLayout = false)
        {
            if (treeMode)
            {
                if (!behaviorTree || behaviorTree.nodes?.Any(item => item != null && item.id == nodeId) != true) nodeId = null;
                tree?.Bind(behaviorTree, actionSet, nodeId);
            }
            else
            {
                // An obsolete stable ID must never silently select a different action at the same index.
                if (ActionIndex < 0) { actionId = null; transitionId = null; }
                selection?.Bind(actionSet, Action);
                if (!string.IsNullOrEmpty(transitionId) && selection?.SelectTransition(transitionId) != true) transitionId = null;
                relationships?.Bind(actionSet, ActionIndex);
                if (reloadLayout) relationships?.ReloadLayout();
                if (!string.IsNullOrEmpty(transitionId)) relationships?.SetTransitionSelectionWithoutNotify(ActionIndex, transitionId);
            }
            UpdateHeader(); Validate();
        }

        void UpdateHeader()
        {
            if (context == null) return;
            context.text = treeMode ? "行为树 · " + (behaviorTree ? behaviorTree.displayName : "资产已失效") : "动作关系图 · " + (actionSet ? actionSet.displayName : "资产已失效");
            context.tooltip = treeMode ? AssetDatabase.GetAssetPath(behaviorTree) : AssetDatabase.GetAssetPath(actionSet);
            var node = behaviorTree ? behaviorTree.nodes?.Find(item => item != null && item.id == nodeId) : null;
            heading.text = treeMode ? node != null ? "行为节点 · " + node.displayName : "行为树概要" :
                !string.IsNullOrEmpty(transitionId) && selection?.SelectedTransition != null ? "动作跳转 · " + selection.SelectedTransition.displayName : Action != null ? "动作 · " + Action.displayName : "选择动作或连线";
            inspector?.MarkDirtyRepaint(); Repaint();
        }

        void UpdateInspectorVisibility()
        {
            if (split == null) return;
            if (showInspector) split.UnCollapse(); else split.CollapseChild(1);
        }

        void DrawInspector()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll);
            float previous = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = Mathf.Clamp(inspector.resolvedStyle.width * .4f, 100, 150);
            try
            {
                if (treeMode) DrawTreeInspector(); else DrawRelationshipInspector();
            }
            finally { EditorGUIUtility.labelWidth = previous; EditorGUILayout.EndScrollView(); }
        }

        void DrawTreeInspector()
        {
            if (!behaviorTree) { EditorGUILayout.LabelField("行为树资产已失效，请从工作台重新打开。", EditorStyles.wordWrappedLabel); return; }
            var serialized = new SerializedObject(behaviorTree); serialized.Update();
            int index = behaviorTree.nodes?.FindIndex(item => item != null && item.id == nodeId) ?? -1;
            if (index >= 0)
            {
                CombatEnemyGUI.DrawNode(serialized.FindProperty("nodes").GetArrayElementAtIndex(index), actionSet, behaviorTree, tree,
                    field => highlight.Draw(inspector, behaviorTree.nodes[index], field, ref scroll));
                if (GUILayout.Button("行为树概要")) { nodeId = null; tree.SetSelectionWithoutNotify(null); UpdateHeader(); }
            }
            else CombatEnemyGUI.DrawTree(serialized, actionSet);
            if (serialized.ApplyModifiedProperties()) Commit(behaviorTree);
        }

        void DrawRelationshipInspector()
        {
            if (!actionSet) { EditorGUILayout.LabelField("动作集资产已失效，请从工作台重新打开。", EditorStyles.wordWrappedLabel); return; }
            if (Action == null) { EditorGUILayout.LabelField("点击动作节点编辑基础配置，点击连线编辑跳转；其他动作内容仍在动作时间轴编辑。", EditorStyles.wordWrappedLabel); return; }
            var serialized = new SerializedObject(actionSet); serialized.Update();
            var action = serialized.FindProperty("actions").GetArrayElementAtIndex(ActionIndex);
            if (!string.IsNullOrEmpty(transitionId) && selection.SelectedTransition != null) DrawTransition(action, serialized);
            else
            {
                Section("动作信息", () => { foreach (string field in new[] { "displayName", "module", "aliases", "comboGroupId", "comboStage" }) ChineseInspector.Draw(action.FindPropertyRelative(field), actionSet); });
                Section("动画", () =>
                {
                    foreach (string field in new[] { "clip", "playbackSpeed", "mask" }) ChineseInspector.Draw(action.FindPropertyRelative(field), actionSet);
                    EditorGUILayout.LabelField("时间轴时长", Action.duration.ToString("0.###") + " 秒");
                });
                EditorGUILayout.LabelField("命中、Buff、打断和动画时间区间在动作时间轴编辑。", EditorStyles.wordWrappedMiniLabel);
            }
            if (GUILayout.Button("在工作台编辑时间轴"))
            {
                if (serialized.ApplyModifiedProperties()) Commit(actionSet);
                var owner = actionSet; string id = actionId;
                EditorApplication.delayCall += () => { if (owner) CombatWorkbench.Open(owner, id); };
                return;
            }
            if (serialized.ApplyModifiedProperties()) Commit(actionSet);
        }

        void DrawTransition(SerializedProperty action, SerializedObject serialized)
        {
            if (selection.SelectedTransitionIsInherited)
            {
                var transition = selection.SelectedTransition;
                CombatComboGroupWindow.DrawSharedRuleSummary(actionSet, selection.SelectedTransitionGroup, transition);
                if (transition.IsAutomatic)
                    EditorGUILayout.LabelField("跳转时间", $"{transition.start:0.###} 秒");
                else
                    EditorGUILayout.LabelField("生效区间", $"{transition.start:0.###}～{transition.end:0.###} 秒");
                if (GUILayout.Button("转为本动作独立窗口")) { selection.OverrideSelectedSharedTransition(); serialized.Update(); return; }
                if (GUILayout.Button("本动作禁用此共享窗口")) { selection.DisableSelectedSharedTransition(); serialized.Update(); return; }
                return;
            }
            int index = Action.transitions?.FindIndex(item => item != null && item.id == transitionId) ?? -1;
            if (index < 0) return;
            var edge = action.FindPropertyRelative("transitions").GetArrayElementAtIndex(index);
            if (selection.SelectedTransitionOverridesShared && GUILayout.Button("恢复组内共享窗口")) { selection.RestoreSelectedSharedTransition(); serialized.Update(); return; }
            ChineseInspector.DrawSharedTransition(edge, actionSet, Action.duration);
            EditorGUILayout.LabelField("移动、闪避和大招取消使用动作时间轴中的打断窗口。", EditorStyles.wordWrappedMiniLabel);
        }

        static void Section(string title, Action draw)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            { EditorGUILayout.LabelField(title, EditorStyles.boldLabel); using (new CombatInspectorIndentScope()) draw(); }
        }

        void Commit(UnityEngine.Object asset)
        { EditorUtility.SetDirty(asset); Refresh(); CombatGraphChanges.Publish(asset, this); }

        void Save()
        { AssetDatabase.SaveAssets(); Validate(); }

        void Validate()
        {
            if (diagnostics == null) return;
            var nodes = new System.Collections.Generic.Dictionary<int, System.Action>();
            var locations = new CombatValidationLocations();
            var errors = treeMode ? CombatEnemyValidation.Validate(behaviorTree, actionSet, (index, node, field) =>
                nodes[index] = () => LocateNode(node, field)) : CombatValidation.Validate(actionSet, null, locations);
            UnityEngine.Object asset = treeMode ? (UnityEngine.Object)behaviorTree : actionSet;
            System.Action Locator(int index, string message)
            {
                if (treeMode) return nodes.TryGetValue(index, out var node) ? node : ShowTreeSettings;
                if (locations.TryGet(index, out var target))
                    return CombatWorkbench.ValidationLocator(actionSet, target);
                return CombatConfigurationWindow.GetAbilityLibraryLocator(actionSet, message);
            }
            diagnostics.SetGroup("graph.validation", errors.Count == 0 ? new[] { CombatDiagnosticEntry.Info("valid", "图配置校验", "当前配置校验通过。", asset) } :
                errors.Select((message, index) => CombatDiagnosticEntry.Error("error-" + index, "图配置校验", message, asset, Locator(index, message))));
        }

        void ShowInspector()
        {
            showInspector = true;
            rootVisualElement.Q<ToolbarToggle>("显示图配置")?.SetValueWithoutNotify(true);
            UpdateInspectorVisibility();
            scroll = Vector2.zero;
            highlight.Clear();
        }

        void ShowTreeSettings()
        {
            ShowInspector();
            nodeId = null;
            tree.SetSelectionWithoutNotify(null);
            UpdateHeader();
        }

        void LocateNode(CombatBehaviorNode node, string field)
        {
            if (!behaviorTree || behaviorTree.nodes?.Find(item => item?.id == node.id) != node)
            {
                ShowNotification(new GUIContent("节点已变化，请重新校验。"));
                return;
            }
            ShowInspector();
            tree.FocusNode(node.id);
            tree.RevealField(node.id,field);
            highlight.Begin(inspector, node, field);
        }

        bool UsesAsset(UnityEngine.Object asset) => asset && (asset == actionSet || asset == behaviorTree ||
            actionSet && actionSet.modules?.Any(module => module && (asset == module || asset == module.actionSet)) == true);

        void OnGraphChanged(UnityEngine.Object asset, object source)
        {
            if (source == this || source == relationships || source == tree || !UsesAsset(asset)) return;
            Refresh(asset == actionSet);
        }
        void OnReferenceChanged(UnityEngine.Object asset) { if (UsesAsset(asset)) Refresh(); }
        void OnUndoRedo() => Refresh(true);
        void OnProjectChange()
        {
            if (treeMode ? !behaviorTree : !actionSet) Refresh(true);
            else { UpdateHeader(); Validate(); }
        }

        void OpenExternalTarget(string id)
        {
            var module = actionSet ? actionSet.modules?.Find(item => item && item.actionSet && item.actionSet.actions?.Any(action => action != null && action.id == id) == true) : null;
            if (module) OpenRelationships(module.actionSet, id);
        }
    }
}
