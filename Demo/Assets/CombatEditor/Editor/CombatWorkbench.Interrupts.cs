using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool interruptsExpanded = true;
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
