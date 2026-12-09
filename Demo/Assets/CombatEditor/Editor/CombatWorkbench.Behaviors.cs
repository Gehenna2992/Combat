using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool comboExpanded, comboGroupExpanded, sustainExitExpanded,comboOverridesExpanded,comboResumeAdvanced;
        bool comboGroupMemoryExpanded=true;

        void DrawComboDetails(SerializedProperty action, SerializedObject serialized, bool selectedTrack)
        {
            bool recordOnly=selectedTrack&&timeline.SelectionKind==CombatTimelineItem.ComboRecordPoint;
            bool resumeOnly=selectedTrack&&timeline.SelectionKind==CombatTimelineItem.ComboResumeWindow;
            if(!resumeOnly)
            {
                DrawFields(action,"comboGroupId");
                if(!selectedTrack&&GUILayout.Button("新建连招组"))
                {
                    var groups=serialized.FindProperty("comboGroups");
                    int index=groups.arraySize++;var group=groups.GetArrayElementAtIndex(index);ChineseInspector.InitializeComboGroup(group);
                    action.FindPropertyRelative("comboGroupId").stringValue=group.FindPropertyRelative("id").stringValue;
                    action.FindPropertyRelative("comboStage").intValue=1;comboGroupExpanded=true;
                }
                if(!string.IsNullOrEmpty(action.FindPropertyRelative("comboGroupId").stringValue))
                {
                    using(new CombatInspectorIndentScope())
                    {
                    DrawFields(action,"comboStage","comboRecordMode");
                    if(action.FindPropertyRelative("comboRecordMode").enumValueIndex==(int)CombatComboRecordMode.TimelinePoint&&timeline.SelectionKind!=CombatTimelineItem.ComboRecordPoint)
                        if(GUILayout.Button("编辑时间轴记录点")){serialized.ApplyModifiedProperties();timeline.SelectComboRecordPoint();serialized.Update();return;}
                    }
                    if(!selectedTrack)
                    {
                        var group=CombatComboRules.FindGroup(set,action.FindPropertyRelative("comboGroupId").stringValue);
                        var owner=FindComboGroupOwner(set,group);
                        if(owner)
                        {
                            var sharedOwner=owner==set?serialized:new SerializedObject(owner);
                            var groups=sharedOwner.FindProperty("comboGroups");
                            for(int i=0;i<groups.arraySize;i++)
                                if(groups.GetArrayElementAtIndex(i).FindPropertyRelative("id").stringValue==group.id)
                                {DrawSharedRuleOverrides(action,groups.GetArrayElementAtIndex(i));break;}
                        }
                    }
                }
            }
            if(!recordOnly)
            {
                bool hasOverride=action.FindPropertyRelative("comboMemoryPolicy").enumValueIndex!=(int)CombatComboMemoryPolicy.Inherit||
                    action.FindPropertyRelative("comboResumePolicy").enumValueIndex!=(int)CombatComboResumePolicy.Inherit||action.FindPropertyRelative("allowComboResume").boolValue;
                if(!resumeOnly)comboOverridesExpanded=EditorGUILayout.Foldout(comboOverridesExpanded,new GUIContent("本动作的连招例外"+(hasOverride?"（已覆盖）":"（继承）"),"普通中间动作使用已记忆连招组的默认规则；在此设置清空记忆、禁止恢复或特殊恢复窗口。"),true);
                if(resumeOnly||comboOverridesExpanded)
                {
                    using(new CombatInspectorIndentScope(!resumeOnly))
                    {
                    DrawFields(action,"comboMemoryPolicy");DrawComboResumePolicy(action);
                    bool custom=action.FindPropertyRelative("comboResumePolicy").enumValueIndex==(int)CombatComboResumePolicy.Window||
                        (action.FindPropertyRelative("comboResumePolicy").enumValueIndex==(int)CombatComboResumePolicy.Inherit&&action.FindPropertyRelative("allowComboResume").boolValue);
                    if(custom&&timeline.SelectionKind!=CombatTimelineItem.ComboResumeWindow)
                        if(GUILayout.Button("编辑时间轴恢复窗口")){serialized.ApplyModifiedProperties();timeline.SelectComboResumeWindow();serialized.Update();return;}
                    if(hasOverride&&GUILayout.Button("恢复继承连招组规则"))
                    {
                        action.FindPropertyRelative("comboMemoryPolicy").enumValueIndex=(int)CombatComboMemoryPolicy.Inherit;
                        action.FindPropertyRelative("comboResumePolicy").enumValueIndex=(int)CombatComboResumePolicy.Inherit;action.FindPropertyRelative("allowComboResume").boolValue=false;
                    }
                    }
                }
            }
        }

        void DrawComboGroupDetails(SerializedProperty action,SerializedObject serialized)
        {
            var groups=serialized.FindProperty("comboGroups");
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
            comboGroupExpanded=EditorGUILayout.Foldout(comboGroupExpanded,new GUIContent("连招组设置（共享）","修改会影响使用此连招组的动作；本动作的跳转时机与打断权限在时间轴编辑。"),true);
            if(!comboGroupExpanded)return;
            using(new CombatInspectorIndentScope())
            {
            string id=action.FindPropertyRelative("comboGroupId").stringValue;
            int groupIndex=-1;for(int i=0;i<groups.arraySize;i++)if(groups.GetArrayElementAtIndex(i).FindPropertyRelative("id").stringValue==id){groupIndex=i;break;}
            if(groupIndex<0)
            {
                if(string.IsNullOrEmpty(id)){EditorGUILayout.LabelField("选择当前动作所属的连招组后编辑。",EditorStyles.wordWrappedMiniLabel);return;}
                var source=FindComboGroupOwner(set,CombatComboRules.FindGroup(set,id));
                if(!source){EditorGUILayout.LabelField("所属连招组未找到，请重新选择或检查模组装配。",EditorStyles.wordWrappedMiniLabel);return;}
                var imported=new SerializedObject(source);var importedGroups=imported.FindProperty("comboGroups");
                for(int i=0;i<importedGroups.arraySize;i++)
                {
                    var group=importedGroups.GetArrayElementAtIndex(i);if(group.FindPropertyRelative("id").stringValue!=id)continue;
                    EditorGUILayout.LabelField("来源动作集："+source.displayName,EditorStyles.wordWrappedMiniLabel);
                    if(GUILayout.Button("打开连招组来源动作集"))
                    {
                        string member=source.actions?.Find(item=>item!=null&&item.comboGroupId==id)?.id;
                        EditorApplication.delayCall+=()=>{if(source)Open(source,member);};
                    }
                    break;
                }
                return;
            }
            var selectedGroup=groups.GetArrayElementAtIndex(groupIndex);
            EditorGUILayout.LabelField(new GUIContent("共享范围："+selectedGroup.FindPropertyRelative("displayName").stringValue,"以下修改影响使用该组的所有动作。记忆时限不会因冲刺、格挡等中间行为重新计时。"),EditorStyles.wordWrappedMiniLabel);
            DrawFields(selectedGroup,"displayName","aliases");
            comboGroupMemoryExpanded=EditorGUILayout.Foldout(comboGroupMemoryExpanded,"记忆与攻击恢复",true);
            if(comboGroupMemoryExpanded)
            {
            using(new CombatInspectorIndentScope())
            {
            DrawFields(selectedGroup,"memorySeconds","resetOnModuleChange","useSharedSettings");
            if(selectedGroup.FindPropertyRelative("useSharedSettings").boolValue)
            {
                DrawFields(selectedGroup,"defaultMemoryPolicy","defaultAllowResume");
            }
            else EditorGUILayout.LabelField(new GUIContent("当前沿用中间动作的独立记忆设置。","启用统一规则后，设为继承的动作使用组默认设置；已有动作例外仍会保留。"),EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("攻击恢复输入",EditorStyles.miniBoldLabel);
            using(new CombatInspectorIndentScope())ChineseInspector.DrawInputToken(selectedGroup.FindPropertyRelative("resumeInput"),set,false);
            comboResumeAdvanced=EditorGUILayout.Foldout(comboResumeAdvanced,"恢复输入缓存与混合",true);
            if(comboResumeAdvanced)
                using(new CombatInspectorIndentScope())DrawFields(selectedGroup,"bufferSeconds","priority","blendSeconds");
            }
            }
            ChineseInspector.DrawSharedTransitions(selectedGroup.FindPropertyRelative("sharedTransitions"),set);
            }
            }
        }

        void DrawSharedRuleOverrides(SerializedProperty action,SerializedProperty selectedGroup)
        {
            if(selectedGroup.FindPropertyRelative("sharedTransitions").arraySize>0)
            {
                EditorGUILayout.Space(4);EditorGUILayout.LabelField("本动作的共享跳转继承",EditorStyles.miniBoldLabel);
                using(new CombatInspectorIndentScope())
                {
                DrawFields(action,"inheritSharedTransitions");
                if(!action.FindPropertyRelative("inheritSharedTransitions").boolValue)
                    EditorGUILayout.LabelField("本动作仅使用自己的动作跳转／派生。",EditorStyles.wordWrappedMiniLabel);
                else DrawDisabledSharedRules(action,selectedGroup);
                }
            }
        }
        void DrawComboResumePolicy(SerializedProperty action)
        {
            var policy=action.FindPropertyRelative("comboResumePolicy");var legacy=action.FindPropertyRelative("allowComboResume");
            int effective=policy.enumValueIndex==0&&legacy.boolValue?(int)CombatComboResumePolicy.Window:policy.enumValueIndex;
            EditorGUI.BeginChangeCheck();int choice=EditorGUILayout.Popup("攻击恢复方式",effective,new[]{"跟随已记忆连招组","禁止攻击恢复","自定义恢复窗口"});
            if(EditorGUI.EndChangeCheck())
            {
                policy.enumValueIndex=choice;legacy.boolValue=choice==(int)CombatComboResumePolicy.Window;
                if(choice==(int)CombatComboResumePolicy.Window)
                {
                    float duration=action.FindPropertyRelative("duration").floatValue;
                    var start=action.FindPropertyRelative("comboResumeStart");var end=action.FindPropertyRelative("comboResumeEnd");
                    if(!CombatValidation.Finite(start.floatValue)||!CombatValidation.Finite(end.floatValue)||start.floatValue<0||end.floatValue<=start.floatValue||end.floatValue>duration)
                    {start.floatValue=0;end.floatValue=duration;}
                }
            }
        }
        void DrawDisabledSharedRules(SerializedProperty action,SerializedProperty group)
        {
            var rules=group.FindPropertyRelative("sharedTransitions");if(rules.arraySize==0)return;
            var disabled=action.FindPropertyRelative("disabledSharedTransitionIds");
            disabled.isExpanded=EditorGUILayout.Foldout(disabled.isExpanded,"单独禁用共享跳转（"+disabled.arraySize+"）",true);
            if(!disabled.isExpanded)return;
            using(new CombatInspectorIndentScope())
            {
            for(int i=0;i<rules.arraySize;i++)
            {
                var rule=rules.GetArrayElementAtIndex(i);string id=rule.FindPropertyRelative("id").stringValue;int index=-1;
                for(int n=0;n<disabled.arraySize;n++)if(disabled.GetArrayElementAtIndex(n).stringValue==id){index=n;break;}
                var local=action.FindPropertyRelative("transitions");bool independent=false;
                for(int n=0;n<local.arraySize;n++)if(local.GetArrayElementAtIndex(n).FindPropertyRelative("id").stringValue==id){independent=true;break;}
                if(independent)
                {
                    EditorGUILayout.LabelField("独立 · "+rule.FindPropertyRelative("displayName").stringValue+"（不受共享禁用影响）",EditorStyles.wordWrappedMiniLabel);
                    continue;
                }
                bool value=EditorGUILayout.ToggleLeft("禁用 · "+rule.FindPropertyRelative("displayName").stringValue,index>=0);
                if(value&&index<0){int n=disabled.arraySize++;disabled.GetArrayElementAtIndex(n).stringValue=id;}
                else if(!value&&index>=0)disabled.DeleteArrayElementAtIndex(index);
            }
            for(int i=disabled.arraySize-1;i>=0;i--)
            {
                string id=disabled.GetArrayElementAtIndex(i).stringValue;bool found=false;
                for(int n=0;n<rules.arraySize;n++)if(rules.GetArrayElementAtIndex(n).FindPropertyRelative("id").stringValue==id){found=true;break;}
                if(found)continue;
                using(new EditorGUILayout.HorizontalScope())
                {EditorGUILayout.LabelField("已删除的共享跳转",EditorStyles.miniLabel);if(GUILayout.Button("移除记录",GUILayout.Width(68)))disabled.DeleteArrayElementAtIndex(i);}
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
