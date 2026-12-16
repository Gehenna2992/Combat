using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool buffsExpanded = true;
        void SelectBuffFromOverview(string id) => timeline.SelectBuff(id);

        void DrawActionBuffs(SerializedProperty action, SerializedObject serialized)
        {
            EditorGUILayout.LabelField("Buff 轨道支持动作启动、时间点和区间触发。依赖命中、未命中或防御结果的 Buff，请在对应的命中窗口编辑。", EditorStyles.wordWrappedMiniLabel);
            var cues = action.FindPropertyRelative("buffCues");
            for (int i = 0; i < cues.arraySize; i++)
            {
                var cue = cues.GetArrayElementAtIndex(i); string id = cue.FindPropertyRelative("id").stringValue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(cue.FindPropertyRelative("displayName").stringValue, EditorStyles.wordWrappedLabel);
                    if (GUILayout.Button("编辑", GUILayout.Width(42)))
                    { serialized.ApplyModifiedProperties(); SelectBuffFromOverview(id); serialized.Update(); return; }
                }
                using (new CombatInspectorIndentScope())
                {
                    var mode = (CombatBuffCueMode)cue.FindPropertyRelative("mode").intValue;
                    bool point = mode == CombatBuffCueMode.PointTimed;
                    var effect = set.abilityLibrary ? set.abilityLibrary.FindEffect(cue.FindPropertyRelative("effectId").stringValue) : null;
                    float start = cue.FindPropertyRelative("start").floatValue;
                    string time = mode == CombatBuffCueMode.ActionStart ? "动作启动时" : point ? start.ToString("0.###") + " 秒" :
                        start.ToString("0.###") + "～" + cue.FindPropertyRelative("end").floatValue.ToString("0.###") + " 秒内按键";
                    string operation = CombatAbilityGUI.BuffCueOperationLabel(CombatAbilityGUI.ReadBuffCueResult(cue));
                    string target = cue.FindPropertyRelative("target").enumValueIndex == (int)CombatEffectTarget.Self ? "自身" : "当前目标";
                    EditorGUILayout.LabelField(time + operation + " · " + target + " · " + (effect?.displayName ?? "尚未选择 Buff"), EditorStyles.wordWrappedMiniLabel);
                }
            }
            EditorGUILayout.LabelField("在动作时间轴右键 → 添加窗口 → Buff → 选择触发方式。", EditorStyles.wordWrappedMiniLabel);
        }

        void DrawSelectedBuff(SerializedProperty action)
        {
            int index = Selected.buffCues?.FindIndex(cue => cue != null && cue.id == timeline.SelectionId) ?? -1;
            if (index < 0) return;
            var cue = action.FindPropertyRelative("buffCues").GetArrayElementAtIndex(index);
            DrawFields(cue, "displayName");
            var mode = cue.FindPropertyRelative("mode");
            int previousMode = mode.intValue;
            ChineseInspector.DrawBuffTriggerMode(mode);
            var conditions = cue.FindPropertyRelative("conditions");
            bool input = mode.intValue == (int)CombatBuffCueMode.ConditionRange;
            if (mode.intValue != previousMode)
            {
                var start = cue.FindPropertyRelative("start"); var end = cue.FindPropertyRelative("end");
                if (!input)
                {
                    int inputIndex = CombatAbilityGUI.FindInputCondition(conditions);
                    if (inputIndex >= 0) conditions.DeleteArrayElementAtIndex(inputIndex);
                }
                else cue.FindPropertyRelative("duration").floatValue = 0;
                if (mode.intValue == (int)CombatBuffCueMode.ActionStart) { start.floatValue = 0; end.floatValue = 0; }
                else if (mode.intValue == (int)CombatBuffCueMode.PointTimed) end.floatValue = start.floatValue;
                else
                {
                    float frame = Mathf.Min(Selected.duration, 1f / Mathf.Max(1, set.authoringFps));
                    start.floatValue = Mathf.Clamp(start.floatValue, 0, Mathf.Max(0, Selected.duration - frame));
                    end.floatValue = Mathf.Clamp(Mathf.Max(end.floatValue, start.floatValue + frame), start.floatValue + frame, Selected.duration);
                }
            }
            bool startup = mode.intValue == (int)CombatBuffCueMode.ActionStart;
            var effectId = cue.FindPropertyRelative("effectId");
            var result = CombatAbilityGUI.ReadBuffCueResult(cue);
            CombatEffectDefinition effect = null;
            if (input)
                if (GUILayout.Button("覆盖整个动作"))
                { cue.FindPropertyRelative("start").floatValue = 0; cue.FindPropertyRelative("end").floatValue = Selected.duration; }
            InspectorSection("触发设置",()=>
            {
                CombatAbilityGUI.DrawEffectReference(effectId, set.abilityLibrary, "Buff 定义");
                HighlightLastControl(timeline.SelectedBuff, nameof(CombatBuffCue.effectId));
                effect = set.abilityLibrary ? set.abilityLibrary.FindEffect(effectId.stringValue) : null;
                result = CombatAbilityGUI.DrawBuffCueResult(cue);
                var target = cue.FindPropertyRelative("target");
                target.enumValueIndex = EditorGUILayout.Popup("作用对象", target.enumValueIndex, new[] { "自身", "当前目标" });
                if (result == CombatBuffCueResult.Reduce || result == CombatBuffCueResult.Apply && effect?.durationMode != CombatEffectDurationMode.Instant)
                    CombatAbilityGUI.DrawStackCount(cue.FindPropertyRelative("stackCount"), result == CombatBuffCueResult.Reduce);
            });
            bool apply = result == CombatBuffCueResult.Apply;
            if (!apply && effect?.durationMode == CombatEffectDurationMode.Instant)
                EditorGUILayout.HelpBox("立即效果没有可以减少或清空的层数。", MessageType.Warning);
            if (apply && !input && effect?.durationMode != CombatEffectDurationMode.Instant)
            {
                EditorGUILayout.Space(4);EditorGUILayout.LabelField("效果持续时间",EditorStyles.miniBoldLabel);
                using(new CombatInspectorIndentScope())
                {
                    var duration = cue.FindPropertyRelative("duration");
                    bool custom = duration.floatValue != 0;
                    bool next = EditorGUILayout.Toggle(new GUIContent("自定义持续时间", "开启时以这里的游戏秒数覆盖 Buff 默认时长。"), custom);
                    if (next != custom) duration.floatValue = next ? Mathf.Max(.01f, effect?.duration ?? 1) : 0;
                    if (next)
                    {
                        EditorGUI.BeginChangeCheck();
                        float value = EditorGUILayout.FloatField("持续时间（秒）", duration.floatValue);
                        if (EditorGUI.EndChangeCheck()) duration.floatValue = Mathf.Max(.01f, value);
                        HighlightLastControl(timeline.SelectedBuff, nameof(CombatBuffCue.duration));
                    }
                    else EditorGUILayout.LabelField("持续时间", effect?.durationMode == CombatEffectDurationMode.Infinite ? "沿用定义：永久，直到主动移除" : effect != null ? "沿用定义：" + effect.duration.ToString("0.###") + " 秒" : "沿用 Buff 定义");
                }
            }
            else if (apply && !input && cue.FindPropertyRelative("duration").floatValue != 0)
            {
                EditorGUILayout.LabelField("立即效果没有持续时间，请清除之前的时长覆盖。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button(new GUIContent("清除无效时长覆盖", "立即效果不使用持续时间，清除之前保留的时长覆盖。"))) cue.FindPropertyRelative("duration").floatValue = 0;
                HighlightLastControl(timeline.SelectedBuff, nameof(CombatBuffCue.duration));
            }
            EditorGUILayout.Space(4);
            string operationLabel = CombatAbilityGUI.BuffCueOperationLabel(result);
            string summary = (startup ? "动作成功启动时" : "到达标记时") + operationLabel + " Buff。";
            if (input)
                summary = apply
                    ? "本窗口每次执行动作最多施加一次，持续时间沿用 Buff 定义。"
                    : "区间内每次有效按下指定按键，" + operationLabel + "该 Buff 的层数。";
            EditorGUILayout.LabelField(summary, EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(5);
            if (input) EditorGUILayout.LabelField("触发条件（全部满足）", EditorStyles.boldLabel);
            else conditions.isExpanded = EditorGUILayout.Foldout(conditions.isExpanded,
                conditions.arraySize == 0 ? "触发条件 · 无条件" : "触发条件（" + conditions.arraySize + "，全部满足）", true);
            if (input || conditions.isExpanded)
                using (new CombatInspectorIndentScope())
                {
                    if (input && CombatAbilityGUI.FindInputCondition(conditions) < 0)
                        EditorGUILayout.HelpBox("添加一条触发条件，将类型选为「按键输入」。", MessageType.Info);
                    CombatAbilityGUI.DrawConditions(conditions, set.abilityLibrary, false, buffTrigger: true, inputSet: input ? set : null);
                }
            var ability = cue.FindPropertyRelative("requiredAbilityId");
            ability.isExpanded = EditorGUILayout.Foldout(ability.isExpanded, string.IsNullOrEmpty(ability.stringValue) ? "高级：限定技能链（不限定）" : "高级：限定技能链（已设置）", true);
            if (ability.isExpanded)
                using (new CombatInspectorIndentScope())
                {
                    var labels = new List<string> { "不限定：所有技能与普通动作" };
                    var ids = new List<string> { "" }; var search = new List<string> { "all none 所有 不限定" };
                    if (set.abilityLibrary)
                        foreach (var item in set.abilityLibrary.abilities ?? new List<CombatAbilityDefinition>())
                            if (item != null && !ids.Contains(item.id))
                            { labels.Add(item.displayName); ids.Add(item.id); search.Add(item.displayName + " " + item.aliases + " " + item.id); }
                    ChineseInspector.DrawReferencePopup(ability, "限定技能链", labels, ids, search);
                    EditorGUILayout.LabelField("仅在所选技能及其动作链中生效。", EditorStyles.wordWrappedMiniLabel);
                }
            if (!set.abilityLibrary) EditorGUILayout.LabelField("先在工作台绑定技能与 Buff 库，再选择 Buff 定义。", EditorStyles.wordWrappedMiniLabel);
        }

    }
}
