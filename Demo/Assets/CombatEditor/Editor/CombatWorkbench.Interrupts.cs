using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool interruptsExpanded = true;
        ToolbarMenu interruptPreviewMenu;
        ((string actionId, string moduleId, string entryId) key, string label, CombatAction action, ActionTransition entry) interruptPreviewTarget;

        CombatInterruptWindow SelectedInterruptForPreview =>
            timeline?.SelectionKind == CombatTimelineItem.InterruptWindow && timeline.SelectionCount == 1
                ? timeline.SelectedInterruptWindow : null;

        bool UpdateInterruptPreviewTargets(CombatInterruptWindow window, bool reset)
        {
            var previous = interruptPreviewTarget.key;
            interruptPreviewTarget = default;
            var menu = interruptPreviewMenu.menu;
            menu.MenuItems().Clear();
            interruptPreviewMenu.style.display = DisplayStyle.None;
            if (window == null) return false;
            var targets = new List<((string actionId, string moduleId, string entryId) key, string label, CombatAction action, ActionTransition entry)>();
            if (window.allowMovement && window.movementExit?.HasTarget == true)
                targets.Add(((null, null, null), "普通移动", null, null));
            if (window.actionIds?.Count > 0)
            {
                var actions = CombatInterruptGUI.Choices(set);
                foreach (string id in window.actionIds.Distinct())
                {
                    var action = actions.Find(item => item.id == id);
                    if (action == null) continue;
                    string actionName = string.IsNullOrWhiteSpace(action.displayName) ? id : action.displayName;
                    var entries = CombatInterruptGUI.EntryBindings(set, id).ToList();
                    if (entries.Count == 0) targets.Add(((id, null, null), actionName, action, null));
                    foreach (var (entry, module) in entries)
                    {
                        string label = entries.Count == 1 ? actionName
                            : $"{actionName} · {(module ? module.displayName : "公共入口")} · {entry.displayName}";
                        targets.Add(((id, module ? module.id : null, entry.id), label, action, entry));
                    }
                }
            }
            if (targets.Count == 0) return false;
            int index = reset ? -1 : targets.FindIndex(target => target.key == previous);
            interruptPreviewTarget = targets[index < 0 ? 0 : index];
            if (targets.Count == 1) return previous != interruptPreviewTarget.key;

            interruptPreviewMenu.style.display = DisplayStyle.Flex;
            interruptPreviewMenu.text = "打断目标 · " + interruptPreviewTarget.label;
            var menuLabels = targets.Select(target => target.label.Replace('/', '／')).ToList();
            for (int i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                string label = menuLabels[i];
                if (menuLabels.IndexOf(label) != menuLabels.LastIndexOf(label)) label += $"（{i + 1}）";
                menu.AppendAction(label, _ =>
                {
                    interruptPreviewTarget = target;
                    interruptPreviewMenu.text = "打断目标 · " + target.label;
                    if (transitionViewing) RefreshTransitionPreview(0);
                    else UpdateTransitionSelection();
                }, _ => target.key == interruptPreviewTarget.key ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            return previous != interruptPreviewTarget.key;
        }

        void SelectInterruptFromOverview(string id) => timeline.SelectInterruptWindow(id);
        void DrawActionInterrupts(SerializedProperty action, SerializedObject serialized)
        {
            EditorGUILayout.LabelField("配置当前动作何时允许移动、换人或其他动作打断。一个窗口可以允许多个来源，不需要重复配置输入。", EditorStyles.wordWrappedMiniLabel);
            var windows = action.FindPropertyRelative("interruptWindows");
            for (int i = 0; i < windows.arraySize; i++)
            {
                var window = windows.GetArrayElementAtIndex(i); string id = window.FindPropertyRelative("id").stringValue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(window.FindPropertyRelative("displayName").stringValue, EditorStyles.wordWrappedLabel);
                    if (GUILayout.Button("编辑", GUILayout.Width(42)))
                    { serialized.ApplyModifiedProperties(); SelectInterruptFromOverview(id); serialized.Update(); return; }
                }
                using (new CombatInspectorIndentScope())
                {
                    string range = window.FindPropertyRelative("start").floatValue.ToString("0.###") + "～" + window.FindPropertyRelative("end").floatValue.ToString("0.###") + " 秒";
                    string sources = (window.FindPropertyRelative("allowMovement").boolValue ? "普通移动 · " : "") + (window.FindPropertyRelative("allowRoleSwitch").boolValue ? "换人 · " : "") + window.FindPropertyRelative("actionIds").arraySize + " 个动作";
                    EditorGUILayout.LabelField(range + " · " + sources, EditorStyles.wordWrappedMiniLabel);
                }
            }
            EditorGUILayout.LabelField("在动作时间轴右键 → 添加窗口 → 打断。", EditorStyles.wordWrappedMiniLabel);
        }
        void DrawSelectedInterrupt(SerializedProperty action)
        {
            int index = Selected.interruptWindows?.FindIndex(window => window != null && window.id == timeline.SelectionId) ?? -1;
            if (index < 0) return;
            CombatInterruptGUI.DrawWindow(action.FindPropertyRelative("interruptWindows").GetArrayElementAtIndex(index), set, false);
        }
    }
}
