using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool referenceRefreshPending;
        CombatComboGroup CurrentComboGroup => CombatComboRules.FindGroup(set,Selected?.comboGroupId);

        void OnReferenceChanged(UnityEngine.Object changed)
        {
            if(!this||showLocomotion||!set||referenceRefreshPending)return;
            bool relevant=changed==set||changed==set.inputProfile||changed==set.abilityLibrary||changed==set.reactionProfile||
                EnemyMode&&(changed==enemy||changed==enemy?.behaviorTree)||
                (set.modules?.Any(module=>module&&(changed==module||changed==module.actionSet))??false)||
                (set.actions?.Any(action=>action?.windows?.Any(window=>window?.feedback==changed||
                    window?.outcomeFeedbacks?.Any(item=>item!=null&&item.feedback==changed)==true)==true)??false);
            if(!relevant)return;
            referenceRefreshPending=true;
            EditorApplication.delayCall+=()=>
            {
                if(!this)return;referenceRefreshPending=false;
                if(!showLocomotion)RefreshAll();
            };
        }

        static List<int> MatchingActionIndices(CombatActionSet value,string query)
        {
            var result=new List<int>();if(!value||value.actions==null)return result;
            var terms=(query??"").Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            var allActions=CombatConfigurationValidation.CollectActions(value,new List<string>());
            var groups=CombatComboValidation.CollectGroups(value,allActions,new List<string>());
            for(int i=0;i<value.actions.Count;i++)
            {
                var action=value.actions[i];if(action==null)continue;
                var group=groups.Find(item=>item.id==action.comboGroupId);
                string text=string.Join(" ",action.displayName,action.aliases,action.module,action.id,group?.displayName,group?.aliases);
                if(terms.All(term=>text.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0))result.Add(i);
            }
            return result;
        }

        static string UniqueActionName(CombatActionSet value,string proposed)
        {
            string name=proposed;int suffix=2;
            while(value.actions?.Any(action=>action!=null&&action.displayName==name)==true)name=proposed+" "+suffix++;
            return name;
        }

        internal static CombatActionSet FindComboGroupOwner(CombatActionSet value,CombatComboGroup group)
        {
            if(!value||group==null)return null;
            if(value.comboGroups?.Contains(group)==true)return value;
            foreach(var module in value.modules??new List<CombatModule>())
                if(module&&module.actionSet&&module.actionSet.comboGroups?.Contains(group)==true)return module.actionSet;
            return null;
        }

        static CombatAction CopyIndependentAction(CombatActionSet value,CombatAction source)
        {
            var copy=source.Copy();copy.id=Guid.NewGuid().ToString("N");
            if(copy.skill!=null)copy.skill.abilityId="";
            copy.displayName=UniqueActionName(value,source.displayName+" 副本");
            copy.transitions=CombatComboRules.EffectiveTransitions(source,CombatComboRules.FindGroup(value,source.comboGroupId));
            copy.comboGroupId="";copy.comboStage=1;copy.disabledSharedTransitionIds=new List<string>();
            foreach(var window in copy.windows??new List<CombatWindow>())if(window!=null)
            {
                window.id=Guid.NewGuid().ToString("N");
                foreach(var rule in window.damageRules??new List<CombatAbilityDamageRule>())if(rule!=null){rule.id=Guid.NewGuid().ToString("N");if(rule.requiredAbilityId==source.skill?.abilityId)rule.requiredAbilityId="";}
                foreach(var rule in window.effectRules??new List<CombatHitEffectRule>())if(rule!=null)
                {
                    rule.id=Guid.NewGuid().ToString("N");if(rule.requiredAbilityId==source.skill?.abilityId)rule.requiredAbilityId="";
                    foreach(var opportunity in rule.opportunities??new List<CombatActionOpportunity>())if(opportunity!=null)
                    {
                        opportunity.id=Guid.NewGuid().ToString("N");
                        foreach(var choice in opportunity.choices??new List<CombatOpportunityChoice>())if(choice!=null)
                        {choice.id=Guid.NewGuid().ToString("N");if(opportunity.recipient==CombatOpportunityRecipient.Self&&string.IsNullOrEmpty(choice.memberId)&&choice.actionId==source.id)choice.actionId=copy.id;}
                    }
                }
            }
            foreach(var window in copy.interruptWindows??new List<CombatInterruptWindow>())if(window!=null)
            {window.id=Guid.NewGuid().ToString("N");for(int i=0;i<(window.actionIds?.Count??0);i++)if(window.actionIds[i]==source.id)window.actionIds[i]=copy.id;}
            foreach(var edge in copy.transitions)
            {
                if(edge==null)continue;edge.id=Guid.NewGuid().ToString("N");edge.inheritedComboGroupId=null;
                if(edge.targetId==source.id&&string.IsNullOrEmpty(edge.targetModuleId))edge.targetId=copy.id;
            }
            foreach(var marker in copy.syncMarkers??new List<CombatSyncMarker>())if(marker!=null)marker.id=Guid.NewGuid().ToString("N");
            foreach(var cue in copy.audioCues??new List<CombatAudioCue>())if(cue!=null)cue.id=Guid.NewGuid().ToString("N");
            foreach(var cue in copy.effectCues??new List<CombatEffectCue>())if(cue!=null)cue.id=Guid.NewGuid().ToString("N");
            foreach(var shot in copy.cameraShots??new List<CombatCameraShot>())
                if(shot!=null)CombatTimeline.AssignNewCameraShotIds(shot,Guid.NewGuid().ToString("N"));
            foreach(var cue in copy.buffCues??new List<CombatBuffCue>())if(cue!=null)
            {cue.id=Guid.NewGuid().ToString("N");if(cue.requiredAbilityId==source.skill?.abilityId)cue.requiredAbilityId="";}
            if(copy.sustain!=null)
            {
                if(copy.sustain.releaseActionId==source.id)copy.sustain.releaseActionId=copy.id;
                if(copy.sustain.maximumActionId==source.id)copy.sustain.maximumActionId=copy.id;
                if(copy.sustain.exhaustedActionId==source.id)copy.sustain.exhaustedActionId=copy.id;
                foreach(var level in copy.sustain.chargeLevels??new List<CombatChargeLevel>())
                    if(level?.actionId==source.id)level.actionId=copy.id;
            }
            return copy;
        }

        void StepSimulation()
        {
            if(preview?.World==null)return;
            preview.Resume();preview.Tick(1f/Mathf.Clamp(set?set.authoringFps:60,1,240));preview.Pause();
            FollowSimulatedAction();UpdateStatus();Repaint();
        }

        void FollowSimulatedAction()
        {
            var current=EnemyMode?preview?.World?.target.runner.Current:preview?.World?.player.runner.Current;
            if(current!=null&&set)
            {
                int index=set.actions.FindIndex(action=>action!=null&&action.id==current.Definition.id);
                if(index>=0&&index!=selected){selected=index;inspectorScroll=Vector2.zero;RefreshList();RefreshSelection();}
            }
            scrub?.SetValueWithoutNotify(preview?.Cursor??0);timeline?.SetCursor(preview?.Cursor??0);
        }

        void CreateFeedbackAsset(bool independentCopy)
            =>CreateHitFeedbackAsset(independentCopy,null);

        void CreateHitFeedbackAsset(bool independentCopy,HitOutcome? outcome)
        {
            var window=timeline?.SelectedWindow;if(window==null||window.kind!=CombatWindowKind.Hit)return;
            var owner=set;string actionId=Selected?.id,windowId=window.id;
            var source=outcome.HasValue?window.outcomeFeedbacks?.Find(item=>item!=null&&item.outcome==outcome.Value)?.feedback:window.feedback;
            string proposed=independentCopy&&source?source.displayName+" 副本":Selected.displayName+" "+(outcome.HasValue?OutcomeName((int)outcome.Value)+" ":"")+"打击反馈";
            string folder=Path.GetDirectoryName(AssetDatabase.GetAssetPath(set))?.Replace('\\','/');
            string path=EditorUtility.SaveFilePanelInProject("保存打击反馈",proposed,"asset","选择打击反馈的保存位置",string.IsNullOrEmpty(folder)?"Assets":folder);
            if(string.IsNullOrEmpty(path)||!TryResolveHitWindow(owner,actionId,windowId,out window))return;
            var profile=independentCopy&&source?Instantiate(source):CreateInstance<HitFeedbackProfile>();
            profile.displayName=proposed;AssetDatabase.CreateAsset(profile,path);
            Undo.RegisterCreatedObjectUndo(profile,"创建打击反馈");
            Undo.RecordObject(owner,"设置命中打击反馈");
            if(outcome.HasValue)
            {
                window.outcomeFeedbacks??=new List<CombatOutcomeFeedback>();
                var item=window.outcomeFeedbacks.Find(value=>value!=null&&value.outcome==outcome.Value);
                if(item==null){item=new CombatOutcomeFeedback{outcome=outcome.Value};window.outcomeFeedbacks.Add(item);}
                item.feedback=profile;feedbackEditorOutcome=(int)outcome.Value;
            }
            else{window.feedback=profile;feedbackEditorOutcome=-1;}
            EditorUtility.SetDirty(owner);
            feedbackExpanded=true;Validate();detail?.MarkDirtyRepaint();
        }

        void DrawSelectedTransition(SerializedProperty action,SerializedObject serialized)
        {
            if(timeline.SelectedTransition==null)return;
            SerializedProperty edge;
            if(timeline.SelectedTransitionIsInherited)
            {
                var group=timeline.SelectedTransitionGroup;if(group==null)return;
                EditorGUILayout.LabelField("继承自连招组",group.displayName,EditorStyles.wordWrappedLabel);
                EditorGUILayout.LabelField(new GUIContent("共享跳转：修改会影响继承此规则的动作。","单独调整本动作的派生时机，请转为独立窗口；移动、闪避和大招的取消权限在打断窗口中设置。"),EditorStyles.wordWrappedMiniLabel);
                if(GUILayout.Button("转为本动作独立窗口")){serialized.ApplyModifiedProperties();timeline.OverrideSelectedSharedTransition();serialized.Update();return;}
                if(GUILayout.Button("本动作禁用此共享窗口")){serialized.ApplyModifiedProperties();timeline.DisableSelectedSharedTransition();serialized.Update();return;}
                int groupIndex=set.comboGroups?.FindIndex(item=>ReferenceEquals(item,group))??-1;
                if(groupIndex<0)
                {
                    var source=FindComboGroupOwner(set,group);
                    EditorGUILayout.LabelField("该共享跳转来自装配的动作集："+(source?source.displayName:"来源缺失"),EditorStyles.wordWrappedMiniLabel);
                    if(source&&GUILayout.Button("打开来源动作集"))
                    {
                        string member=source.actions?.Find(item=>item!=null&&item.comboGroupId==group.id)?.id;
                        EditorApplication.delayCall+=()=>Open(source,member);
                    }
                    return;
                }
                var groupProperty=serialized.FindProperty("comboGroups").GetArrayElementAtIndex(groupIndex);
                int ruleIndex=group.sharedTransitions?.FindIndex(item=>item!=null&&item.id==timeline.SelectionId)??-1;if(ruleIndex<0)return;
                edge=groupProperty.FindPropertyRelative("sharedTransitions").GetArrayElementAtIndex(ruleIndex);
                EditorGUILayout.Space(4);EditorGUILayout.LabelField("组内共享配置（影响继承者）",EditorStyles.miniBoldLabel);
                using(new CombatInspectorIndentScope())
                ChineseInspector.DrawSharedTransition(edge,set);
                return;
            }
            int index=Selected.transitions.FindIndex(item=>item!=null&&item.id==timeline.SelectionId);if(index<0)return;
            edge=action.FindPropertyRelative("transitions").GetArrayElementAtIndex(index);
            if(timeline.SelectedTransitionOverridesShared)
            {
                EditorGUILayout.LabelField(new GUIContent("本动作使用独立跳转。","可单独调整开始与结束；恢复共享窗口会移除本动作的独立调整。"),EditorStyles.wordWrappedMiniLabel);
                if(GUILayout.Button("恢复组内共享窗口")){serialized.ApplyModifiedProperties();timeline.RestoreSelectedSharedTransition();serialized.Update();return;}
            }
            EditorGUILayout.LabelField("跳转目标",EditorStyles.boldLabel);
            using(new CombatInspectorIndentScope())DrawFields(edge,"displayName","targetModuleId","targetId");
            if(string.IsNullOrEmpty(edge.FindPropertyRelative("targetId").stringValue))
                EditorGUILayout.LabelField("请选择目标动作，再配置触发输入。",EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space();EditorGUILayout.LabelField("触发输入",EditorStyles.boldLabel);
            using(new CombatInspectorIndentScope())DrawInputSequence(edge.FindPropertyRelative("sequence"));
            CombatPreInputGUI.Draw(edge,true);
            EditorGUILayout.Space();EditorGUILayout.LabelField("触发条件与混合",EditorStyles.boldLabel);
            using(new CombatInspectorIndentScope())
            {
                DrawFields(edge,"requiresHit","blendSeconds");
                ChineseInspector.DrawConditions(edge.FindPropertyRelative("conditions"),set);
            }
            transitionExpanded=EditorGUILayout.Foldout(transitionExpanded,new GUIContent("动作衔接与输入细节","调整姿态混合曲线、目标起播位置、同步标记和竞争优先级。姿态混合按游戏秒计。"),true);
            if(transitionExpanded)
            {
                using(new CombatInspectorIndentScope())
                {
                    if(edge.FindPropertyRelative("blendSeconds").floatValue>0)
                    {
                        DrawFields(edge,"blendCurve");
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            if(GUILayout.Button("平滑"))edge.FindPropertyRelative("blendCurve").animationCurveValue=AnimationCurve.EaseInOut(0,0,1,1);
                            if(GUILayout.Button("线性"))edge.FindPropertyRelative("blendCurve").animationCurveValue=AnimationCurve.Linear(0,0,1,1);
                            if(GUILayout.Button("快速切入"))edge.FindPropertyRelative("blendCurve").animationCurveValue=new AnimationCurve(new Keyframe(0,0,3,3),new Keyframe(1,1,0,0));
                        }
                    }
                    DrawFields(edge,"syncMode");
                    if(edge.FindPropertyRelative("syncMode").enumValueIndex==(int)CombatTransitionSyncMode.Marker)DrawFields(edge,"syncMarker");
                    else DrawFields(edge,"targetStart");
                    DrawFields(edge,"priority");var sequence=edge.FindPropertyRelative("sequence");
                    if(sequence.arraySize>1)DrawFields(edge,"sequenceGap");
                    bool held=false;for(int i=0;i<sequence.arraySize;i++)if(sequence.GetArrayElementAtIndex(i).FindPropertyRelative("gesture").enumValueIndex==(int)InputGesture.Hold)held=true;
                    if(held)DrawFields(edge,"minimumHold");
                }
            }
        }

        internal static string ActionContentSummary(CombatActionSet value,CombatAction action)
        {
            if(action==null)return "尚未选择动作";
            var parts=new List<string>();
            int windows=action.windows?.Count(item=>item!=null)??0;
            int transitions=CombatComboRules.EffectiveTransitions(action,CombatComboRules.FindGroup(value,action.comboGroupId)).Count(item=>item!=null);
            int interrupts=action.interruptWindows?.Count(item=>item!=null)??0;
            int buffs=action.buffCues?.Count(item=>item!=null)??0;
            int markers=action.syncMarkers?.Count(item=>item!=null)??0;
            bool activation=action.skill?.enabled==true||action.cost>0||action.requirements?.Count>0||
                value?.abilityLibrary?.abilities?.Exists(item=>item!=null&&item.actionId==action.id)==true;
            if(activation)parts.Add("启动配置");
            if(windows>0)parts.Add("判定窗口 "+windows);
            if(transitions>0)parts.Add("跳转 "+transitions);
            if(interrupts>0)parts.Add("打断 "+interrupts);
            if(buffs>0)parts.Add("Buff "+buffs);
            if(action.sustain?.enabled==true)parts.Add("持续维持");
            if(action.tracking?.enabled==true)parts.Add("攻击追踪");
            if(!string.IsNullOrEmpty(action.comboGroupId)&&action.comboRecordMode==CombatComboRecordMode.TimelinePoint)parts.Add("连招记录点");
            if(action.comboResumePolicy!=CombatComboResumePolicy.Disabled&&
                (action.comboResumePolicy==CombatComboResumePolicy.Window||action.allowComboResume))parts.Add("连招恢复");
            if(markers>0)parts.Add("同步标记 "+markers);
            return parts.Count==0?"在时间轴右键添加所需内容。":"已配置："+string.Join(" · ",parts);
        }

        bool DrawActionOverview(SerializedProperty action,SerializedObject serialized)
        {
            bool bake=false;
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("动作信息",EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())
                {
                    DrawFields(action,"displayName","module","aliases");
                }
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("动画与时间轴",EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())
                {
                    EditorGUILayout.LabelField(Selected.clip?Selected.clip.name:"未指定动画",EditorStyles.wordWrappedLabel);
                    EditorGUILayout.LabelField($"{Selected.duration:0.###} 秒",EditorStyles.miniLabel);
                    EditorGUILayout.LabelField(ActionContentSummary(set,Selected),EditorStyles.wordWrappedMiniLabel);
                    if(GUILayout.Button("编辑动画片段")){serialized.ApplyModifiedProperties();timeline.SelectAnimation();serialized.Update();}
                    bool hasActivation=Selected.skill?.enabled==true||Selected.cost>0||Selected.requirements?.Count>0||
                        set.abilityLibrary?.abilities?.Exists(item=>item!=null&&item.actionId==Selected.id)==true;
                    if(hasActivation&&GUILayout.Button("编辑启动配置")){serialized.ApplyModifiedProperties();timeline.SelectActivation();serialized.Update();}
                    if(Selected.sustain?.enabled==true&&GUILayout.Button("编辑持续维持段")){serialized.ApplyModifiedProperties();timeline.SelectSustain();serialized.Update();}
                    if(Selected.tracking?.enabled==true&&GUILayout.Button("编辑攻击追踪")){serialized.ApplyModifiedProperties();timeline.SelectTracking();serialized.Update();}
                }
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var group=CurrentComboGroup;
                comboExpanded=EditorGUILayout.Foldout(comboExpanded,new GUIContent("连招归属与例外","选择动作所属的连招组与段数。记忆时限在组共享设置中配置；恢复窗口在时间轴编辑。"),true);
                if(comboExpanded)
                    using(new CombatInspectorIndentScope())DrawComboDetails(action,serialized,false);
                else if(group!=null)
                    EditorGUILayout.LabelField(group.displayName+" · 第 "+Selected.comboStage+" 段",EditorStyles.wordWrappedMiniLabel);
            }
            if(!string.IsNullOrEmpty(action.FindPropertyRelative("comboGroupId").stringValue))DrawComboGroupDetails(action,serialized);
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                motionExpanded=EditorGUILayout.Foldout(motionExpanded,"位移制作",true);
                if(motionExpanded)
                    using(new CombatInspectorIndentScope())bake=DrawMotion(action);
            }
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                identityExpanded=EditorGUILayout.Foldout(identityExpanded,"稳定标识",true);
                if(identityExpanded)
                    using(new CombatInspectorIndentScope())DrawFields(action,"id");
            }
            return bake;
        }
    }
}
