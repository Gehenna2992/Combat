using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        CombatActionSet hitRuleViewOwner;
        string hitRuleViewActionId,hitRuleViewWindowId;

        void DrawActionActivation(SerializedProperty action)
        {
            var skill = action.FindPropertyRelative("skill");
            if(skill == null) return;
            EditorGUILayout.LabelField(new GUIContent("动作启动时检查条件与消耗，成功后开始冷却。", "启动配置固定在动作零秒。启动前检查条件与费用；成功后扣费并开始冷却。从动画中途衔接进入时也会执行。"), EditorStyles.wordWrappedMiniLabel);
            var bound = set.abilityLibrary?.abilities?.Find(value => value != null && value.actionId == Selected.id);
            if(!skill.FindPropertyRelative("enabled").boolValue)
            {
                EditorGUILayout.LabelField(new GUIContent(bound!=null?"此动作仍使用旧启动配置，请先升级。":"此动作尚未启用时间轴启动配置。",bound!=null?"升级会迁移旧技能启动配置。迁移失败时原配置保留，原因显示在下方诊断中。":"升级会将原资源消耗迁入时间轴，并保留已有启动条件。"),EditorStyles.wordWrappedMiniLabel);
                if(GUILayout.Button("升级为时间轴启动配置"))
                {
                    action.serializedObject.ApplyModifiedProperties();
                    if(bound!=null)MigrateLegacySkillBuffs();else timeline.AddActivation();
                    action.serializedObject.Update();RefreshAll();
                }
                if(!skill.FindPropertyRelative("enabled").boolValue)
                {
                    if(bound==null)EditorGUILayout.PropertyField(action.FindPropertyRelative("cost"),new GUIContent("旧资源消耗"));
                    CombatAbilityGUI.DrawConditions(action.FindPropertyRelative("requirements"),set.abilityLibrary,false);
                    return;
                }
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("技能身份", EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())
                {
                    EditorGUILayout.LabelField(new GUIContent("绑定技能", "技能库维护名称、别名和入口动作。此动作的消耗、条件与效果都在时间轴配置。"),new GUIContent(bound?.displayName ?? "未绑定：按独立动作结算"), EditorStyles.wordWrappedLabel);
                    if(GUILayout.Button("打开技能身份与 Buff 定义")) CombatAbilityEditor.Open(set);
                }
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("消耗与冷却", EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())
                {
                    EditorGUILayout.PropertyField(skill.FindPropertyRelative("cooldown"), new GUIContent("冷却时间（秒）", "成功启动后开始计时；启动失败不会扣费或进入冷却"));
                    CombatAbilityGUI.DrawCosts(skill.FindPropertyRelative("costs"), set.abilityLibrary);
                    var legacyCost=action.FindPropertyRelative("cost");
                    if(legacyCost.floatValue>0)
                    {
                        var costs=skill.FindPropertyRelative("costs");
                        bool hasResource=false;
                        for(int i=0;i<costs.arraySize;i++)if(costs.GetArrayElementAtIndex(i).FindPropertyRelative("attributeId").stringValue==CombatAttributeKeys.Resource)hasResource=true;
                        EditorGUILayout.LabelField(new GUIContent("旧资源消耗 "+legacyCost.floatValue.ToString("0.###")+" 未参与结算。",hasResource?"当前使用上方资源消耗，可清除保留的旧值。":"可将旧资源消耗迁入上方列表，再清除旧值。"),EditorStyles.wordWrappedMiniLabel);
                        if(GUILayout.Button(hasResource?"清除不参与结算的旧消耗":"迁入旧资源消耗"))
                        {
                            if(!hasResource)
                            {
                                int index=costs.arraySize++;var item=costs.GetArrayElementAtIndex(index);
                                item.FindPropertyRelative("attributeId").stringValue=CombatAttributeKeys.Resource;
                                item.FindPropertyRelative("amount").floatValue=legacyCost.floatValue;
                            }
                            legacyCost.floatValue=0;
                        }
                    }
                }
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("启动条件（全部满足）", EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())
                {
                    CombatAbilityGUI.DrawConditions(skill.FindPropertyRelative("conditions"), set.abilityLibrary, false);
                    var legacy = action.FindPropertyRelative("requirements");
                    if(legacy.arraySize > 0)
                    {
                        EditorGUILayout.Space(5);
                        EditorGUILayout.LabelField("已有动作基础条件（同样参与启动检查）", EditorStyles.miniBoldLabel);
                        CombatAbilityGUI.DrawConditions(legacy, set.abilityLibrary, false);
                    }
                }
            }
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField(new GUIContent("命中效果在“命中”窗口配置；定时施加在 Buff 轨道配置。", "伤害倍率、命中或未命中后施加 Buff，都在“命中”窗口配置。时间点施加与区间持有在 Buff 轨道配置。"), EditorStyles.wordWrappedMiniLabel);
        }

        void DrawHitDamageRules(SerializedProperty window)
        {
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var damage = window.FindPropertyRelative("damageRules");
                damage.isExpanded = EditorGUILayout.Foldout(damage.isExpanded, "条件伤害强化（"+damage.arraySize+"）", true);
                if(damage.isExpanded)
                    using(new CombatInspectorIndentScope()) CombatAbilityGUI.DrawDamageRules(damage, set.abilityLibrary);
            }
        }
        void DrawHitWindowRules(SerializedProperty window)
        {
            var rules=window.FindPropertyRelative("effectRules");
            PrepareHitRuleView(rules,set,Selected?.id,window.FindPropertyRelative("id").stringValue);
            float previousLabelWidth=EditorGUIUtility.labelWidth,previousFieldWidth=EditorGUIUtility.fieldWidth;
            EditorGUIUtility.labelWidth=Mathf.Min(previousLabelWidth,110);
            EditorGUIUtility.fieldWidth=50;
            try
            {
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    EditorGUILayout.LabelField("命中结果与效果（"+rules.arraySize+" 条规则）", EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(new GUIContent("按结果与条件修改属性、施加 Buff 或开放动作机会。", "每条规则独立配置触发结果、次数与条件。同一次结果先检查所有规则的条件，再执行结果，因此同次属性变化或新加 Buff 不会改变其他规则的判断。"), EditorStyles.wordWrappedMiniLabel,GUILayout.MinWidth(0),GUILayout.ExpandWidth(true));
                    DrawHitEffectRules(rules);
                }
            }
            finally
            {
                EditorGUIUtility.labelWidth=previousLabelWidth;
                EditorGUIUtility.fieldWidth=previousFieldWidth;
            }
        }
        void PrepareHitRuleView(SerializedProperty rules,CombatActionSet owner,string actionId,string windowId)
        {
            if(hitRuleViewOwner==owner&&hitRuleViewActionId==actionId&&hitRuleViewWindowId==windowId)return;
            hitRuleViewOwner=owner;hitRuleViewActionId=actionId;hitRuleViewWindowId=windowId;
            for(int i=0;i<rules.arraySize;i++)rules.GetArrayElementAtIndex(i).isExpanded=false;
        }
        static string CompactHitRuleTitle(string title,float width)
        {
            string singleLine=title.Replace('\n',' ').Replace('\r',' ');
            int length=Mathf.Min(singleLine.Length,20);
            string result=singleLine.Substring(0,length)+(length<singleLine.Length?"…":"");
            float available=Mathf.Max(20,width-18);
            while(length>1&&EditorStyles.foldout.CalcSize(new GUIContent(result)).x>available)
            {
                length--;result=singleLine.Substring(0,length)+"…";
            }
            return result;
        }
        void DrawHitEffectRules(SerializedProperty rules)
        {
            if(rules.arraySize == 0)
                EditorGUILayout.LabelField(new GUIContent("尚未添加规则。请从下方选择触发结果与施加对象。", "可命中后强化自身、影响每个接触的敌人，或检查敌人已有 Buff 后施加另一效果。"), EditorStyles.wordWrappedMiniLabel);
            for(int i=0;i<rules.arraySize;i++)
            {
                var rule = rules.GetArrayElementAtIndex(i);
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    bool removed = false;
                    using(new EditorGUILayout.HorizontalScope())
                    {
                        string title = rule.FindPropertyRelative("displayName").stringValue;
                        if(string.IsNullOrWhiteSpace(title))title="结果规则 "+(i+1);
                        var titleRect=GUILayoutUtility.GetRect(0,EditorGUIUtility.singleLineHeight,GUILayout.ExpandWidth(true));
                        rule.isExpanded=EditorGUI.Foldout(titleRect,rule.isExpanded,new GUIContent(CompactHitRuleTitle(title,titleRect.width),title),true);
                        if(GUILayout.Button("删除", GUILayout.Width(43))) { rules.DeleteArrayElementAtIndex(i); removed=true; }
                    }
                    if(removed) break;
                    if(!rule.isExpanded)
                    {
                        EditorGUILayout.LabelField(HitRuleSummary(rule),EditorStyles.wordWrappedMiniLabel,GUILayout.MinWidth(0),GUILayout.ExpandWidth(true));
                        continue;
                    }
                    using(new CombatInspectorIndentScope())
                    {
                        EditorGUILayout.PropertyField(rule.FindPropertyRelative("displayName"), new GUIContent("规则名称"));
                        var trigger=rule.FindPropertyRelative("trigger");
                        trigger.enumValueIndex = EditorGUILayout.Popup(new GUIContent("触发结果", "选择哪个命中结果触发这条规则"), trigger.enumValueIndex, HitTriggerNames);
                        bool miss=trigger.enumValueIndex==(int)CombatHitEffectTrigger.Miss;
                        var frequency=rule.FindPropertyRelative("frequency");
                        frequency.enumValueIndex = EditorGUILayout.Popup(new GUIContent("触发次数", "本动作一次适合命中后强化自身；每个敌人一次适合范围攻击；每次结果允许多段叠层或刷新"), frequency.enumValueIndex, new[]{"本动作一次","每个敌人一次","每次符合结果"});
                        if(miss) EditorGUILayout.LabelField(new GUIContent("窗口完整结束且未有效命中时执行，只能影响自身。", "没有普通命中或破防时执行。格挡、弹反或闪避属于未有效命中；打断、跳过窗口不触发。此时没有本次接触敌人，条件只能检查自身，Buff 只能施加给自身。"), EditorStyles.wordWrappedMiniLabel);
                        else EditorGUILayout.LabelField(new GUIContent("条件中的“目标”指本次实际接触的敌人。", "范围攻击对每个接触的敌人分别检查条件。“普通命中”与“造成破防”分别触发，不含格挡、弹反与闪避；这些防御结果使用各自的触发选项。"),EditorStyles.wordWrappedMiniLabel);
                        var conditions=rule.FindPropertyRelative("conditions");
                        conditions.isExpanded=EditorGUILayout.Foldout(conditions.isExpanded,conditions.arraySize==0?"施加条件 · 无条件":"施加条件（"+conditions.arraySize+"，全部满足）",true);
                        if(conditions.isExpanded)CombatAbilityGUI.DrawConditions(conditions,set.abilityLibrary,false,false,true,true,miss);
                        CombatAbilityGUI.DrawAttributeChanges(rule.FindPropertyRelative("attributeChanges"),set.abilityLibrary,miss);
                        CombatAbilityGUI.DrawEffectApplications(rule.FindPropertyRelative("applications"),set.abilityLibrary,miss);
                        CombatAbilityGUI.DrawOpportunities(rule.FindPropertyRelative("opportunities"),set.abilityLibrary,set);
                        if(GUILayout.Button("添加结果 ▾")) ShowHitResultMenu(rule);
                        CombatAbilityGUI.DrawRequiredAbility(rule.FindPropertyRelative("requiredAbilityId"),set.abilityLibrary);
                        if(rule.FindPropertyRelative("useTriggerRange").boolValue)
                        {
                            EditorGUILayout.LabelField("保留的旧触发范围："+rule.FindPropertyRelative("triggerStart").floatValue.ToString("0.###")+"～"+rule.FindPropertyRelative("triggerEnd").floatValue.ToString("0.###")+" 秒；本规则同时遵守该范围与当前命中窗口。",EditorStyles.wordWrappedMiniLabel);
                            EditorGUILayout.PropertyField(rule.FindPropertyRelative("triggerStart"),new GUIContent("旧范围开始（秒）"));
                            EditorGUILayout.PropertyField(rule.FindPropertyRelative("triggerEnd"),new GUIContent("旧范围结束（秒）"));
                            if(GUILayout.Button(new GUIContent("移除旧范围限制","移除后仅跟随当前命中窗口的时间范围。")))
                            {
                                rule.FindPropertyRelative("useTriggerRange").boolValue=false;
                                rule.FindPropertyRelative("triggerStart").floatValue=0;rule.FindPropertyRelative("triggerEnd").floatValue=0;
                            }
                        }
                        string scope=rule.FindPropertyRelative("sharedScopeId").stringValue;
                        if(!string.IsNullOrEmpty(scope))
                            EditorGUILayout.LabelField("旧动作级规则已迁移：本动作的其他命中窗口使用同组规则时共享触发次数。",EditorStyles.wordWrappedMiniLabel);
                    }
                }
            }
            if(GUILayout.Button("添加规则 ▾"))
            {
                rules.serializedObject.ApplyModifiedProperties();ShowHitRuleMenu();rules.serializedObject.Update();
            }
        }
        string HitRuleSummary(SerializedProperty rule)
            => CombatRuleSummary.DescribeHitRule(rule, set ? set.abilityLibrary : null);
        void ShowHitRuleMenu()
        {
            var owner=set;string actionId=Selected?.id,windowId=timeline?.SelectionId;
            var menu=new GenericMenu();
            Add("普通命中/强化自身",CombatHitEffectTrigger.Hit,CombatEffectTarget.Self,false);
            Add("普通命中/影响每个敌人",CombatHitEffectTrigger.Hit,CombatEffectTarget.Target,false);
            Add("普通命中/敌人持有指定 Buff 时",CombatHitEffectTrigger.Hit,CombatEffectTarget.Target,true);
            Add("普通命中/自定义属性或动作机会",CombatHitEffectTrigger.Hit,CombatEffectTarget.Target,false,false);
            Add("窗口结束未有效命中/影响自身",CombatHitEffectTrigger.Miss,CombatEffectTarget.Self,false);
            Add("防御结果/攻击被格挡",CombatHitEffectTrigger.Blocked,CombatEffectTarget.Self,false);
            Add("防御结果/攻击被弹反",CombatHitEffectTrigger.Parried,CombatEffectTarget.Self,false);
            Add("防御结果/攻击造成破防",CombatHitEffectTrigger.GuardBroken,CombatEffectTarget.Target,false);
            menu.ShowAsContext();
            void Add(string label,CombatHitEffectTrigger trigger,CombatEffectTarget target,bool requireBuff,bool addBuff=true)
                =>menu.AddItem(new GUIContent(label),false,()=>
                {
                    if(!TryResolveHitWindow(owner,actionId,windowId,out var window))return;
                    int actionIndex=owner.actions.FindIndex(item=>item!=null&&item.id==actionId);
                    int windowIndex=owner.actions[actionIndex].windows.IndexOf(window);
                    var serialized=new SerializedObject(owner);serialized.Update();
                    var rules=serialized.FindProperty("actions").GetArrayElementAtIndex(actionIndex)
                        .FindPropertyRelative("windows").GetArrayElementAtIndex(windowIndex).FindPropertyRelative("effectRules");
                    PrepareHitRuleView(rules,owner,actionId,windowId);
                    Undo.SetCurrentGroupName("添加命中结果规则");AddHitRuleWithResult(rules,trigger,target,requireBuff,addBuff);
                    serialized.ApplyModifiedProperties();EditorUtility.SetDirty(owner);RefreshSelection();detail?.MarkDirtyRepaint();
                });
        }
        internal static readonly string[] HitTriggerNames={"普通命中","窗口结束未有效命中","被格挡","被弹反","被闪避","被完美闪避","造成破防"};
        internal static void AddHitRule(SerializedProperty rules, CombatHitEffectTrigger trigger, CombatEffectTarget target, bool requireBuff)
            => AddHitRuleWithResult(rules,trigger,target,requireBuff,true);
        static void AddHitRuleWithResult(SerializedProperty rules, CombatHitEffectTrigger trigger, CombatEffectTarget target, bool requireBuff, bool addBuff)
        {
            for(int i=0;i<rules.arraySize;i++)rules.GetArrayElementAtIndex(i).isExpanded=false;
            int index=rules.arraySize++;var rule=rules.GetArrayElementAtIndex(index);
            rule.FindPropertyRelative("id").stringValue=Guid.NewGuid().ToString("N");
            rule.FindPropertyRelative("displayName").stringValue=requireBuff?"敌人持有 Buff 时施加":trigger==CombatHitEffectTrigger.Miss?"未命中后影响自身":
                (trigger==CombatHitEffectTrigger.Hit?"命中后":trigger==CombatHitEffectTrigger.GuardBroken?"破防后":trigger==CombatHitEffectTrigger.Blocked?"攻击被格挡后":"攻击被弹反后")+(target==CombatEffectTarget.Self?"影响自身":"影响敌人");
            rule.FindPropertyRelative("trigger").enumValueIndex=(int)trigger;
            rule.FindPropertyRelative("frequency").enumValueIndex=(int)(target==CombatEffectTarget.Self?CombatHitEffectFrequency.OncePerAction:CombatHitEffectFrequency.OncePerTarget);
            rule.FindPropertyRelative("requiredAbilityId").stringValue="";
            rule.FindPropertyRelative("sharedScopeId").stringValue="";
            rule.FindPropertyRelative("useTriggerRange").boolValue=false;
            rule.FindPropertyRelative("triggerStart").floatValue=0;rule.FindPropertyRelative("triggerEnd").floatValue=0;
            var conditions=rule.FindPropertyRelative("conditions");conditions.ClearArray();conditions.isExpanded=requireBuff;
            if(requireBuff)
            {
                conditions.arraySize=1;var condition=conditions.GetArrayElementAtIndex(0);
                condition.FindPropertyRelative("kind").enumValueIndex=(int)CombatConditionKind.Effect;
                condition.FindPropertyRelative("subject").enumValueIndex=(int)CombatConditionSubject.Target;
                condition.FindPropertyRelative("key").stringValue="";
                condition.FindPropertyRelative("expected").boolValue=true;
                condition.FindPropertyRelative("comparison").enumValueIndex=(int)CombatAttributeComparison.GreaterOrEqual;
                condition.FindPropertyRelative("value").floatValue=0;
            }
            var applications=rule.FindPropertyRelative("applications");applications.ClearArray();
            rule.FindPropertyRelative("attributeChanges").ClearArray();rule.FindPropertyRelative("opportunities").ClearArray();
            if(addBuff) CombatAbilityGUI.AddEffectApplication(applications,target);
            rule.isExpanded=true;
        }
        void ShowHitResultMenu(SerializedProperty rule)
        {
            var owner=set;string actionId=Selected?.id,windowId=hitRuleViewWindowId,ruleId=rule.FindPropertyRelative("id").stringValue;
            rule.serializedObject.ApplyModifiedProperties();
            var menu=new GenericMenu();
            menu.AddItem(new GUIContent("修改属性"),false,()=>Add("attributeChanges"));
            menu.AddItem(new GUIContent("施加 Buff"),false,()=>Add("applications"));
            menu.AddItem(new GUIContent("开放动作机会"),false,()=>Add("opportunities"));
            menu.ShowAsContext();
            void Add(string collection)
            {
                if(!TryResolveHitWindow(owner,actionId,windowId,out var window))return;
                int actionIndex=owner.actions.FindIndex(value=>value!=null&&value.id==actionId),windowIndex=owner.actions[actionIndex].windows.IndexOf(window);
                int index=window.effectRules?.FindIndex(value=>value!=null&&value.id==ruleId)??-1;if(index<0)return;
                var serialized=new SerializedObject(owner);serialized.Update();
                var item=serialized.FindProperty("actions").GetArrayElementAtIndex(actionIndex).FindPropertyRelative("windows").GetArrayElementAtIndex(windowIndex)
                    .FindPropertyRelative("effectRules").GetArrayElementAtIndex(index);
                var results=item.FindPropertyRelative(collection);if(results==null)return;
                var target=CombatEffectTarget.Self;
                if(collection=="attributeChanges")CombatAbilityGUI.AddAttributeChange(results,target);
                else if(collection=="applications")CombatAbilityGUI.AddEffectApplication(results,target);
                else CombatAbilityGUI.AddOpportunity(results);
                item.isExpanded=true;Undo.SetCurrentGroupName("添加命中结果");serialized.ApplyModifiedProperties();
                EditorUtility.SetDirty(owner);ChineseInspector.NotifyReferenceChanged(owner);detail?.MarkDirtyRepaint();
            }
        }
    }
}
