using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool comboExpanded, comboOverridesExpanded, sustainExitExpanded;

        void DrawComboDetails(SerializedProperty action, SerializedObject serialized, bool selectedTrack)
        {
            bool recordOnly = selectedTrack && timeline.SelectionKind == CombatTimelineItem.ComboRecordPoint;
            bool resumeOnly = selectedTrack && timeline.SelectionKind == CombatTimelineItem.ComboResumeWindow;
            var group = CombatComboRules.FindGroup(set, action.FindPropertyRelative("comboGroupId").stringValue);
            if (!resumeOnly)
            {
                DrawFields(action, "comboGroupId");
                if (!string.IsNullOrEmpty(action.FindPropertyRelative("comboGroupId").stringValue))
                {
                    using var indent = new CombatInspectorIndentScope();
                    DrawFields(action, "comboStage", "comboRecordMode");
                    if (!recordOnly &&
                        action.FindPropertyRelative("comboRecordMode").enumValueIndex == (int)CombatComboRecordMode.TimelinePoint &&
                        GUILayout.Button("编辑时间轴记录点"))
                    {
                        serialized.ApplyModifiedProperties();
                        timeline.SelectComboRecordPoint();
                        serialized.Update();
                        return;
                    }
                }
                if (!recordOnly && GUILayout.Button(group == null ? "打开公共连招组配置" : "在公共配置中编辑此组"))
                {
                    var context = set;
                    string groupId = group?.id;
                    EditorApplication.delayCall += () => CombatComboGroupWindow.Open(context, groupId);
                }
            }
            if (recordOnly) return;

            var memory = action.FindPropertyRelative("comboMemoryPolicy");
            var resume = action.FindPropertyRelative("comboResumePolicy");
            var inherit = action.FindPropertyRelative("inheritSharedTransitions");
            var disabled = action.FindPropertyRelative("disabledSharedTransitionIds");
            bool recoveryOverride = memory.enumValueIndex != (int)CombatComboMemoryPolicy.Inherit ||
                resume.enumValueIndex != (int)CombatComboResumePolicy.Inherit;
            bool hasRules = group?.sharedTransitions?.Count > 0;
            bool ruleOverride = (group != null && !inherit.boolValue) || disabled.arraySize > 0;
            if (!resumeOnly)
                comboOverridesExpanded = EditorGUILayout.Foldout(comboOverridesExpanded,
                    new GUIContent("本动作的连招例外" + (recoveryOverride || ruleOverride ? "（已覆盖）" : "（继承）"),
                        "设置本动作的记忆处理、恢复窗口与共享跳转继承。"), true);
            if (!resumeOnly && !comboOverridesExpanded) return;

            using (new CombatInspectorIndentScope(!resumeOnly))
            {
                DrawFields(action, "comboMemoryPolicy");
                DrawComboResumePolicy(action);
                if (!resumeOnly && resume.enumValueIndex == (int)CombatComboResumePolicy.Window &&
                    GUILayout.Button("编辑时间轴恢复窗口"))
                {
                    serialized.ApplyModifiedProperties();
                    timeline.SelectComboResumeWindow();
                    serialized.Update();
                    return;
                }
                if (recoveryOverride && GUILayout.Button("恢复继承连招组记忆与恢复规则"))
                {
                    memory.enumValueIndex = (int)CombatComboMemoryPolicy.Inherit;
                    resume.enumValueIndex = (int)CombatComboResumePolicy.Inherit;
                }
                if (!resumeOnly && (hasRules || ruleOverride))
                {
                    EditorGUILayout.Space(4);
                    DrawFields(action, "inheritSharedTransitions");
                    if (inherit.boolValue) DrawDisabledSharedRules(action, group?.sharedTransitions);
                }
            }
        }

        void DrawComboResumePolicy(SerializedProperty action)
        {
            var policy=action.FindPropertyRelative("comboResumePolicy");
            EditorGUI.BeginChangeCheck();int choice=EditorGUILayout.Popup("攻击恢复方式",policy.enumValueIndex,new[]{"跟随已记忆连招组","禁止攻击恢复","自定义恢复窗口"});
            if(EditorGUI.EndChangeCheck())
            {
                policy.enumValueIndex=choice;
                if(choice==(int)CombatComboResumePolicy.Window)
                {
                    float duration=action.FindPropertyRelative("duration").floatValue;
                    var start=action.FindPropertyRelative("comboResumeStart");var end=action.FindPropertyRelative("comboResumeEnd");
                    if(!CombatValidation.Finite(start.floatValue)||!CombatValidation.Finite(end.floatValue)||start.floatValue<0||end.floatValue<=start.floatValue||end.floatValue>duration)
                    {start.floatValue=0;end.floatValue=duration;}
                }
            }
        }

        void DrawDisabledSharedRules(SerializedProperty action, List<ActionTransition> rules)
        {
            var disabled = action.FindPropertyRelative("disabledSharedTransitionIds");
            if ((rules == null || rules.Count == 0) && disabled.arraySize == 0) return;
            disabled.isExpanded = EditorGUILayout.Foldout(disabled.isExpanded, "单独禁用共享跳转（" + disabled.arraySize + "）", true);
            if (!disabled.isExpanded) return;

            using var indent = new CombatInspectorIndentScope();
            var local = action.FindPropertyRelative("transitions");
            if (rules != null)
            {
                foreach (var rule in rules)
                {
                    if (rule == null) continue;
                    int index = -1;
                    for (int n = 0; n < disabled.arraySize; n++)
                        if (disabled.GetArrayElementAtIndex(n).stringValue == rule.id) { index = n; break; }
                    bool independent = false;
                    for (int n = 0; n < local.arraySize; n++)
                        if (local.GetArrayElementAtIndex(n).FindPropertyRelative("id").stringValue == rule.id) { independent = true; break; }
                    if (independent)
                    {
                        EditorGUILayout.LabelField("独立 · " + rule.displayName, EditorStyles.wordWrappedMiniLabel);
                        continue;
                    }
                    bool value = EditorGUILayout.ToggleLeft("禁用 · " + rule.displayName, index >= 0);
                    if (value && index < 0)
                    {
                        int next = disabled.arraySize++;
                        disabled.GetArrayElementAtIndex(next).stringValue = rule.id;
                    }
                    else if (!value && index >= 0) disabled.DeleteArrayElementAtIndex(index);
                }
            }
            for (int i = disabled.arraySize - 1; i >= 0; i--)
            {
                string id = disabled.GetArrayElementAtIndex(i).stringValue;
                if (rules?.Any(rule => rule != null && rule.id == id) == true) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("已删除的共享跳转", EditorStyles.miniLabel);
                    if (GUILayout.Button("移除记录", GUILayout.Width(68))) disabled.DeleteArrayElementAtIndex(i);
                }
            }
        }

        void DrawSustainDetails(SerializedProperty sustain)
        {
            EditorGUILayout.LabelField("维持方式",EditorStyles.boldLabel);
            using(new CombatInspectorIndentScope())
            {
                DrawFields(sustain,"inputKey","mode","playback");
                if(sustain.FindPropertyRelative("mode").enumValueIndex==(int)CombatSustainMode.RepeatPress)
                    DrawFields(sustain,"initialSeconds","extensionSeconds");
                DrawFields(sustain,"maximumSeconds","resourcePerSecond");
            }
            bool repeat=sustain.FindPropertyRelative("mode").enumValueIndex==(int)CombatSustainMode.RepeatPress;
            EditorGUILayout.LabelField(new GUIContent(repeat?"连点续时，续时耗尽后退出。":"按住维持，松开后退出。",
                "最大维持为零表示不设总时限。资源耗尽也会退出。进入维持段后按游戏秒累计，卡肉时暂停计时。"),EditorStyles.wordWrappedMiniLabel);
            sustainExitExpanded=EditorGUILayout.Foldout(sustainExitExpanded,new GUIContent("退出目标与混合","配置松开／续时耗尽、达到时限和资源耗尽时的退出目标；目标留空时播放当前动画的退出段。"),true);
            if(sustainExitExpanded)
            {
                using(new CombatInspectorIndentScope())
                {
                DrawFields(sustain,"releaseActionId");
                if(sustain.FindPropertyRelative("maximumSeconds").floatValue>0)DrawFields(sustain,"maximumActionId");
                if(sustain.FindPropertyRelative("resourcePerSecond").floatValue>0)DrawFields(sustain,"exhaustedActionId");
                DrawFields(sustain,"exitBlendSeconds");
                EditorGUILayout.LabelField("目标留空时播放当前动画的退出段。",EditorStyles.wordWrappedMiniLabel);
                }
            }
            var levels=sustain.FindPropertyRelative("chargeLevels");
            levels.isExpanded=EditorGUILayout.Foldout(levels.isExpanded,new GUIContent("蓄力释放等级（"+levels.arraySize+"）","松键／续时结束时选择已达到的最高等级；达到最大时限与资源耗尽使用各自的退出目标。"),true);
            if(!levels.isExpanded)return;
            using(new CombatInspectorIndentScope())
            {
            if(levels.arraySize>1&&GUILayout.Button("按最低维持时间排序"))SortChargeLevels(levels);
            for(int i=0;i<levels.arraySize;i++)
            {
                var level=levels.GetArrayElementAtIndex(i);
                using(new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("蓄力等级 "+(i+1),EditorStyles.miniBoldLabel);
                    if(GUILayout.Button("删除",GUILayout.Width(45))){levels.DeleteArrayElementAtIndex(i);break;}
                }
                using(new CombatInspectorIndentScope())DrawFields(level,"displayName","minimumSeconds","actionId");
            }
            if(GUILayout.Button("添加蓄力等级"))
            {
                int i=levels.arraySize++;ChineseInspector.InitializeArrayItem(levels,i);
                levels.GetArrayElementAtIndex(i).FindPropertyRelative("displayName").stringValue="蓄力等级 "+(i+1);
            }
            }
        }
        public static void SortChargeLevels(SerializedProperty levels)
        {
            for(int i=0;i<levels.arraySize-1;i++)
            {
                int smallest=i;float threshold=levels.GetArrayElementAtIndex(i).FindPropertyRelative("minimumSeconds").floatValue;
                for(int n=i+1;n<levels.arraySize;n++)
                {
                    float value=levels.GetArrayElementAtIndex(n).FindPropertyRelative("minimumSeconds").floatValue;
                    if(value<threshold){smallest=n;threshold=value;}
                }
                if(smallest!=i)levels.MoveArrayElement(smallest,i);
            }
        }

        public static List<string> CollectSimulationInputKeys(CombatActionSet source)
        {
            var keys=new List<string>{"attack","guard","dodge"};
            if(!source)return keys;
            foreach(var binding in source.inputProfile?.bindings??new List<CombatInputBinding>())if(binding!=null)keys.Add(binding.key);
            var actions=CombatConfigurationValidation.CollectActions(source,new List<string>());
            void AddEdges(IEnumerable<ActionTransition> edges)
            {
                foreach(var edge in edges??Enumerable.Empty<ActionTransition>())
                    foreach(var token in edge?.sequence??new List<InputToken>())if(token!=null&&token.gesture!=InputGesture.Automatic)
                    {keys.Add(token.key);keys.AddRange(token.modifiers??new List<string>());}
            }
            foreach(var action in actions)
            {if(action?.sustain?.enabled==true)keys.Add(action.sustain.inputKey);AddEdges(action?.transitions);}
            AddEdges(source.idleTransitions);
            foreach(var module in source.modules??new List<CombatModule>())if(module)AddEdges(module.entryTransitions);
            foreach(var group in CombatComboValidation.CollectGroups(source,actions,new List<string>()))
            {
                if(group?.resumeInput!=null&&group.resumeInput.gesture!=InputGesture.Automatic)
                {keys.Add(group.resumeInput.key);keys.AddRange(group.resumeInput.modifiers??new List<string>());}
                AddEdges(group?.sharedTransitions);
            }
            return keys.Where(key=>!string.IsNullOrWhiteSpace(key)).Distinct(StringComparer.Ordinal).ToList();
        }
        string BehaviorStatus(CombatActionRunner runner)
        {
            string text="";var current=runner.Current;
            if(current?.Definition.sustain?.enabled==true)
            {
                string phase=current.Phase==CombatActionPhase.Enter?"进入":current.Phase==CombatActionPhase.Sustain?"维持":"退出";
                string key=current.Definition.sustain.inputKey;
                string chargeText="";var levels=current.Definition.sustain.chargeLevels;
                if(levels!=null&&levels.Count>0)
                {
                    int index=current.ChargeLevel-1;
                    string name=index>=0&&index<levels.Count?levels[index].displayName:"未达释放等级";
                    chargeText=" · 蓄力："+name;
                }
                text+=$"\n持续动作：{phase} · 累计维持 {current.SustainTime:F2} 秒 · 循环 {current.SustainLoops} 次{chargeText} · {key}{(runner.Inputs.IsPressed(key)?"已按住":"已松开")}";
            }
            var memory=runner.ComboMemory;
            if(memory!=null)text+=$"\n连招记忆：{memory.DisplayName} · 已记第 {memory.RecordedStage} 段 · 下一段 {memory.NextStage} · 剩余 {memory.RemainingSeconds:F2} 秒";
            return text;
        }
    }
}
