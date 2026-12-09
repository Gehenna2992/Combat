using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public static class CombatPreInputGUI
    {
        public static void Draw(SerializedProperty owner, bool legacyBuffer, bool normalizedRange = false)
        {
            var value = owner?.FindPropertyRelative("preInput");
            if (value == null) return;
            var sequence = owner.FindPropertyRelative("sequence");
            if (sequence?.arraySize == 1 && sequence.GetArrayElementAtIndex(0).FindPropertyRelative("gesture").enumValueIndex == (int)InputGesture.Automatic) return;
            var enabled = value.FindPropertyRelative("enabled");
            var seconds = value.FindPropertyRelative("seconds");
            string summary = enabled.boolValue ? "提前 " + seconds.floatValue.ToString("0.###") + " 秒" : "未启用";
            value.isExpanded = EditorGUILayout.Foldout(value.isExpanded,
                new GUIContent("预输入（" + summary + "）", "提前接收输入，等到执行段开放后执行；不新增独立窗口。长按需保持至执行时刻，普通移动使用当时方向。"), true);
            if (!value.isExpanded) return;
            using (new CombatInspectorIndentScope())
            {
                enabled.boolValue = EditorGUILayout.Toggle(new GUIContent("启用预输入", "开启后由动作时间轴决定输入接收和执行时段。"), enabled.boolValue);
                if (enabled.boolValue)
                {
                    seconds.floatValue = Mathf.Max(0, EditorGUILayout.DelayedFloatField(
                        new GUIContent("提前接收（动作秒）", "拖动斜纹段左边界可调整。预输入在执行时段开始时结束，跟随动作播放速度，卡肉时暂停计时。"), seconds.floatValue));
                    var start = owner.FindPropertyRelative("start");
                    var end = owner.FindPropertyRelative("end");
                    string range = normalizedRange ? "执行区间按进度换算，提前量使用动作秒。" :
                        "接收 " + Mathf.Max(0, start.floatValue - seconds.floatValue).ToString("0.###") + "～" + start.floatValue.ToString("0.###") +
                        " · 执行 " + start.floatValue.ToString("0.###") + "～" + end.floatValue.ToString("0.###") + " 秒";
                    EditorGUILayout.LabelField(new GUIContent(range, "执行段内的新输入可立即执行；条件暂未满足会在执行段内等待，窗口结束或动作退出后取消。"), EditorStyles.wordWrappedMiniLabel);
                }
                else if (legacyBuffer)
                    EditorGUILayout.PropertyField(owner.FindPropertyRelative("bufferSeconds"),
                        new GUIContent("原输入缓存（游戏秒）", "关闭预输入时，用游戏时间计算输入有效期。"));
            }
        }
    }
}
