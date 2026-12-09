using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    /// <summary>Only the selected member is expanded; team-wide rules remain in the overview.</summary>
    public sealed class CombatTeamEditor : EditorWindow
    {
        [SerializeField] CombatTeamDefinition team;
        [SerializeField] CombatActionSet context;
        [SerializeField] string selectedId = "", search = "";
        ScrollView list;
        IMGUIContainer detail;
        CombatDiagnosticsPanel diagnostics;
        Vector2 inspectorScroll;
        public CombatTeamDefinition Team => team;
        public string SelectedId => selectedId;

        [MenuItem("战斗编辑器/队伍配置")]
        public static void OpenMenu() => Open(Selection.activeObject as CombatTeamDefinition);
        public static void Open(CombatTeamDefinition value)
        {
            var window = GetWindow<CombatTeamEditor>();
            window.context = null;
            window.rootVisualElement.Q<ObjectField>("队伍装配动作集")?.SetValueWithoutNotify(null);
            window.titleContent = new GUIContent("队伍配置"); window.minSize = new Vector2(760, 460);
            window.ApplyTeam(value); window.Show();
        }
        public static void OpenForActionSet(CombatActionSet value)
        {
            var window = GetWindow<CombatTeamEditor>();
            window.titleContent = new GUIContent("队伍配置"); window.minSize = new Vector2(760, 460);
            window.ApplyActionSet(value);
            window.Show();
        }
        internal static List<CombatTeamDefinition> FindTeamsFor(CombatActionSet value)
        {
            if (!value) return new List<CombatTeamDefinition>();
            var teams = new HashSet<CombatTeamDefinition>(Resources.FindObjectsOfTypeAll<CombatTeamDefinition>().Where(item => item));
            foreach (string guid in AssetDatabase.FindAssets("t:CombatTeamDefinition", new[] { "Assets" }))
            {
                var asset = AssetDatabase.LoadAssetAtPath<CombatTeamDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset) teams.Add(asset);
            }
            return teams.Where(item => item.members?.Any(member => member != null && member.actionSet == value) == true).OrderBy(item => item.displayName, StringComparer.Ordinal).ToList();
        }
        void OnEnable() { Undo.undoRedoPerformed += Changed; ChineseInspector.ReferenceChanged += ReferenceChanged; }
        void OnDisable() { Undo.undoRedoPerformed -= Changed; ChineseInspector.ReferenceChanged -= ReferenceChanged; }
        void ReferenceChanged(UnityEngine.Object value) { if (value == team || value == context || team?.members?.Any(member => member?.actionSet == value) == true) Changed(); }
        public void CreateGUI()
        {
            rootVisualElement.Clear(); rootVisualElement.style.flexDirection = FlexDirection.Column;
            var toolbar = new Toolbar { name = "队伍配置工具栏" }; toolbar.style.flexWrap = Wrap.Wrap; toolbar.style.height = StyleKeyword.Auto; rootVisualElement.Add(toolbar);
            var actionSet = new ObjectField("动作集") { name = "队伍装配动作集", objectType = typeof(CombatActionSet), allowSceneObjects = false, value = context };
            actionSet.style.width = 280; actionSet.labelElement.style.minWidth = 48;
            actionSet.RegisterValueChangedCallback(evt => ApplyActionSet(evt.newValue as CombatActionSet)); toolbar.Add(actionSet);
            var reference = new ObjectField("队伍") { name = "队伍资产", objectType = typeof(CombatTeamDefinition), allowSceneObjects = false, value = team };
            reference.style.width = 310; reference.labelElement.style.minWidth = 36;
            reference.RegisterValueChangedCallback(evt => ApplyTeam(evt.newValue as CombatTeamDefinition,true)); toolbar.Add(reference);
            toolbar.Add(new ToolbarButton(CreateTeam) { text = "新建队伍", name = "新建队伍配置" });
            toolbar.Add(new ToolbarButton(() => { AssetDatabase.SaveAssets(); Changed(); }) { text = "保存与校验" });
            var split = CombatWorkbench.Split("队伍列表详情分隔", 0, 235, TwoPaneSplitViewOrientation.Horizontal); rootVisualElement.Add(split);
            var left = new VisualElement { name = "队伍成员导航" }; left.style.minWidth = 185; split.Add(left);
            var filter = new TextField("搜索") { name = "队员搜索", value = search, tooltip = "支持队员中文名称、英文别名、稳定标识及动作集名称" };
            filter.labelElement.style.minWidth = 36; filter.RegisterValueChangedCallback(evt => { search = evt.newValue; RefreshList(); }); left.Add(filter);
            left.Add(new Button(() => SelectMember("")) { text = "队伍概要", name = "队伍概要入口" });
            list = new ScrollView { name = "队员列表" }; list.style.flexGrow = 1; left.Add(list);
            list.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                evt.menu.AppendAction("添加队员", _ => AddMember(), team ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                evt.menu.AppendAction("复制所选队员", _ => DuplicateMember(), SelectedMember() == null ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
                evt.menu.AppendAction("删除所选队员", _ => DeleteMember(), SelectedMember() == null ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            }));
            left.Add(new Button(() => AddMember()) { text = "＋ 添加队员", name = "添加队员" });
            detail = new IMGUIContainer(DrawDetail) { name = "队伍所选配置" }; detail.style.flexGrow = 1; detail.style.minWidth = 370; split.Add(detail);
            diagnostics = new CombatDiagnosticsPanel { name = "队伍诊断面板" }; diagnostics.style.maxHeight = 26; rootVisualElement.Add(diagnostics);
            diagnostics.ExpandedChanged += expanded => { if (expanded) diagnostics.style.maxHeight = StyleKeyword.None; else diagnostics.style.maxHeight = 26; };
            Changed();
        }
        public void ApplyActionSet(CombatActionSet value)
        {
            context = value;
            rootVisualElement.Q<ObjectField>("队伍装配动作集")?.SetValueWithoutNotify(value);
            ApplyTeam(value ? value.teamDefinition : null);
        }
        public void ApplyTeam(CombatTeamDefinition value, bool attach = false)
        {
            if (attach && context && context.teamDefinition != value)
            {
                Undo.RecordObject(context,"装配队伍配置"); context.teamDefinition = value;
                EditorUtility.SetDirty(context); ChineseInspector.NotifyReferenceChanged(context);
            }
            team = value; selectedId = ""; inspectorScroll = Vector2.zero;
            rootVisualElement.Q<ObjectField>("队伍资产")?.SetValueWithoutNotify(team); Changed();
        }
        public void SelectMember(string id) { selectedId = id ?? ""; inspectorScroll = Vector2.zero; Changed(); }
        CombatTeamMemberDefinition SelectedMember() => team ? team.FindMember(selectedId) : null;
        public IEnumerable<string> VisibleIds()
        {
            foreach (var member in team ? team.members ?? new List<CombatTeamMemberDefinition>() : new List<CombatTeamMemberDefinition>())
                if (member != null && ChineseInspector.MatchesReferenceSearch(MemberSearch(member), search)) yield return member.id;
        }
        static string MemberSearch(CombatTeamMemberDefinition member)
            => member.displayName + " " + member.aliases + " " + member.id + " " + member.actionSet?.displayName + " " + member.actionSet?.aliases;
        public string AddMember()
        {
            if (!team) return "";
            Undo.RecordObject(team, "添加队员");
            var member = new CombatTeamMemberDefinition { actionSet = context };
            if (team.members == null) team.members = new List<CombatTeamMemberDefinition>();
            team.members.Add(member); if (team.members.Count == 1) team.initialMemberId = member.id;
            selectedId = member.id; ClearSearch(); Commit(); return member.id;
        }
        public void DuplicateMember()
        {
            var original = SelectedMember(); if (original == null) return;
            Undo.RecordObject(team, "复制队员");
            var member = JsonUtility.FromJson<CombatTeamMemberDefinition>(JsonUtility.ToJson(original));
            member.id = Guid.NewGuid().ToString("N"); member.displayName += " 副本"; team.members.Add(member); selectedId = member.id;
            ClearSearch(); Commit();
        }
        public void DeleteMember()
        {
            var member = SelectedMember(); if (member == null) return;
            Undo.RecordObject(team, "删除队员"); team.members.Remove(member);
            // Keep the stable starting-member reference: validation can explain the required replacement.
            selectedId = ""; Commit();
        }
        void ClearSearch() { search = ""; rootVisualElement.Q<TextField>("队员搜索")?.SetValueWithoutNotify(""); }
        void Commit() { EditorUtility.SetDirty(team); ChineseInspector.NotifyReferenceChanged(team); Changed(); }
        void CreateTeam()
        {
            string path = EditorUtility.SaveFilePanelInProject("创建队伍配置", "新队伍配置", "asset", "选择队伍配置的保存位置");
            if (string.IsNullOrEmpty(path)) return;
            var value = CreateInstance<CombatTeamDefinition>(); AssetDatabase.CreateAsset(value, path); Undo.RegisterCreatedObjectUndo(value, "创建队伍配置");
            ApplyTeam(value,true); Selection.activeObject = value; AssetDatabase.SaveAssets();
        }
        void Changed()
        {
            if(context && context.teamDefinition != team)
            {
                team = context.teamDefinition; selectedId = "";
                rootVisualElement.Q<ObjectField>("队伍资产")?.SetValueWithoutNotify(team);
            }
            RefreshList(); detail?.MarkDirtyRepaint();
            if (diagnostics != null)
            {
                var errors = team ? team.Validate() : new List<string>();
                var entries = errors.Select((error, index) => CombatDiagnosticEntry.Error("team-" + index, "队伍配置", error, team)).ToList();
                if (!team) entries.Add(CombatDiagnosticEntry.Info("team-empty", "队伍配置", "选择或新建队伍；队伍只管理角色切换，攻击与效果继续在动作时间轴编辑。"));
                else if (errors.Count == 0) entries.Add(CombatDiagnosticEntry.Info("team-valid", "队伍配置", "配置有效。", team));
                diagnostics.SetGroup("team.validation", entries);
            }
            Repaint();
        }
        void RefreshList()
        {
            if (list == null) return; list.Clear();
            if (!team) { list.Add(new Label("请选择队伍配置。")); return; }
            var visible = new HashSet<string>(VisibleIds());
            foreach (var member in team.members ?? new List<CombatTeamMemberDefinition>())
            {
                if (member == null || !visible.Contains(member.id)) continue;
                string id = member.id;
                var row = new Button(() => SelectMember(id)) { text = member.displayName, name = "队员行-" + id, tooltip = MemberSearch(member) };
                row.style.height = 34; row.style.unityTextAlign = TextAnchor.MiddleLeft;
                if (selectedId == id) row.style.unityFontStyleAndWeight = FontStyle.Bold;
                row.AddManipulator(new ContextualMenuManipulator(evt =>
                {
                    evt.menu.AppendAction("编辑队员", _ => SelectMember(id));
                    evt.menu.AppendAction("复制队员", _ => { SelectMember(id); DuplicateMember(); });
                    evt.menu.AppendAction("删除队员", _ => { SelectMember(id); DeleteMember(); }); evt.StopPropagation();
                }));
                list.Add(row);
            }
            if (visible.Count == 0) list.Add(new Label(string.IsNullOrEmpty(search) ? "尚无队员，点击下方添加。" : "没有匹配队员。"));
        }
        void DrawDetail()
        {
            inspectorScroll = EditorGUILayout.BeginScrollView(inspectorScroll); float labelWidth = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = 150;
            try
            {
                if (!team) { EditorGUILayout.LabelField("选择或新建队伍配置。当前动作集可作为新队员的默认动作集。", EditorStyles.wordWrappedLabel); return; }
                var serialized = new SerializedObject(team); serialized.Update();
                var member = SelectedMember();
                if (member == null)
                {
                    EditorGUILayout.LabelField("队伍概要", EditorStyles.boldLabel);
                    ChineseInspector.Draw(serialized.FindProperty("displayName")); ChineseInspector.Draw(serialized.FindProperty("aliases"));
                    var ids = new List<string> { "" }; var labels = new List<string> { "未指定" }; var terms = new List<string> { "none" };
                    foreach (var candidate in team.members ?? new List<CombatTeamMemberDefinition>()) if (candidate != null && !ids.Contains(candidate.id)) { ids.Add(candidate.id); labels.Add(candidate.displayName); terms.Add(MemberSearch(candidate)); }
                    ChineseInspector.DrawReferencePopup(serialized.FindProperty("initialMemberId"), "初始受控队员", labels, ids, terms);
                    EditorGUILayout.PropertyField(serialized.FindProperty("switchCooldown"), new GUIContent("换人间隔（秒）"));
                    EditorGUILayout.PropertyField(serialized.FindProperty("inheritTarget"), new GUIContent("继承当前目标"));
                    EditorGUILayout.PropertyField(serialized.FindProperty("inheritPose"), new GUIContent("继承位置与朝向"));
                    EditorGUILayout.Space(8);
                    EditorGUILayout.LabelField("普通换人的允许时机在当前动作的打断窗口中设置。后台队员保留生命、资源、Buff 与冷却。", EditorStyles.wordWrappedMiniLabel);
                    EditorGUILayout.LabelField("队员的场景角色引用由队伍控制组件绑定；这里仅配置可复用的队伍与动作。", EditorStyles.wordWrappedMiniLabel);
                }
                else
                {
                    int index = team.members.IndexOf(member); var item = serialized.FindProperty("members").GetArrayElementAtIndex(index);
                    EditorGUILayout.LabelField("队员配置", EditorStyles.boldLabel); CombatAbilityGUI.DrawIdentity(item);
                    EditorGUI.BeginChangeCheck(); EditorGUILayout.PropertyField(item.FindPropertyRelative("actionSet"), new GUIContent("动作集"));
                    bool changedSet = EditorGUI.EndChangeCheck();
                    var set = item.FindPropertyRelative("actionSet").objectReferenceValue as CombatActionSet;
                    var entry = item.FindPropertyRelative("entryActionId");
                    if (changedSet) entry.stringValue = "";
                    DrawEntryReference(entry, set);
                    EditorGUILayout.LabelField("换入此队员时可自动执行入场动作；留空则直接交接控制权。入场攻击、Buff、特效与位移继续在该动作时间轴编辑。", EditorStyles.wordWrappedMiniLabel);
                    EditorGUILayout.LabelField("入场动作仍遵守角色当前模组的准入规则；选择模组动作时，角色需要已处于该模组。", EditorStyles.wordWrappedMiniLabel);
                    using (new EditorGUI.DisabledScope(!set))
                        if (GUILayout.Button("在工作台编辑动作")) { serialized.ApplyModifiedProperties(); CombatWorkbench.Open(set, entry.stringValue); }
                    EditorGUILayout.Space(6);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("返回队伍概要")) SelectMember("");
                        if (GUILayout.Button("删除队员")) { serialized.ApplyModifiedProperties(); DeleteMember(); return; }
                    }
                }
                if (serialized.ApplyModifiedProperties()) Commit();
            }
            finally { EditorGUIUtility.labelWidth = labelWidth; EditorGUILayout.EndScrollView(); }
        }
        internal static void DrawEntryReference(SerializedProperty property, CombatActionSet set)
        {
            var labels = new List<string> { "不播放入场动作" }; var ids = new List<string> { "" }; var terms = new List<string> { "none idle" };
            if (set) foreach (var action in CombatConfigurationValidation.CollectActions(set, new List<string>())) if (action != null && !ids.Contains(action.id)) { ids.Add(action.id); labels.Add(action.displayName + "（" + action.module + "）"); terms.Add(action.displayName + " " + action.aliases + " " + action.module + " " + action.id); }
            ChineseInspector.DrawReferencePopup(property, "入场动作", labels, ids, terms);
        }
    }

    [CustomEditor(typeof(CombatTeamDefinition))]
    sealed class CombatTeamDefinitionInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var team = (CombatTeamDefinition)target;
            EditorGUILayout.LabelField(team.displayName, EditorStyles.boldLabel);
            EditorGUILayout.LabelField((team.members?.Count ?? 0) + " 个队员", EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("打开队伍配置")) CombatTeamEditor.Open(team);
            foreach (string error in team.Validate()) EditorGUILayout.HelpBox(error, MessageType.Error);
        }
    }

    [CustomEditor(typeof(CombatTeamController))]
    sealed class CombatTeamControllerInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("definition"), new GUIContent("队伍配置"));
            var controller = (CombatTeamController)target;
            var definition = serializedObject.FindProperty("definition").objectReferenceValue as CombatTeamDefinition;
            if (definition && GUILayout.Button("编辑队伍成员与入场动作")) CombatTeamEditor.Open(definition);
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("场景角色绑定", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("将队伍成员绑定到场景中的角色。各角色使用对应成员的动作集；前台角色接收玩家输入。", EditorStyles.wordWrappedMiniLabel);
            var bindings = serializedObject.FindProperty("bindings");
            var labels = new List<string> { "未指定成员" }; var ids = new List<string> { "" }; var terms = new List<string> { "none" };
            if (definition)
                foreach (var member in definition.members ?? new List<CombatTeamMemberDefinition>())
                    if (member != null && !ids.Contains(member.id)) { labels.Add(member.displayName); ids.Add(member.id); terms.Add(member.displayName + " " + member.aliases + " " + member.id); }
            for (int i = 0; i < bindings.arraySize; i++)
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var item = bindings.GetArrayElementAtIndex(i);
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField("绑定 " + (i + 1), EditorStyles.miniBoldLabel);
                        if (GUILayout.Button("删除", GUILayout.Width(43))) { bindings.DeleteArrayElementAtIndex(i); break; }
                    }
                    using (new CombatInspectorIndentScope())
                    {
                        ChineseInspector.DrawReferencePopup(item.FindPropertyRelative("memberId"), "队伍成员", new List<string>(labels), new List<string>(ids), new List<string>(terms));
                        EditorGUILayout.PropertyField(item.FindPropertyRelative("actor"), new GUIContent("场景角色"));
                    }
                }
            if (GUILayout.Button("＋ 添加场景绑定"))
            {
                var item = bindings.GetArrayElementAtIndex(bindings.arraySize++);
                item.FindPropertyRelative("memberId").stringValue = "";
                item.FindPropertyRelative("actor").objectReferenceValue = null;
            }
            if (serializedObject.ApplyModifiedProperties()) ChineseInspector.NotifyReferenceChanged(target);
            if (!definition) { EditorGUILayout.HelpBox("请指定队伍配置。", MessageType.Info); return; }
            foreach (string error in definition.Validate()) EditorGUILayout.HelpBox(error, MessageType.Error);
            var memberIds = new HashSet<string>(StringComparer.Ordinal); var actors = new HashSet<CombatActionActor>();
            foreach (var binding in controller.bindings ?? new List<CombatTeamBinding>())
            {
                if (binding == null) { EditorGUILayout.HelpBox("存在空绑定。", MessageType.Error); continue; }
                var member = definition.FindMember(binding.memberId);
                if (member == null) EditorGUILayout.HelpBox("绑定的队伍成员不存在，请重新选择。", MessageType.Error);
                if (!string.IsNullOrEmpty(binding.memberId) && !memberIds.Add(binding.memberId)) EditorGUILayout.HelpBox("同一成员不能绑定多个角色。", MessageType.Error);
                if (!binding.actor) EditorGUILayout.HelpBox("请指定场景角色。", MessageType.Warning);
                else
                {
                    if (!actors.Add(binding.actor)) EditorGUILayout.HelpBox("同一角色不能绑定多个成员。", MessageType.Error);
                    if (member != null && binding.actor.actionSet != member.actionSet) EditorGUILayout.HelpBox("场景角色的动作集与队员配置不一致。", MessageType.Error);
                }
            }
            foreach (var member in definition.members ?? new List<CombatTeamMemberDefinition>())
                if (member != null && !memberIds.Contains(member.id)) EditorGUILayout.HelpBox("队员“" + member.displayName + "”尚未绑定场景角色。", MessageType.Warning);
            if (Application.isPlaying)
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ObjectField("当前操作角色", controller.ActiveActor, typeof(CombatActionActor), true);
        }
    }
}
