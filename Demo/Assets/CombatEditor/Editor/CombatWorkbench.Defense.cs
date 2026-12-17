using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] int hitInspectorPage;
        bool reactionProfileViewing;
        Toolbar hitInspectorTabs;
        ToolbarToggle[] hitInspectorToggles;
        int feedbackEditorOutcome = -1;

        void BuildTargetFacingControl(VisualElement parent)
        {
            targetFacingDegrees=CombatPreview.NormalizeTargetFacing(targetFacingDegrees);
            var facing=new FloatField("目标朝向（度）"){name="目标朝向（度）",value=targetFacingDegrees,isDelayed=true,
                tooltip="以场景水平朝向为准：180° 朝向攻击者，0° 背对攻击者，90°／270° 侧对攻击者。修改会立即旋转目标，保留当前试打、时间与播放／暂停状态。"};
            facing.style.width=215;facing.labelElement.style.minWidth=105;facing.labelElement.style.width=105;facing.labelElement.style.flexShrink=0;
            facing.RegisterValueChangedCallback(evt=>
            {
                targetFacingDegrees=CombatPreview.NormalizeTargetFacing(evt.newValue,targetFacingDegrees);
                facing.SetValueWithoutNotify(targetFacingDegrees);preview?.SetTargetFacing(targetFacingDegrees);Repaint();
            });
            parent.Add(facing);
        }

        void BuildHitInspectorTabs(VisualElement parent)
        {
            hitInspectorTabs=WrappingToolbar();hitInspectorTabs.name="命中配置页签";
            hitInspectorTabs.style.display=DisplayStyle.None;parent.Add(hitInspectorTabs);
            string[] labels={"攻击设置","命中效果","打击反馈"};
            hitInspectorToggles=new ToolbarToggle[labels.Length];
            for(int i=0;i<labels.Length;i++)
            {
                int page=i;
                var tab=new ToolbarToggle(){text=labels[i],name="命中页签-"+labels[i]};
                tab.style.flexGrow=1;tab.RegisterValueChangedCallback(_=>SetHitInspectorPage(page));
                hitInspectorToggles[i]=tab;hitInspectorTabs.Add(tab);
            }
        }

        internal void SetHitInspectorPage(int page)
        {
            hitInspectorPage=Mathf.Clamp(page,0,2);inspectorScroll=Vector2.zero;
            UpdateHitInspectorTabs();UpdateHitEditor();detail?.MarkDirtyRepaint();Repaint();
        }

        void UpdateHitInspectorTabs()
        {
            if(hitInspectorTabs==null)return;
            var window=timeline?.SelectedWindow;
            bool shown=!cameraProfileViewing&&!reactionProfileViewing&&!targetSelectionViewing&&timeline?.SelectionKind==CombatTimelineItem.Window&&timeline.SelectedBuffBranch==null&&window?.kind==CombatWindowKind.Hit;
            hitInspectorTabs.style.display=shown?DisplayStyle.Flex:DisplayStyle.None;
            if(!shown)return;
            int effects=window.effectRules?.Count??0;
            hitInspectorToggles[1].text=effects==0?"命中效果":"命中效果（"+effects+"）";
            hitInspectorToggles[1].tooltip="结果与条件 Buff："+effects+" 条规则";
            int feedbacks=window.outcomeFeedbacks?.Count??0;
            hitInspectorToggles[2].tooltip="基础反馈"+(feedbacks>0?"，另有 "+feedbacks+" 个结果覆盖":"，可按命中结果覆盖");
            for(int i=0;i<hitInspectorToggles.Length;i++)hitInspectorToggles[i].SetValueWithoutNotify(i==hitInspectorPage);
        }

        void DrawSelectedHitBuffBranch(SerializedProperty window)
        {
            int index = timeline.SelectedWindow.buffBranches.FindIndex(item => item?.id == timeline.SelectedBuffBranch.id);
            if (index < 0) return;
            var branch = window.FindPropertyRelative("buffBranches").GetArrayElementAtIndex(index);
            DrawBuffBranchConditions(branch);
            var geometry = branch.FindPropertyRelative("overrideRadius");
            EditorGUILayout.PropertyField(geometry, new GUIContent("更改检测尺寸"));
            if (geometry.boolValue)
            {
                var shape = timeline.SelectedWindow.detection?.shape ?? CombatHitShape.Sphere;
                if (shape == CombatHitShape.Box) DrawFields(branch, "size");
                else if (shape == CombatHitShape.Capsule) DrawFields(branch, "radius", "height");
                else DrawFields(branch, "radius");
            }
            DrawBranchValue(branch, "overrideDamage", "damage", "更改基础伤害");
            DrawBranchValue(branch, "overrideFeedback", "feedback", "更改基础打击反馈");
        }

        void DrawBuffBranchConditions(SerializedProperty branch)
        {
            DrawFields(branch, "displayName", "enabled", "priority");
            InspectorSection("Buff 条件（全部满足）", () =>
            {
                var first = branch.FindPropertyRelative("condition");
                var additional = branch.FindPropertyRelative("additionalConditions");
                bool removeFirst = DrawBuffBranchCondition(first, 1, additional.arraySize > 0);
                int removeIndex = -1;
                for (int i = 0; i < additional.arraySize; i++)
                    if (DrawBuffBranchCondition(additional.GetArrayElementAtIndex(i), i + 2, true))
                        removeIndex = i;

                if (GUILayout.Button("添加条件"))
                {
                    int index = additional.arraySize;
                    additional.arraySize++;
                    additional.GetArrayElementAtIndex(index).boxedValue = new CombatCondition { kind = CombatConditionKind.Effect };
                }
                else if (removeFirst)
                {
                    first.boxedValue = additional.GetArrayElementAtIndex(0).boxedValue;
                    additional.DeleteArrayElementAtIndex(0);
                }
                else if (removeIndex >= 0) additional.DeleteArrayElementAtIndex(removeIndex);
            });
            EditorGUILayout.HelpBox("事件触发时选择优先级最高的匹配分支，同级按创建顺序。区间持续期间沿用本次选择。", MessageType.None);
        }

        bool DrawBuffBranchCondition(SerializedProperty condition, int index, bool removable)
        {
            using var card = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            bool remove;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("条件 " + index, EditorStyles.miniBoldLabel);
                remove = removable && GUILayout.Button("移除", GUILayout.Width(43));
            }
            var kind = condition.FindPropertyRelative("kind");
            var expected = condition.FindPropertyRelative("expected");
            var useRange = condition.FindPropertyRelative("useStackRange");
            int mode = kind.intValue == (int)CombatConditionKind.EffectStacks
                ? (useRange.boolValue ? 3 : 2) : (expected.boolValue ? 0 : 1);
            int newMode = EditorGUILayout.Popup("判断方式", mode, new[] { "持有", "未持有", "层数比较", "层数范围" });
            if (mode != newMode)
            {
                kind.intValue = (int)(newMode >= 2 ? CombatConditionKind.EffectStacks : CombatConditionKind.Effect);
                expected.boolValue = newMode != 1;
                useRange.boolValue = newMode == 3;
            }
            ChineseInspector.Draw(condition.FindPropertyRelative("subject"));
            CombatAbilityGUI.DrawEffectReference(condition.FindPropertyRelative("key"), set.abilityLibrary);
            if (newMode == 2)
            {
                DrawFields(condition, "comparison");
                var value = condition.FindPropertyRelative("value");
                EditorGUI.BeginChangeCheck();
                int stacks = EditorGUILayout.IntField("层数", Mathf.RoundToInt(value.floatValue));
                if (EditorGUI.EndChangeCheck()) value.floatValue = Mathf.Max(0, stacks);
            }
            else if (newMode == 3)
            {
                var minimum = condition.FindPropertyRelative("minimumStacks");
                var maximum = condition.FindPropertyRelative("maximumStacks");
                minimum.intValue = Mathf.Max(0, EditorGUILayout.IntField("最少层数（含）", minimum.intValue));
                maximum.intValue = Mathf.Max(0, EditorGUILayout.IntField("最多层数（含）", maximum.intValue));
                if (minimum.intValue > maximum.intValue)
                    EditorGUILayout.HelpBox("最多层数须大于或等于最少层数。", MessageType.Warning);
            }
            return remove;
        }

        void DrawBranchValue(SerializedProperty branch, string toggle, string field, string label)
        {
            var enabled = branch.FindPropertyRelative(toggle);
            EditorGUILayout.PropertyField(enabled, new GUIContent(label));
            if (enabled.boolValue) ChineseInspector.Draw(branch.FindPropertyRelative(field));
        }

        void DrawSelectedHitWindow(SerializedProperty window,SerializedObject owner)
        {
            if(hitInspectorPage==1){DrawHitWindowRules(window);return;}
            if(hitInspectorPage==2){DrawHitFeedback(window,owner);return;}
            InspectorSection("检测范围",()=>
            {
                EditorGUILayout.PropertyField(window.FindPropertyRelative("requireBuffBranch"),
                    new GUIContent("仅匹配 Buff 分支时检测", "开启后，没有匹配分支时跳过整个命中窗口；分支仍可沿用此处的基础配置。"));
                DrawHitDetection(window);
            });
            InspectorSection("伤害与冲击",()=>
            {
                DrawFields(window,"damage");
                var attack=window.FindPropertyRelative("attack");
                DrawFields(attack,"strength","poiseDamage");
                EditorGUILayout.PropertyField(attack.FindPropertyRelative("skipHitReaction"),
                    new GUIContent("跳过普通受击动作", "普通命中仍结算伤害、击退与打击反馈。格挡、弹反与破防按各自的响应规则处理。"));
                bool knockback=attack.FindPropertyRelative("knockbackDistance").floatValue!=0;
                bool bypass=attack.FindPropertyRelative("bypassSuperArmor").boolValue;
                string impactSummary=(knockback?" · 击退 "+attack.FindPropertyRelative("knockbackDistance").floatValue.ToString("0.###")+" 米":"")+(bypass?" · 忽略霸体":"");
                attack.isExpanded=EditorGUILayout.Foldout(attack.isExpanded,new GUIContent(
                    "击退与霸体"+impactSummary,"配置击退距离，以及是否忽略目标的霸体状态。"),true);
                if(attack.isExpanded)
                    using(new CombatInspectorIndentScope())DrawFields(attack,"knockbackDistance","bypassSuperArmor");
                DrawHitDamageRules(window);
            });
            InspectorSection("防御交互",()=>
            {
                EditorGUILayout.PropertyField(window.FindPropertyRelative("blockable"),new GUIContent("此攻击可被格挡"));
                EditorGUILayout.PropertyField(window.FindPropertyRelative("parryable"),new GUIContent("此攻击可被弹反"));
                if(window.FindPropertyRelative("blockable").boolValue)
                    DrawFields(window.FindPropertyRelative("attack"),"guardDamage","forceGuardBreak");
            });
        }

        static void InspectorSection(string title,Action draw)
        {
            EditorGUILayout.Space(5);
            using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(title,EditorStyles.boldLabel);
                using(new CombatInspectorIndentScope())draw();
            }
        }

        void DrawSelectedDefenseWindow(SerializedProperty window)
        {
            var kind=(CombatWindowKind)window.FindPropertyRelative("kind").intValue;
            var defense=window.FindPropertyRelative("defense");
            if(kind==CombatWindowKind.Block)
                InspectorSection("格挡能力",()=>
                {
                    DrawFields(defense,"angle","maximumStrength","blockedDamageMultiplier","resourceMultiplier");
                    EditorGUILayout.LabelField(new GUIContent("资源不足时触发破防。","格挡资源消耗 = 攻击的格挡冲击 × 资源消耗倍率。资源不足或攻击强制破防时进入破防响应。"),EditorStyles.wordWrappedMiniLabel);
                });
            else if(kind==CombatWindowKind.Parry)
                InspectorSection("弹反能力",()=>
                {
                    DrawFields(defense,"angle","maximumStrength","parryAttackerStun");
                    EditorGUILayout.LabelField(new GUIContent("攻击须允许弹反，方向与强度须满足本窗口。","双方响应动作在“角色受击响应”中配置。弹反只在本窗口内生效。"),EditorStyles.wordWrappedMiniLabel);
                });
            else if(kind==CombatWindowKind.PerfectDodge)
                InspectorSection("完美闪避判定",()=>
                {
                    DrawFields(defense,"perfectDodgeThreatRadius");
                    EditorGUILayout.LabelField(new GUIContent("配合无敌 Buff 使用，受到攻击威胁时判定。","需要同时持有无敌状态，并有实际攻击进入命中范围或扩展威胁范围。无敌由 Buff 轨道配置。"),EditorStyles.wordWrappedMiniLabel);
                });
            else if(kind==CombatWindowKind.SuperArmor)
                InspectorSection("霸体能力",()=>
                {
                    var strength=defense.FindPropertyRelative("maximumStrength");
                    strength.enumValueIndex=EditorGUILayout.Popup(new GUIContent("可承受攻击强度","超过所选强度的普通命中会立即破霸。"),
                        strength.enumValueIndex,new[]{"仅轻击","轻击、重击","轻击、重击、击飞"});
                    DrawFields(defense,"armorMode");
                    var mode=(CombatArmorMode)defense.FindPropertyRelative("armorMode").intValue;
                    if(mode==CombatArmorMode.HitCount)
                    {
                        DrawFields(defense,"armorHitLimit");
                        int limit=defense.FindPropertyRelative("armorHitLimit").intValue;
                        if(limit<1)EditorGUILayout.HelpBox("破霸所需命中次数至少为 1。",MessageType.Warning);
                        else EditorGUILayout.LabelField("第 "+limit+" 次普通命中时破霸。多段攻击按实际命中次数计算。",EditorStyles.wordWrappedMiniLabel);
                    }
                    else if(mode==CombatArmorMode.Poise)
                    {
                        DrawFields(defense,"armorPoise");
                        float poise=defense.FindPropertyRelative("armorPoise").floatValue;
                        if(!CombatValidation.Finite(poise)||poise<=0)EditorGUILayout.HelpBox("窗口独立韧性必须大于 0。",MessageType.Warning);
                        else EditorGUILayout.LabelField("按攻击方命中窗口的“韧性削减”扣除，降至零时破霸。削减为 0 时不消耗。窗口韧性独立计算，期间不恢复。",EditorStyles.wordWrappedMiniLabel);
                    }
                    DrawFields(defense,"armorBreakActionId");
                    EditorGUILayout.HelpBox("超过强度上限会立即破霸。默认按角色受击响应切换动作，无匹配规则时直接打断。\n每次进入窗口重置保护。霸体期间照常扣血。“无视霸体与韧性保护”可直接穿透。",MessageType.Info);
                });
        }

        void DrawHitFeedback(SerializedProperty window,SerializedObject owner)
        {
            InspectorSection("命中特效方向",()=>
            {
                var mode=window.FindPropertyRelative("impactDirection");
                ChineseInspector.Draw(mode);
                switch((CombatImpactDirection)mode.enumValueIndex)
                {
                    case CombatImpactDirection.Custom:
                        EditorGUILayout.Slider(window.FindPropertyRelative("impactAngle"),-90,90,
                            new GUIContent("画面角度（°）","0° 为横向，90° 为竖向。正角度向右上倾斜，负角度向右下倾斜。"));
                        break;
                    case CombatImpactDirection.Automatic:
                        bool fixedRoot=window.FindPropertyRelative("detection").FindPropertyRelative("attachment").enumValueIndex==(int)CombatEffectAttachment.ActorRoot;
                        EditorGUILayout.LabelField(fixedRoot
                            ?"角色根节点没有相对位移，自动模式会保留预制体原方向。可直接指定横向或竖向。"
                            :"按命中框相对角色的运动判断横、竖或斜向。挂点静止时保留预制体原方向。",
                            EditorStyles.wordWrappedMiniLabel);
                        break;
                }
            });
            InspectorSection("基础打击反馈",()=>
            {
                DrawFields(window,"feedback");
                using(new EditorGUILayout.HorizontalScope())
                {
                    if(GUILayout.Button(window.FindPropertyRelative("feedback").objectReferenceValue?"创建独立副本":"创建反馈"))
                    {owner.ApplyModifiedProperties();CreateFeedbackAsset(window.FindPropertyRelative("feedback").objectReferenceValue!=null);owner.Update();}
                    if(window.FindPropertyRelative("feedback").objectReferenceValue&&GUILayout.Button("编辑参数"))
                    {feedbackEditorOutcome=-1;feedbackExpanded=true;}
                }
            });
            var overrides=window.FindPropertyRelative("outcomeFeedbacks");
            InspectorSection("结果反馈覆盖（"+overrides.arraySize+"）",()=>
            {
                for(int i=0;i<overrides.arraySize;i++)
                {
                    var item=overrides.GetArrayElementAtIndex(i);
                    int outcome=item.FindPropertyRelative("outcome").enumValueIndex;
                    using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            item.isExpanded=EditorGUILayout.Foldout(item.isExpanded,OutcomeName(outcome),true);
                            if(GUILayout.Button("移除",GUILayout.Width(43))){overrides.DeleteArrayElementAtIndex(i);break;}
                        }
                        if(!item.isExpanded)
                        {
                            var current=item.FindPropertyRelative("feedback").objectReferenceValue as HitFeedbackProfile;
                            EditorGUILayout.LabelField(current?current.displayName:"关闭此结果的反馈",EditorStyles.wordWrappedMiniLabel);
                            continue;
                        }
                        using(new CombatInspectorIndentScope())
                        {
                            EditorGUILayout.PropertyField(item.FindPropertyRelative("feedback"),new GUIContent("反馈资产","留空表示此结果静默；移除覆盖后沿用默认反馈规则"));
                            using(new EditorGUILayout.HorizontalScope())
                            {
                                var profile=item.FindPropertyRelative("feedback").objectReferenceValue;
                                if(GUILayout.Button(profile?"创建独立副本":"创建反馈"))
                                {owner.ApplyModifiedProperties();CreateHitFeedbackAsset(profile!=null,(HitOutcome)outcome);owner.Update();}
                                if(profile&&GUILayout.Button("编辑参数")){feedbackEditorOutcome=outcome;feedbackExpanded=true;}
                            }
                        }
                    }
                }
                if(GUILayout.Button("添加结果反馈 ▾")){owner.ApplyModifiedProperties();ShowOutcomeFeedbackMenu();owner.Update();}
                EditorGUILayout.LabelField(new GUIContent("未覆盖的结果沿用默认反馈规则。","普通命中、格挡、弹反与破防默认沿用基础反馈；闪避与完美闪避默认静默。覆盖留空可单独关闭某种结果的反馈。移除覆盖后恢复默认规则。"),EditorStyles.wordWrappedMiniLabel);
            });
            var selectedProfile=feedbackEditorOutcome<0?window.FindPropertyRelative("feedback").objectReferenceValue as HitFeedbackProfile:null;
            if(feedbackEditorOutcome>=0)
                for(int i=0;i<overrides.arraySize;i++)
                {
                    var item=overrides.GetArrayElementAtIndex(i);
                    if(item.FindPropertyRelative("outcome").enumValueIndex==feedbackEditorOutcome)
                        selectedProfile=item.FindPropertyRelative("feedback").objectReferenceValue as HitFeedbackProfile;
                }
            if(selectedProfile)DrawFeedbackParameters(selectedProfile);
        }

        void DrawFeedbackParameters(HitFeedbackProfile profile)
        {
            using(new EditorGUILayout.HorizontalScope())
            {
                using(new EditorGUI.DisabledScope(preview==null))
                    if(GUILayout.Button("预览打击表现"))
                    {preview.AuditionFeedback(profile,feedbackEditorOutcome<0||CombatHitResolver.IsConfirmedHit((HitOutcome)feedbackEditorOutcome));Repaint();}
                if(GUILayout.Button("停止试听"))preview?.StopFeedbackAudition();
            }
            EditorGUILayout.LabelField("试听音效、受击特效与镜头震动；卡肉和双方响应请播放试打查看。",EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.Space(5);feedbackExpanded=EditorGUILayout.Foldout(feedbackExpanded,"反馈参数 · "+profile.displayName,true);
            if(!feedbackExpanded)return;
            using(new CombatInspectorIndentScope())
            {
                EditorGUILayout.LabelField(new GUIContent("正在编辑共享资产；仅改本窗口请先创建独立副本。","以下参数写入反馈资产，所有引用它的窗口都会使用修改后的值。"),EditorStyles.wordWrappedMiniLabel);
                var feedback=new SerializedObject(profile);feedback.Update();
                DrawFields(feedback,"displayName","attackerHitstop","victimHitstop","sound");
                if(feedback.FindProperty("sound").objectReferenceValue)DrawFields(feedback,"volume");
                EditorGUILayout.Space(5);EditorGUILayout.LabelField("镜头震动",EditorStyles.miniBoldLabel);
                DrawFields(feedback,"shakeDuration");
                if(feedback.FindProperty("shakeDuration").floatValue>0)DrawFields(feedback,"shakeAmplitude","shakeFrequency","shakeEnvelope");
                EditorGUILayout.Space(5);EditorGUILayout.LabelField("受击与血效",EditorStyles.miniBoldLabel);
                DrawFields(feedback,"impactPrefab","bloodPrefab");
                if(feedback.FindProperty("impactPrefab").objectReferenceValue||feedback.FindProperty("bloodPrefab").objectReferenceValue)
                {
                    DrawFields(feedback,"impactAttachment");
                    var mode=(CombatImpactAttachment)feedback.FindProperty("impactAttachment").intValue;
                    if(mode==CombatImpactAttachment.NearestBone)
                        EditorGUILayout.LabelField("吸附到离接触点最近的身体骨骼。没有可用骨骼时跟随角色。",EditorStyles.wordWrappedMiniLabel);
                    if(mode!=CombatImpactAttachment.World)
                        EditorGUILayout.LabelField("需要跟随的粒子使用本地模拟空间。已发射的世界空间粒子会独立飞散。",EditorStyles.wordWrappedMiniLabel);
                    DrawFields(feedback,"impactOffset","alignToNormal","effectLifetime");
                }
                if(feedback.ApplyModifiedProperties()){ChineseInspector.NotifyReferenceChanged(profile);Validate();Seek(Mathf.Min(scrub.value,Selected.duration));}
            }
        }

        void ShowOutcomeFeedbackMenu()
        {
            var owner=set;string actionId=Selected?.id,windowId=timeline?.SelectionId;
            var menu=new GenericMenu();var existing=timeline?.SelectedWindow?.outcomeFeedbacks;
            foreach(HitOutcome outcome in Enum.GetValues(typeof(HitOutcome)))
            {
                var captured=outcome;var label=new GUIContent(OutcomeName((int)outcome));
                if(existing?.Any(item=>item!=null&&item.outcome==outcome)==true)menu.AddDisabledItem(label);
                else menu.AddItem(label,false,()=>
                {
                    if(!TryResolveHitWindow(owner,actionId,windowId,out var window))return;
                    Undo.RecordObject(owner,"添加结果反馈覆盖");window.outcomeFeedbacks??=new List<CombatOutcomeFeedback>();
                    if(window.outcomeFeedbacks.Any(item=>item!=null&&item.outcome==captured))return;
                    window.outcomeFeedbacks.Add(new CombatOutcomeFeedback{outcome=captured});EditorUtility.SetDirty(owner);
                    var serialized=new SerializedObject(owner);
                    int actionIndex=owner.actions.FindIndex(item=>item!=null&&item.id==actionId);
                    int windowIndex=owner.actions[actionIndex].windows.IndexOf(window);
                    serialized.FindProperty("actions").GetArrayElementAtIndex(actionIndex).FindPropertyRelative("windows")
                        .GetArrayElementAtIndex(windowIndex).FindPropertyRelative("outcomeFeedbacks")
                        .GetArrayElementAtIndex(window.outcomeFeedbacks.Count-1).isExpanded=true;
                    feedbackEditorOutcome=(int)captured;Validate();detail?.MarkDirtyRepaint();UpdateHitInspectorTabs();
                });
            }
            menu.ShowAsContext();
        }

        bool TryResolveHitWindow(CombatActionSet owner,string actionId,string windowId,out CombatWindow window)
        {
            window=null;if(!owner||set!=owner)return false;
            window=owner.actions?.Find(item=>item!=null&&item.id==actionId)?.windows?.Find(item=>item!=null&&item.id==windowId&&item.kind==CombatWindowKind.Hit);
            return window!=null;
        }

        static string OutcomeName(int outcome)=>outcome>=0&&outcome<6?new[]{"普通命中","被格挡","被弹反","被闪避","被完美闪避","破防"}[outcome]:"未知结果";

        void ShowReactionProfile()
        {ClearEnemyDetailContext();targetSelectionViewing=false;reactionProfileViewing=true;inspectorScroll=Vector2.zero;feedbackExpanded=false;UpdateDetails();}

        void DrawReactionProfileDetails()
        {
            if(!set){EditorGUILayout.HelpBox("先选择一个动作集，再配置角色受击响应。",MessageType.Info);return;}
            inspectorScroll=EditorGUILayout.BeginScrollView(inspectorScroll);
            float previous=EditorGUIUtility.labelWidth;EditorGUIUtility.labelWidth=125;
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(180,detail.resolvedStyle.width-22)));
            var owner=new SerializedObject(set);owner.Update();
            EditorGUILayout.PropertyField(owner.FindProperty("reactionProfile"),new GUIContent("响应配置资产"));
            if(owner.ApplyModifiedProperties()){Validate();RebuildPreview();}
            using(new EditorGUILayout.HorizontalScope())
            {
                if(GUILayout.Button(set.reactionProfile?"创建独立副本":"创建响应配置"))CreateReactionProfile(set.reactionProfile!=null);
                if(set.reactionProfile&&GUILayout.Button("定位资产",GUILayout.Width(65))){Selection.activeObject=set.reactionProfile;EditorGUIUtility.PingObject(set.reactionProfile);}
            }
            if(set.reactionProfile)
            {
                var profile=new SerializedObject(set.reactionProfile);profile.Update();
                CombatReactionProfileGUI.Draw(profile,set);
                if(profile.ApplyModifiedProperties()){ChineseInspector.NotifyReferenceChanged(set.reactionProfile);Validate();RebuildPreview();}
            }
            else EditorGUILayout.LabelField("配置资产按命中结果、对方方向和攻击强度选择响应动作。未绑定时，普通受击只结算伤害和命中反馈。",EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndVertical();EditorGUIUtility.labelWidth=previous;EditorGUILayout.EndScrollView();
        }

        void CreateReactionProfile(bool copy)
        {
            if(!set)return;
            var owner=set;var source=owner.reactionProfile;
            string proposed=copy&&source?source.displayName+" 副本":owner.displayName+" 受击响应";
            string folder=Path.GetDirectoryName(AssetDatabase.GetAssetPath(owner))?.Replace('\\','/');
            string path=EditorUtility.SaveFilePanelInProject("保存受击响应配置",proposed,"asset","选择响应配置的保存位置",string.IsNullOrEmpty(folder)?"Assets":folder);
            if(string.IsNullOrEmpty(path)||!owner||set!=owner)return;
            var profile=copy&&source?Instantiate(source):CreateInstance<CombatReactionProfile>();profile.displayName=proposed;
            AssetDatabase.CreateAsset(profile,path);Undo.RegisterCreatedObjectUndo(profile,"创建受击响应配置");
            Undo.RecordObject(owner,"设置角色受击响应");owner.reactionProfile=profile;EditorUtility.SetDirty(owner);Validate();detail?.MarkDirtyRepaint();
        }
    }
}
