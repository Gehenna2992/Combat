using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    internal sealed class CombatComboGroupWindow : EditorWindow
    {
        [SerializeField] CombatActionSet context;
        [SerializeField] string groupId;
        [SerializeField] bool memoryExpanded = true;
        [SerializeField] bool recoveryExpanded;

        IMGUIContainer inspector;
        readonly CombatFieldHighlight highlight = new CombatFieldHighlight();
        string revealRuleId, revealField;
        ActionTransition highlightedRule;
        Vector2 scroll;

        internal static void Open(CombatActionSet set, string groupId = null, string ruleId = null, string field = null)
        {
            if (!set) return;
            var window = GetWindow<CombatComboGroupWindow>();
            if (window.context != set || !string.IsNullOrEmpty(groupId))
                window.groupId = groupId;
            window.context = set;
            window.scroll = Vector2.zero;
            window.highlight.Clear();
            window.revealRuleId = ruleId;
            window.revealField = field;
            var group = CombatComboRules.FindGroup(set, window.groupId);
            window.highlightedRule = string.IsNullOrEmpty(ruleId) ? null :
                group?.sharedTransitions?.Find(rule => rule != null && rule.id == ruleId);
            window.Show();
            CombatWindowControls.Restore(window);
            window.Focus();
            window.inspector?.MarkDirtyRepaint();
        }

        void OnEnable()
        {
            titleContent = new GUIContent("连招组");
            minSize = new Vector2(440, 350);
            Undo.undoRedoPerformed += Repaint;
            ChineseInspector.ReferenceChanged += OnReferenceChanged;
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= Repaint;
            ChineseInspector.ReferenceChanged -= OnReferenceChanged;
            highlight.Clear();
        }

        void OnReferenceChanged(Object asset)
        {
            if (asset == context || (context && context.modules?.Any(module => module && (asset == module || asset == module.actionSet)) == true))
                inspector?.MarkDirtyRepaint();
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var toolbar = new Toolbar();
            toolbar.Add(new ToolbarButton(AssetDatabase.SaveAssets) { text = "保存" });
            CombatWindowControls.Add(this, toolbar);
            rootVisualElement.Add(toolbar);
            inspector = new IMGUIContainer(DrawConfiguration);
            inspector.style.flexGrow = 1;
            rootVisualElement.Add(inspector);
        }

        void DrawConfiguration()
        {
            if (!context)
            {
                EditorGUILayout.HelpBox("请在工作台选择动作集，再打开连招组配置。", MessageType.Info);
                return;
            }

            using var hierarchy = ChineseInspector.BeginHierarchy();
            var actions = CombatConfigurationValidation.CollectActions(context, new List<string>());
            var groups = CombatComboValidation.CollectGroups(context, actions, new List<string>());
            var owners = groups.Select(group => CombatWorkbench.FindComboGroupOwner(context, group)).ToArray();
            int index = groups.FindIndex(group => group.id == groupId);
            if (index < 0 && groups.Count > 0)
            {
                index = 0;
                groupId = groups[0].id;
            }

            EditorGUILayout.LabelField("动作集", context.displayName);
            using (new EditorGUILayout.HorizontalScope())
            {
                var labels = groups.Select((group, i) =>
                    owners[i] && owners[i] != context ? group.displayName + "（" + owners[i].displayName + "）" : group.displayName).ToArray();
                using (new EditorGUI.DisabledScope(groups.Count == 0))
                {
                    int next = EditorGUILayout.Popup("连招组", Mathf.Max(0, index),
                        groups.Count == 0 ? new[] { "未配置" } : labels);
                    if (next >= 0 && next < groups.Count && next != index)
                    {
                        index = next;
                        groupId = groups[index].id;
                        scroll = Vector2.zero;
                        highlight.Clear();
                        highlightedRule = null;
                        revealRuleId = null;
                    }
                }
                if (GUILayout.Button("新建连招组", GUILayout.ExpandWidth(false)))
                {
                    CreateGroup();
                    GUIUtility.ExitGUI();
                }
            }
            if (index < 0)
            {
                EditorGUILayout.HelpBox("为当前动作集新建连招组后，在动作配置中选择组并指定段数。", MessageType.Info);
                return;
            }

            var owner = owners[index];
            if (!owner) return;
            var serialized = new SerializedObject(owner);
            var groupList = serialized.FindProperty(nameof(CombatActionSet.comboGroups));
            int groupIndex = owner.comboGroups.IndexOf(groups[index]);
            if (groupIndex < 0 || groupIndex >= groupList.arraySize) return;
            var groupProperty = groupList.GetArrayElementAtIndex(groupIndex);
            using (var view = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = view.scrollPosition;
                if (owner != context)
                    EditorGUILayout.LabelField("来源动作集", owner.displayName);
                DrawFields(groupProperty, owner, "displayName", "aliases");
                memoryExpanded = EditorGUILayout.Foldout(memoryExpanded, "记忆与攻击恢复", true);
                if (memoryExpanded)
                {
                    using var indent = new CombatInspectorIndentScope();
                    DrawFields(groupProperty, owner, "memorySeconds", "resetOnModuleChange", "defaultMemoryPolicy", "defaultAllowResume");
                    EditorGUILayout.LabelField("攻击恢复输入", EditorStyles.miniBoldLabel);
                    using (new CombatInspectorIndentScope())
                        ChineseInspector.DrawInputToken(groupProperty.FindPropertyRelative("resumeInput"), owner, false);
                    recoveryExpanded = EditorGUILayout.Foldout(recoveryExpanded, "恢复输入缓存与混合", true);
                    if (recoveryExpanded)
                        using (new CombatInspectorIndentScope())
                            DrawFields(groupProperty, owner, "bufferSeconds", "priority", "blendSeconds");
                }

                if (!string.IsNullOrEmpty(revealRuleId))
                {
                    string field = revealField == nameof(ActionTransition.targetId) || revealField == nameof(ActionTransition.start) ||
                        (revealField == nameof(ActionTransition.end) && highlightedRule?.IsAutomatic != true)
                        ? revealField : nameof(ActionTransition.id);
                    highlight.Begin(inspector, highlightedRule, field);
                }
                ChineseInspector.DrawSharedTransitions(groupProperty.FindPropertyRelative("sharedTransitions"), owner,
                    revealRuleId, (id, field) =>
                    {
                        if (highlightedRule?.id == id)
                            highlight.Draw(inspector, highlightedRule, field, ref scroll);
                    });
                revealRuleId = null;
                EditorGUILayout.Space();
                var selectedGroup = groups[index];
                if (GUILayout.Button("删除连招组", GUILayout.ExpandWidth(false)) &&
                    EditorUtility.DisplayDialog("删除连招组", $"从「{owner.displayName}」删除「{selectedGroup.displayName}」？引用此组的动作需要重新设置连招归属。", "删除", "取消"))
                    groupList.DeleteArrayElementAtIndex(groupIndex);
            }
            if (serialized.ApplyModifiedProperties()) ChineseInspector.NotifyReferenceChanged(owner);
        }

        void CreateGroup()
        {
            var serialized = new SerializedObject(context);
            var groups = serialized.FindProperty(nameof(CombatActionSet.comboGroups));
            int index = groups.arraySize++;
            var group = groups.GetArrayElementAtIndex(index);
            ChineseInspector.InitializeComboGroup(group);
            groupId = group.FindPropertyRelative("id").stringValue;
            revealRuleId = null;
            highlightedRule = null;
            highlight.Clear();
            scroll = Vector2.zero;
            if (serialized.ApplyModifiedProperties()) ChineseInspector.NotifyReferenceChanged(context);
        }

        static void DrawFields(SerializedProperty parent, CombatActionSet owner, params string[] fields)
        {
            foreach (string field in fields) ChineseInspector.Draw(parent.FindPropertyRelative(field), owner);
        }

        internal static void DrawSharedRuleSummary(CombatActionSet set, CombatComboGroup group, ActionTransition transition)
        {
            if (group == null || transition == null) return;
            EditorGUILayout.LabelField("继承自连招组", group.displayName, EditorStyles.wordWrappedLabel);
            var target = CombatConfigurationValidation.CollectActions(set, new List<string>())
                .Find(action => action != null && action.id == transition.targetId);
            string targetName = target?.displayName ?? (string.IsNullOrEmpty(transition.targetId) ? "未指定" : "目标失效");
            EditorGUILayout.LabelField("跳转目标", targetName, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("触发输入", CombatRuleSummary.DescribeTransitionInput(transition, set?.inputProfile), EditorStyles.wordWrappedMiniLabel);
            var owner = CombatWorkbench.FindComboGroupOwner(set, group);
            if (owner && owner != set)
                EditorGUILayout.LabelField("来源动作集", owner.displayName, EditorStyles.wordWrappedMiniLabel);
            if (GUILayout.Button("在公共配置中编辑此共享跳转"))
                EditorApplication.delayCall += () => Open(set, group.id, transition.id);
        }
    }
}
