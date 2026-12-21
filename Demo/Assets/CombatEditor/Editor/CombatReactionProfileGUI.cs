using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    internal static class CombatReactionProfileGUI
    {
        static readonly string[] StrengthNames={"轻击","重击","击飞"};
        static readonly string[] DirectionNames={"不限方向","正面","背面","左侧","右侧"};
        static void Field(SerializedObject source,string name,string label,string tooltip=null)
            =>EditorGUILayout.PropertyField(source.FindProperty(name),new GUIContent(label,tooltip??label));
        static void Field(SerializedProperty source,string name,string label,string tooltip=null)
            =>EditorGUILayout.PropertyField(source.FindPropertyRelative(name),new GUIContent(label,tooltip??label));

        internal static void Draw(SerializedObject asset,CombatActionSet set)
        {
            Field(asset,"displayName","中文名称");Field(asset,"aliases","搜索别名");
            EditorGUILayout.LabelField("修改会影响所有引用此资产的动作集；需要单独调整时，请在工作台创建独立副本。",EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("死亡表现", EditorStyles.boldLabel);
                Field(asset, "deathClip", "死亡动画", "生命值归零时，卡肉结束后播放一次并保持结束姿势。请选择适用于当前角色骨架的动画片段。");
                if (asset.FindProperty("deathClip").objectReferenceValue)
                    Field(asset, "deathBlendSeconds", "动画混合（秒）", "从当前姿势切换到死亡动画所用的时间。");
            }
            EditorGUILayout.Space(6);
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("韧性与霸体",EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())
                {
                    Field(asset,"initialPoise","基础韧性","用作此角色的韧性上限基础值。Buff 可增减上限。当有效上限为 0 时关闭韧性保护。");
                    var poiseBreakAction = asset.FindProperty("poiseBreakActionId");
                    DrawActionReference(poiseBreakAction, set, "破韧动作",
                        "当前韧性归零时强制切换到该动作，霸体无法阻止。动作期间仍可受伤，普通命中不会打断该动作。");
                    if (!string.IsNullOrEmpty(poiseBreakAction.stringValue))
                        Field(asset, "poiseBreakBlendSeconds", "破韧混合（秒）", "从当前姿势过渡到破韧动作的时间。");
                    Field(asset,"poiseRecoveryDelay","破韧恢复时间（秒）",
                        "当前韧性归零后开始计时，结束时按当时的韧性上限回满。继续削韧不会延长倒计时。设为 0 立即回满。");
                    Field(asset,"superArmorTag","霸体标签","持有此标签时抑制普通受击响应；标签可由 Buff 授予。攻击可选择穿透霸体");
                }
            }
            EditorGUILayout.Space(6);EditorGUILayout.LabelField("响应规则",EditorStyles.boldLabel);
            EditorGUILayout.LabelField("先匹配结果、方向与强度，再选最高优先级。同优先级优先匹配明确方向。普通受击无匹配时只结算命中效果。",EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("攻击被弹反时，按攻击方命中窗口的攻击强度匹配。",EditorStyles.wordWrappedMiniLabel);
            var rules=asset.FindProperty("rules");
            if(rules.arraySize==0)EditorGUILayout.LabelField("尚无响应规则。添加普通受击、破防或攻击被弹反等规则。",EditorStyles.wordWrappedMiniLabel);
            for(int i=0;i<rules.arraySize;i++)
            {
                var rule=rules.GetArrayElementAtIndex(i);
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    bool removed=false;
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        string name=rule.FindPropertyRelative("displayName").stringValue;
                        rule.isExpanded=EditorGUILayout.Foldout(rule.isExpanded,string.IsNullOrWhiteSpace(name)?"响应规则 "+(i+1):name,true);
                        if(GUILayout.Button("删除",GUILayout.Width(43))){rules.DeleteArrayElementAtIndex(i);removed=true;}
                    }
                    if(removed)break;
                    if(!rule.isExpanded){EditorGUILayout.LabelField(Summary(rule,set),EditorStyles.wordWrappedMiniLabel);continue;}
                    using(new CombatInspectorIndentScope())
                    {
                        Field(rule,"displayName","规则名称");
                        var role=rule.FindPropertyRelative("role");role.enumValueIndex=EditorGUILayout.Popup("角色身份",role.enumValueIndex,new[]{"本角色是防守方","本角色是攻击方"});
                        var outcome=rule.FindPropertyRelative("outcome");outcome.enumValueIndex=EditorGUILayout.Popup("触发结果",outcome.enumValueIndex,OutcomeNames(role.enumValueIndex));
                        var direction=rule.FindPropertyRelative("direction");direction.enumValueIndex=EditorGUILayout.Popup(new GUIContent("对方所在方向","相对本角色朝向判定正面、背面、左侧或右侧"),direction.enumValueIndex,DirectionNames);
                        var minimum=rule.FindPropertyRelative("minimumStrength");minimum.enumValueIndex=EditorGUILayout.Popup("最低攻击强度",minimum.enumValueIndex,StrengthNames);
                        var maximum=rule.FindPropertyRelative("maximumStrength");maximum.enumValueIndex=EditorGUILayout.Popup("最高攻击强度",maximum.enumValueIndex,StrengthNames);
                        DrawActionReference(rule.FindPropertyRelative("actionId"),set);
                        Field(rule,"priority","规则优先级");Field(rule,"blendSeconds","动画混合（秒）");
                    }
                }
            }
            if(GUILayout.Button("添加响应规则 ▾"))
            {
                asset.ApplyModifiedProperties();ShowAddMenu(asset.targetObject as CombatReactionProfile);asset.Update();
            }
        }

        internal static string[] OutcomeNames(int role)=>role==(int)CombatReactionRole.Attacker
            ?new[]{"攻击普通命中","攻击被格挡","攻击被弹反","攻击被闪避","攻击被完美闪避","攻击造成破防"}
            :new[]{"普通受击","格挡成功","弹反成功","闪避成功","完美闪避成功","自身被破防"};

        internal static string Summary(SerializedProperty rule,CombatActionSet set)
        {
            int role=rule.FindPropertyRelative("role").enumValueIndex,outcome=rule.FindPropertyRelative("outcome").enumValueIndex;
            int direction=rule.FindPropertyRelative("direction").enumValueIndex;
            string actionId=rule.FindPropertyRelative("actionId").stringValue;
            var actions=set?CombatConfigurationValidation.CollectActions(set,new List<string>()):new List<CombatAction>();
            var action=actions.Find(item=>item!=null&&item.id==actionId);
            string name=string.IsNullOrWhiteSpace(actionId)?"未指定响应动作":action?.displayName??"动作引用待检查";
            var outcomes=OutcomeNames(role);
            int minimum=rule.FindPropertyRelative("minimumStrength").enumValueIndex,maximum=rule.FindPropertyRelative("maximumStrength").enumValueIndex;
            string strength=minimum>=0&&maximum>=minimum&&maximum<StrengthNames.Length
                ?minimum==maximum?StrengthNames[minimum]:StrengthNames[minimum]+"～"+StrengthNames[maximum]:"强度范围待检查";
            return (outcome>=0&&outcome<outcomes.Length?outcomes[outcome]:"未知结果")+" · "+
                (direction>=0&&direction<DirectionNames.Length?DirectionNames[direction]:"未知方向")+" · "+strength+" → "+name;
        }

        static void DrawActionReference(SerializedProperty property,CombatActionSet set,string label="响应动作",string tooltip=null)
        {
            if(!set){EditorGUILayout.PropertyField(property,new GUIContent(label+"标识","选择使用此资产的动作集后，可按中文名称或英文别名搜索"));return;}
            var labels=new List<string>{"未指定"};var ids=new List<string>{""};var search=new List<string>{"none"};
            foreach(var action in CombatConfigurationValidation.CollectActions(set,new List<string>()))
                if(action!=null&&!ids.Contains(action.id))
                {labels.Add(action.displayName+"（"+action.module+"）");ids.Add(action.id);search.Add(action.displayName+" "+action.aliases+" "+action.module+" "+action.id);}
            ChineseInspector.DrawReferencePopup(property,label,labels,ids,search,tooltip);
        }

        static void ShowAddMenu(CombatReactionProfile profile)
        {
            if(!profile)return;
            var menu=new GenericMenu();
            Add("普通受击",CombatReactionRole.Defender,HitOutcome.Hit);
            Add("格挡响应",CombatReactionRole.Defender,HitOutcome.Blocked);
            Add("破防响应",CombatReactionRole.Defender,HitOutcome.GuardBroken);
            Add("弹反成功",CombatReactionRole.Defender,HitOutcome.Parried);
            Add("攻击被弹反",CombatReactionRole.Attacker,HitOutcome.Parried);
            Add("完美闪避成功",CombatReactionRole.Defender,HitOutcome.PerfectDodged);
            menu.ShowAsContext();
            void Add(string label,CombatReactionRole role,HitOutcome outcome)
                =>menu.AddItem(new GUIContent(label),false,()=>
                {
                    if(!profile)return;Undo.RecordObject(profile,"添加受击响应规则");
                    profile.rules??=new List<CombatReactionRule>();
                    profile.rules.Add(new CombatReactionRule{displayName=label,role=role,outcome=outcome});
                    var serialized=new SerializedObject(profile);serialized.Update();
                    var rules=serialized.FindProperty("rules");rules.GetArrayElementAtIndex(rules.arraySize-1).isExpanded=true;
                    EditorUtility.SetDirty(profile);ChineseInspector.NotifyReferenceChanged(profile);
                });
        }
    }
}
