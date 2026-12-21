using System.Collections.Generic;
using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public static class ChineseInspector
    {
        static int hierarchyDepth;
        internal static IDisposable BeginHierarchy() => new HierarchyContext();
        static CombatActionRunner moduleContextRunner;
        const string KeepModuleTooltip = "不切换：执行动作跳转时，沿用角色执行器当前激活的战斗模组。选项中显示当前试打模组的名称；尚未试打时显示启动默认模组。实际以跳转发生时的角色模组为准；它与左侧“动作分类”无关，也不由正在编辑的动作决定。";
        internal static IDisposable BeginModuleContext(CombatActionRunner runner) => new ModuleContext(runner);
        sealed class ModuleContext : IDisposable
        {
            readonly CombatActionRunner previous;
            public ModuleContext(CombatActionRunner runner) { previous = moduleContextRunner; moduleContextRunner = runner; }
            public void Dispose() { moduleContextRunner = previous; }
        }
        sealed class HierarchyContext : IDisposable
        {
            public HierarchyContext() { hierarchyDepth++; }
            public void Dispose() { hierarchyDepth--; }
        }
        static readonly Dictionary<string, string> names = new Dictionary<string, string>
        {
            ["schemaVersion"]="数据版本", ["displayName"]="中文名称", ["aliases"]="英文标识／搜索别名", ["authoringFps"]="制作帧率",
            ["comboGroups"]="连招记忆组", ["comboGroupId"]="所属连招组", ["comboStage"]="连招段数", ["comboRecordMode"]="记忆记录方式",
            ["comboRecordTime"]="记录时间点（动画秒）", ["comboMemoryPolicy"]="中断其他连招时的记忆",
            ["comboResumeStart"]="恢复窗口开始（动画秒）", ["comboResumeEnd"]="恢复窗口结束（动画秒）", ["memorySeconds"]="记忆保留（秒）",
            ["resetOnModuleChange"]="切换模组清空记忆", ["resumeInput"]="恢复输入", ["sustain"]="持续动作", ["enabled"]="启用持续维持",
            ["inputKey"]="维持输入", ["mode"]="维持方式", ["playback"]="维持动画", ["initialSeconds"]="首次续时（秒）",
            ["extensionSeconds"]="每次连点续时（秒）", ["maximumSeconds"]="最大维持（秒）", ["resourcePerSecond"]="每秒资源消耗",
            ["releaseActionId"]="松键／续时结束动作", ["exhaustedActionId"]="资源耗尽动作", ["maximumActionId"]="达到时限动作",
            ["exitBlendSeconds"]="退出混合（秒）", ["chargeLevels"]="蓄力释放等级", ["minimumSeconds"]="最低维持（秒）", ["actionId"]="释放动作",
            ["entryActionId"]="入口动作标识", ["reactionProfile"]="角色受击响应", ["actions"]="动作列表", ["id"]="稳定标识",
            ["idleTransitions"]="公共输入入口（待机／打断复用）",
            ["locomotionProfile"]="移动衔接",
            ["cameraProfile"]="摄像机镜头", ["movementReference"]="移动参考镜头",
            ["interruptWindows"]="打断窗口", ["allowMovement"]="允许普通移动打断（WASD／摇杆）",
            ["module"]="动作分类", ["clip"]="动画片段", ["mask"]="身体遮罩", ["clipStart"]="片段起点（动画秒）", ["duration"]="动作时长（动画秒）",
            ["playbackSpeed"]="动画播放倍率", ["displacement"]="局部总位移（米）", ["turnDegrees"]="总转向（度）",
            ["movementCurve"]="位移／转向进度", ["windows"]="时间窗口", ["transitions"]="动作派生", ["kind"]="窗口类型",
            ["start"]="开始（秒）", ["end"]="结束（秒）", ["center"]="局部命中中心", ["radius"]="命中半径（米）", ["damage"]="伤害",
            ["blockable"]="允许格挡", ["parryable"]="允许弹反", ["feedback"]="打击反馈", ["targetId"]="目标动作标识",
            ["priority"]="优先级（大者优先）", ["bufferSeconds"]="输入缓存（秒）", ["sequenceGap"]="序列最大间隔（秒）",
            ["minimumHold"]="长按阈值（秒）", ["blendSeconds"]="姿态混合（秒）", ["targetStart"]="目标动作起点（秒）",
            ["blendCurve"]="目标姿态权重曲线", ["syncMode"]="起播同步方式", ["syncMarker"]="同步标记名称／别名",
            ["syncMarkers"]="动作同步标记", ["time"]="动作时间（秒）", ["motionSource"]="位移来源", ["rootMotion"]="动画根运动采样",
            ["sampleRate"]="采样帧率", ["samples"]="根运动采样点", ["position"]="局部位置（米）", ["yaw"]="水平转向（度）",
            ["requiresHit"]="需要命中确认", ["sequence"]="输入序列", ["key"]="输入标识", ["gesture"]="输入方式",
            ["attackerHitstop"]="攻击方卡肉（秒）", ["victimHitstop"]="受击方卡肉（秒）", ["shakeDuration"]="镜头震动时长（秒）",
            ["shakeAmplitude"]="镜头震动幅度（米）", ["shakeFrequency"]="镜头震动频率（赫兹）", ["shakeEnvelope"]="镜头震动衰减",
            ["impactPrefab"]="受击特效预制体", ["bloodPrefab"]="飙血预制体", ["impactOffset"]="接触点局部偏移",
            ["impactAttachment"]="特效挂载方式",
            ["alignToNormal"]="沿接触法线生成", ["effectLifetime"]="特效寿命（秒）", ["sound"]="命中音效", ["volume"]="音量",
            ["hitSoundOverride"]="普通命中音效覆盖",
            ["actionSet"]="动作集", ["animator"]="动画组件", ["playerInput"]="读取玩家输入", ["health"]="生命值",
            ["resource"]="动作资源", ["initialHealth"]="初始生命值", ["hitLayers"]="命中检测层", ["feedbackCamera"]="反馈镜头",
            ["player"]="攻击方角色", ["target"]="受击方角色"
            , ["inputProfile"]="输入配置", ["initialModuleId"]="初始模组", ["modules"]="装配模组", ["targetModuleId"]="切换到模组",
            ["defaultBufferSeconds"]="默认入口缓存（秒）",
            ["conditions"]="派生条件", ["direction"]="输入方向", ["modifiers"]="组合键（输入标识）",
            ["tapLimit"]="短按时限（秒）", ["holdThreshold"]="全局长按阈值（秒）", ["historySeconds"]="历史保留（秒）",
            ["bindings"]="按键映射", ["controlPath"]="设备控件路径", ["useKeyboard"]="使用方向按键", ["useVector"]="使用二维摇杆",
            ["vectorPath"]="摇杆路径", ["forwardPath"]="向前按键路径", ["backwardPath"]="向后按键路径", ["leftPath"]="向左按键路径", ["rightPath"]="向右按键路径",
            ["deadzone"]="方向死区", ["actionIds"]="成员动作", ["exitActionId"]="允许切换的退出动作", ["entryTransitions"]="模组输入入口（待机／打断复用）",
            ["defaultMemoryPolicy"]="普通中断后的记忆", ["defaultAllowResume"]="普通动作允许攻击恢复",
            ["sharedTransitions"]="组内共享动作跳转", ["inheritSharedTransitions"]="继承组内共享跳转", ["disabledSharedTransitionIds"]="本动作禁用的共享跳转",
            ["comboResumePolicy"]="攻击恢复方式",
            ["entryConditions"]="进入模组条件", ["exitConditions"]="退出模组条件", ["subject"]="条件对象", ["comparison"]="比较方式", ["value"]="比较值", ["expected"]="期望成立",
            ["abilityLibrary"]="技能与 Buff 库", ["attributes"]="属性定义", ["effects"]="Buff 定义", ["abilities"]="技能定义",
            ["defaultValue"]="初始数值", ["minimum"]="数值下限", ["maximum"]="数值上限", ["attributeId"]="属性",
            ["effectId"]="Buff", ["durationMode"]="持续方式", ["maxStacks"]="层数上限", ["stackCount"]="施加层数", ["stackPolicy"]="重复施加方式",
            ["period"]="周期间隔（秒）", ["periodicModifiers"]="周期属性变化",
            ["operation"]="运算方式", ["magnitude"]="变化值／倍率", ["grantedTags"]="持有期间标签", ["removalConditions"]="提前移除条件",
            ["cooldown"]="冷却时间（秒）", ["costs"]="启动消耗", ["amount"]="消耗值",
            ["durationOverride"]="覆盖持续时间（秒）", ["buffCues"]="时间轴 Buff",
            ["requiredAbilityId"]="限定技能链",
            ["damageRules"]="本命中窗口条件强化", ["multiplier"]="伤害倍率", ["skill"]="动作启动配置", ["abilityId"]="绑定技能身份",
            ["effectRules"]="命中结果与效果规则", ["trigger"]="触发结果", ["frequency"]="触发次数", ["applications"]="Buff 操作",
            ["stateRules"]="状态规则", ["attributeChanges"]="直接属性变化", ["opportunities"]="动作机会", ["choices"]="可执行动作",
            ["fireOnInitialMatch"]="初始已满足时也执行", ["teamDefinition"]="队伍配置", ["memberId"]="执行角色", ["members"]="队伍成员",
            ["initialMemberId"]="初始受控成员", ["allowRoleSwitch"]="允许换人", ["switchCooldown"]="换人间隔（秒）",
            ["inheritTarget"]="继承当前目标", ["inheritPose"]="继承位置与朝向", ["inputGesture"]="选择输入方式",
            ["executions"]="总可执行次数", ["eachChoiceOnce"]="每个候选仅执行一次", ["requireLivingTarget"]="要求目标仍存活",
            ["forceReleaseControl"]="允许机会打断当前动作", ["actor"]="场景角色", ["definition"]="队伍配置",
            ["recipient"]="机会归属", ["recipientActionSet"]="来源动作集",
            ["attack"]="攻击参数", ["defense"]="防御参数", ["strength"]="攻击强度", ["poiseDamage"]="韧性削减",
            ["guardDamage"]="格挡资源冲击", ["forceGuardBreak"]="命中格挡时强制破防", ["bypassSuperArmor"]="无视霸体与韧性保护", ["skipHitReaction"]="跳过普通受击动作",
            ["knockbackDistance"]="击退距离（米）", ["knockbackDuration"]="击退时间（秒）", ["angle"]="防御覆盖角度（度）", ["blockedDamageMultiplier"]="格挡后承受伤害比例",
            ["resourceMultiplier"]="格挡资源消耗倍率", ["maximumStrength"]="最高攻击强度", ["minimumStrength"]="最低攻击强度",
            ["armorMode"]="霸体类型", ["armorHitLimit"]="破霸所需命中次数", ["armorPoise"]="窗口独立韧性", ["armorBreakActionId"]="破霸响应",
            ["parryAttackerStun"]="弹反后攻击方硬直（秒）", ["parrySuccessEffectId"]="弹反成功 Buff", ["perfectDodgeThreatRadius"]="完美闪避额外威胁范围（米）",
            ["impactDirection"]="方向模式", ["impactAngle"]="画面角度（°）",
            ["outcomeFeedbacks"]="按命中结果覆盖反馈", ["outcome"]="命中结果", ["role"]="响应角色",
            ["audioCues"]="时间轴音效", ["effectCues"]="时间轴特效", ["name"]="配置名称", ["prefab"]="特效预制体",
            ["cameraShots"]="演出镜头", ["useGameplayCamera"]="实际镜头位置", ["startTime"]="开始（秒）", ["endTime"]="结束（秒）",
            ["blendIn"]="切入时长（秒）", ["blendOut"]="回切时长（秒）", ["fieldOfView"]="视野角（度）",
            ["offset"]="镜头位置（米）", ["lookAtOffset"]="注视点（米）",
            ["repeatOnLoop"]="维持段每圈重播", ["attachment"]="特效挂点类型", ["bone"]="人形骨骼", ["transformPath"]="模型节点路径",
            ["positionOffset"]="挂点局部位置（米）", ["rotationOffset"]="挂点局部朝向（度）", ["follow"]="持续跟随挂点",
            ["initialPoise"]="基础韧性", ["poiseRecoveryDelay"]="破韧恢复时间（秒）", ["superArmorTag"]="霸体标签",
            ["poiseBreakActionId"]="破韧动作",
            ["rules"]="受击响应规则", ["targetSelection"]="自动选敌设置", ["trackingWindows"]="攻击追踪窗口", ["detection"]="命中范围检测",
            ["distance"]="选敌距离（米）", ["height"]="高度（米）", ["size"]="盒体尺寸（米）", ["shape"]="检测形状",
            ["preferCurrent"]="优先保留有效目标", ["requireLineOfSight"]="过滤被遮挡目标", ["obstacleLayers"]="遮挡检测层",
            ["rotate"]="转向目标", ["approach"]="靠近目标", ["maxTurnDegrees"]="最大转向幅度（度）", ["turnSpeed"]="转向速度（度／秒）",
            ["stopDistance"]="停止接近距离（米）", ["maxCorrectionDistance"]="最大追加位移（米）", ["correctionSpeed"]="接近速度（米／秒）",
            ["sweep"]="启用前后位置扫掠", ["maxSweepDistance"]="最大扫掠距离（米）", ["repeatInterval"]="重复命中间隔（秒）"
        };
        public static event Action<UnityEngine.Object> ReferenceChanged;
        internal static void NotifyReferenceChanged(UnityEngine.Object target) => ReferenceChanged?.Invoke(target);
        public static string Label(string name) => names.TryGetValue(name, out var label) ? label : name.StartsWith("data[") ? "配置项" : name;
        static string PropertyLabel(SerializedProperty property)
        {
            string path = "." + property.propertyPath;
            if (property.name == "priority" && path.Contains(".targetSelection.")) return "目标优先依据";
            if (property.name == "attachment" && path.Contains(".detection.")) return "命中挂点类型";
            return Label(property.name);
        }
        public static void Draw(SerializedProperty property, CombatActionSet set = null)
        {
            if(property==null)return;
            string name = property.name;
            if (name == "enabled")
            {
                string label = property.propertyPath.Contains("targetSelection") ? "启用自动选敌" : property.propertyPath.Contains("tracking") ? "启用攻击追踪" : null;
                if (label != null) { EditorGUILayout.PropertyField(property, new GUIContent(label)); return; }
            }
            if (property.propertyPath.Contains("targetSelection") && (name == "angle" || name == "height"))
            { EditorGUILayout.PropertyField(property, new GUIContent(name == "angle" ? "选敌总角度（度）" : "最大高度差（米）")); return; }
            if (property.propertyPath.Contains("detection") && name == "height")
            { EditorGUILayout.PropertyField(property, new GUIContent("胶囊总高度（米）")); return; }
            if(name=="clip"&&property.propertyPath.Contains(".audioCues."))
            {EditorGUILayout.PropertyField(property,new GUIContent("音效资源"));return;}
            if(name=="rootMotion")
            {
                EditorGUILayout.HelpBox("根运动由战斗工作台“位移制作”中的烘焙按钮生成；修改动画或裁剪范围后请重新烘焙。",MessageType.None);return;
            }
            if(name=="sharedTransitions"){DrawSharedTransitions(property,set);return;}
            if(name=="preInput")
            {
                if(property.propertyPath.Contains(".transitions.") || property.propertyPath.Contains(".sharedTransitions."))
                {
                    string parent=property.propertyPath.Substring(0,property.propertyPath.Length-".preInput".Length);
                    CombatPreInputGUI.Draw(property.serializedObject.FindProperty(parent),property.propertyPath.Contains(".sharedTransitions."));
                }
                return;
            }
            if(name=="actionIds"&&property.propertyPath.Contains(".interruptWindows.")) return;
            if(property.propertyType==SerializedPropertyType.Generic&&property.FindPropertyRelative("allowMovement")!=null)
            {CombatInterruptGUI.DrawWindow(property,set,true);return;}
            if(name=="conditions"||name=="entryConditions"||name=="exitConditions") {DrawConditions(property,set);return;}
            if(name=="defaultAllowResume"||name=="resetOnModuleChange"||name=="inheritSharedTransitions")
            {
                property.boolValue=EditorGUILayout.ToggleLeft(new GUIContent(Label(name),Label(name)),property.boolValue);return;
            }
            if(name=="initialModuleId"||name=="targetModuleId")
            {
                if(set)
                {
                    bool keepModule=name=="targetModuleId";
                    var labels=new List<string>{keepModule?KeepModuleLabel(set):"未指定"};var ids=new List<string>{""};
                    var search=new List<string>{keepModule?"none keep current module 不切换 角色 当前 战斗模组":"none"};
                    foreach(var module in set.modules??new List<CombatModule>())if(module){labels.Add(module.displayName);ids.Add(module.id);search.Add(module.displayName+" "+module.aliases+" "+module.id);}
                    DrawReferencePopup(property,Label(name),labels,ids,search,keepModule?KeepModuleTooltip:null);
                    return;
                }
            }
            if (name == "id" || name == "schemaVersion") { using (new EditorGUI.DisabledScope(true)) EditorGUILayout.PropertyField(property, new GUIContent(Label(name),Label(name))); return; }
            if ((name == "targetId" || name == "entryActionId" || name=="exitActionId" ||
                name=="releaseActionId" || name=="exhaustedActionId" || name=="maximumActionId" || name=="actionId" || name=="armorBreakActionId") && set)
            {
                bool sustainExit=name=="releaseActionId"||name=="exhaustedActionId"||name=="maximumActionId";
                var labels = new List<string> { sustainExit?"播放当前动作的退出段":name=="armorBreakActionId"?"正常受击（按角色响应）":"未指定" }; var ids = new List<string> { "" };var search=new List<string>{"none"};
                foreach (var action in CollectActionReferenceChoices(property,set)) if(!ids.Contains(action.id))
                { labels.Add(action.displayName + "（" + action.module + "）"); ids.Add(action.id);search.Add(action.displayName+" "+action.aliases+" "+action.module+" "+action.id); }
                DrawIdPopup(property,labels,ids,search); return;
            }
            if (name=="comboGroupId" && set)
            {
                var labels=new List<string>{"不属于连招组"};var ids=new List<string>{""};var search=new List<string>{"none"};
                var actions=CombatConfigurationValidation.CollectActions(set,new List<string>());
                foreach(var group in CombatComboValidation.CollectGroups(set,actions,new List<string>())) if(group!=null&&!ids.Contains(group.id))
                { labels.Add(group.displayName);ids.Add(group.id);search.Add(group.displayName+" "+group.aliases+" "+group.id); }
                DrawIdPopup(property,labels,ids,search);return;
            }
            if((name=="key"||name=="inputKey")&&set&&set.inputProfile)
            {
                var labels=new List<string>();var ids=new List<string>();var search=new List<string>();
                foreach(var binding in set.inputProfile.bindings??new List<CombatInputBinding>())if(binding!=null&&!ids.Contains(binding.key)){labels.Add(binding.displayName+"（"+binding.key+"）");ids.Add(binding.key);search.Add(binding.displayName+" "+binding.aliases+" "+binding.key+" "+binding.controlPath);}
                if(!ids.Contains(property.stringValue)){labels.Add("自定义："+property.stringValue);ids.Add(property.stringValue);search.Add(property.stringValue);}
                if(ids.Count>0){DrawIdPopup(property,labels,ids,search);return;}
            }
            if (property.propertyType == SerializedPropertyType.Enum)
            {
                if(name=="mode"&&property.enumNames.Contains("PointTimed") && property.enumNames.Contains("ConditionRange"))
                {
                    DrawBuffTriggerMode(property);return;
                }
                string[] labels = EnumLabels(property);
                string label=name=="kind"&&property.enumNames.Length>0&&property.enumNames[0]=="Always"?"条件类型":PropertyLabel(property);
                property.enumValueIndex = EditorGUILayout.Popup(new GUIContent(label,label), property.enumValueIndex, labels); return;
            }
            if (property.isArray && property.propertyType != SerializedPropertyType.String)
            {
                property.isExpanded = EditorGUILayout.Foldout(property.isExpanded, Label(name) + "（" + property.arraySize + "）", true);
                if (!property.isExpanded) return;
                using (new CombatInspectorIndentScope(hierarchyDepth > 0))
                {
                if(hierarchyDepth==0)EditorGUI.indentLevel++;
                for (int i = 0; i < property.arraySize; i++)
                {
                    var child = property.GetArrayElementAtIndex(i);
                    if(child.propertyType!=SerializedPropertyType.Generic)
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            EditorGUILayout.PropertyField(child,new GUIContent("第 "+(i+1)+" 项"));
                            if(GUILayout.Button("删除",GUILayout.Width(45))){int count=property.arraySize;property.DeleteArrayElementAtIndex(i);if(property.arraySize==count)property.DeleteArrayElementAtIndex(i);break;}
                        }
                        continue;
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        var display = child.FindPropertyRelative("displayName");
                        child.isExpanded = EditorGUILayout.Foldout(child.isExpanded, display != null ? display.stringValue : "第 " + (i+1) + " 项", true);
                        if (GUILayout.Button("删除", GUILayout.Width(45))) { property.DeleteArrayElementAtIndex(i); break; }
                    }
                    if (child.isExpanded)
                        using(new CombatInspectorIndentScope(hierarchyDepth > 0))
                        {
                            if(name=="interruptWindows") CombatInterruptGUI.DrawWindow(child,set,true);
                            else if(name=="transitions" && property.propertyPath.EndsWith(".transitions",StringComparison.Ordinal))
                            {
                                string actionPath=property.propertyPath.Substring(0,property.propertyPath.LastIndexOf('.'));
                                var duration=property.serializedObject.FindProperty(actionPath+".duration");
                                if(duration!=null) DrawSharedTransition(child,set,duration.floatValue,showBuffer:true);
                                else DrawChildren(child,set);
                            }
                            else DrawChildren(child,set);
                        }
                }
                if (GUILayout.Button("添加" + Label(name)))
                {
                    int index = property.arraySize++; InitializeArrayItem(property,index);
                }
                if(hierarchyDepth==0)EditorGUI.indentLevel--;
                }
                return;
            }
            if (property.propertyType == SerializedPropertyType.Generic) { DrawChildren(property, set); return; }
            var fieldLabel = Label(name);
            EditorGUILayout.PropertyField(property, new GUIContent(fieldLabel, string.IsNullOrEmpty(property.tooltip) ? fieldLabel : property.tooltip), false);
        }

        internal static void DrawBuffTriggerMode(SerializedProperty mode)
        {
            var values = new[] { CombatBuffCueMode.PointTimed, CombatBuffCueMode.ConditionRange, CombatBuffCueMode.ActionStart };
            int selected = EditorGUILayout.Popup("触发方式", Array.IndexOf(values, (CombatBuffCueMode)mode.intValue),
                new[] { "时间点触发", "区间触发", "动作启动时触发" });
            if (selected >= 0 && selected < values.Length) mode.intValue = (int)values[selected];
        }
        public static List<CombatAction> CollectActionReferenceChoices(SerializedProperty property,CombatActionSet set)
        {
            if(!set)return new List<CombatAction>();
            string moduleId=null;
            if(property!=null&&property.name=="targetId")
            {
                int separator=property.propertyPath.LastIndexOf('.');
                if(separator>=0)
                {
                    var module=property.serializedObject.FindProperty(property.propertyPath.Substring(0,separator)+".targetModuleId");
                    if(module!=null&&module.propertyType==SerializedPropertyType.String)moduleId=module.stringValue;
                }
            }
            IEnumerable<CombatAction> choices;
            var ownerModule=property?.serializedObject.targetObject as CombatModule;
            bool ownMemberReference=ownerModule&&property!=null&&
                (property.propertyPath=="entryActionId"||property.propertyPath=="exitActionId"||
                property.name=="targetId"&&property.propertyPath.StartsWith("entryTransitions.Array.data[",StringComparison.Ordinal)&&
                (string.IsNullOrEmpty(moduleId)||moduleId==property.serializedObject.FindProperty("id")?.stringValue));
            if(ownMemberReference)
            {
                // Read the pending inspector values so member/source edits affect choices immediately.
                var serialized=property.serializedObject;var members=serialized.FindProperty("actionIds");
                if(members==null||!members.isArray||ownerModule.actionIds==null&&!serialized.hasModifiedProperties)return new List<CombatAction>();
                var source=serialized.FindProperty("actionSet")?.objectReferenceValue as CombatActionSet;
                source=source?source:set;
                var ids=new HashSet<string>(StringComparer.Ordinal);
                for(int i=0;i<members.arraySize;i++)ids.Add(members.GetArrayElementAtIndex(i).stringValue);
                choices=(source.actions??new List<CombatAction>()).Where(action=>action!=null&&
                    (members.arraySize==0||ids.Contains(action.id)));
            }
            else if(!string.IsNullOrEmpty(moduleId))
            {
                var module=set.modules?.Find(value=>value&&value.id==moduleId);
                if(!module||module.actionIds==null)return new List<CombatAction>();
                var source=module.actionSet?module.actionSet:set;
                choices=(source.actions??new List<CombatAction>()).Where(action=>action!=null&&
                    (module.actionIds.Count==0||module.actionIds.Contains(action.id)));
            }
            else choices=CombatConfigurationValidation.CollectActions(set,new List<string>());
            return choices.Where(action=>action!=null&&!string.IsNullOrWhiteSpace(action.id))
                .GroupBy(action=>action.id,StringComparer.Ordinal).Select(group=>group.First()).ToList();
        }
        static void DrawIdPopup(SerializedProperty property,List<string> labels,List<string> ids,List<string> search)
            => DrawReferencePopup(property,Label(property.name),labels,ids,search);
        static string KeepModuleLabel(CombatActionSet set)
        {
            bool trial=moduleContextRunner!=null;
            string id=trial?moduleContextRunner.ActiveModuleId:set.initialModuleId;
            return "不切换（"+(trial?"当前：":"启动默认：")+ModuleName(set,id)+"）";
        }
        static string ModuleName(CombatActionSet set,string id)
        {
            if(string.IsNullOrEmpty(id))return "基础动作集";
            var module=set.modules?.Find(item=>item&&item.id==id);
            if(!module)return "未找到模组（"+id+"）";
            return string.IsNullOrWhiteSpace(module.displayName)?module.name:module.displayName;
        }
        public static void DrawReferencePopup(SerializedProperty property,string label,List<string> labels,List<string> ids,List<string> search,string tooltip=null)
        {
            if(!ids.Contains(property.stringValue))
            {labels.Add("当前引用不在可选范围（保留原值）");ids.Add(property.stringValue);search.Add(property.stringValue);}
            int selected=Mathf.Max(0,ids.IndexOf(property.stringValue));
            var rect=EditorGUILayout.GetControlRect();
            var buttonRect=EditorGUI.PrefixLabel(rect,new GUIContent(label,tooltip??label));
            string searchTooltip="点击后可按中文名称、英文别名或标识搜索";
            if(!EditorGUI.DropdownButton(buttonRect,new GUIContent(labels[selected],string.IsNullOrEmpty(tooltip)?searchTooltip:labels[selected]+"\n"+tooltip+"\n"+searchTooltip),FocusType.Keyboard))return;
            var target=property.serializedObject.targetObject;string path=property.propertyPath;
            string ownerPath=ReferenceOwnerPath(property),ownerId=string.IsNullOrEmpty(ownerPath)?null:property.serializedObject.FindProperty(ownerPath)?.stringValue;
            if(property.serializedObject.ApplyModifiedProperties())ReferenceChanged?.Invoke(target);
            PopupWindow.Show(buttonRect,new ReferencePicker(labels,ids,search,selected,value=>TrySetReference(target,path,value,ownerPath,ownerId)));
        }
        static string ReferenceOwnerPath(SerializedProperty property)
        {
            string path=property.propertyPath;
            while(path.LastIndexOf('.')>0)
            {
                path=path.Substring(0,path.LastIndexOf('.'));
                var owner=property.serializedObject.FindProperty(path);
                if(owner==null||owner.propertyType!=SerializedPropertyType.Generic)continue;
                var id=owner.FindPropertyRelative("id");
                if(id!=null&&id.propertyType==SerializedPropertyType.String)return id.propertyPath;
            }
            return null;
        }
        public static bool TrySetReference(UnityEngine.Object target,string path,string value,string ownerPath=null,string ownerId=null)
        {
            if(!target)return false;
            var serialized=new SerializedObject(target);serialized.Update();
            if(!string.IsNullOrEmpty(ownerPath)&&serialized.FindProperty(ownerPath)?.stringValue!=ownerId)return false;
            var property=serialized.FindProperty(path);
            if(property==null||property.propertyType!=SerializedPropertyType.String||property.stringValue==value)return false;
            property.stringValue=value;
            if(property.name=="memberId"&&path.LastIndexOf('.')>0)
            {
                var container=serialized.FindProperty(path.Substring(0,path.LastIndexOf('.')));
                var action=container?.FindPropertyRelative("actionId");
                if(action!=null&&action.propertyType==SerializedPropertyType.String)action.stringValue="";
            }
            if(!serialized.ApplyModifiedProperties())return false;
            EditorUtility.SetDirty(target);ReferenceChanged?.Invoke(target);return true;
        }
        public static bool MatchesReferenceSearch(string text,string filter)
        {
            foreach(var term in (filter??"").Split(new[]{' ','\t','\n','\r'},StringSplitOptions.RemoveEmptyEntries))
                if((text??"").IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)return false;
            return true;
        }
        public static void DrawInputToken(SerializedProperty token,CombatActionSet set,bool allowAutomatic=true)
        {
            var gesture=token.FindPropertyRelative("gesture");int previous=gesture.enumValueIndex;
            if(allowAutomatic)Draw(gesture,set);
            else
            {
                var gestures=new[]{InputGesture.Press,InputGesture.Tap,InputGesture.Hold,InputGesture.Release};
                var labels=gestures.Select(value=>CombatText.GestureNames[(int)value]).ToList();
                int index=Array.IndexOf(gestures,(InputGesture)gesture.enumValueIndex);
                if(index<0){index=labels.Count;labels.Add("连招恢复需要按键输入，请重新选择");}
                EditorGUI.BeginChangeCheck();int choice=EditorGUILayout.Popup("输入方式",index,labels.ToArray());
                if(EditorGUI.EndChangeCheck()&&choice<gestures.Length)gesture.enumValueIndex=(int)gestures[choice];
            }
            if(previous!=gesture.enumValueIndex&&gesture.enumValueIndex==(int)InputGesture.Automatic)
                ResetAutomaticInputFilters(token);
            if(token.FindPropertyRelative("gesture").enumValueIndex==(int)InputGesture.Automatic)
            {
                EditorGUILayout.LabelField("到达跳转时间点时检查条件并尝试跳转。",EditorStyles.wordWrappedMiniLabel);
                if(token.FindPropertyRelative("direction").enumValueIndex!=(int)CombatInputDirection.Any||token.FindPropertyRelative("modifiers").arraySize>0)
                    if(GUILayout.Button("清除方向与组合键"))ResetAutomaticInputFilters(token);
                return;
            }
            foreach(string name in new[]{"key","direction","modifiers"})Draw(token.FindPropertyRelative(name),set);
        }
        public static void ResetAutomaticInputFilters(SerializedProperty token)
        {
            token.FindPropertyRelative("direction").enumValueIndex=(int)CombatInputDirection.Any;
            token.FindPropertyRelative("modifiers").ClearArray();
        }
        public static void DrawSharedTransitions(SerializedProperty rules, CombatActionSet set, string revealRuleId = null,
            Action<string, string> onField = null)
        {
            using var hierarchy=BeginHierarchy();
            if (!string.IsNullOrEmpty(revealRuleId)) rules.isExpanded = true;
            rules.isExpanded=EditorGUILayout.Foldout(rules.isExpanded,"组内共享动作跳转（"+rules.arraySize+"）",true);
            if(!rules.isExpanded)return;
            using(new CombatInspectorIndentScope())
            {
            EditorGUILayout.LabelField("共享连招／派生规则，修改影响仍继承且未禁用的动作；已转独立的跳转不受影响。共享跳转使用 0～1 的动作进度；允许移动、闪避、大招取消请在每个动作的独立打断窗口配置。",EditorStyles.wordWrappedMiniLabel);
            for(int i=0;i<rules.arraySize;i++)
            {
                var rule=rules.GetArrayElementAtIndex(i);
                string id = rule.FindPropertyRelative("id").stringValue;
                if (id == revealRuleId) rule.isExpanded = true;
                using(new EditorGUILayout.HorizontalScope())
                {
                    rule.isExpanded=EditorGUILayout.Foldout(rule.isExpanded,rule.FindPropertyRelative("displayName").stringValue,true);
                    onField?.Invoke(id, nameof(ActionTransition.id));
                    if(GUILayout.Button("删除",GUILayout.Width(45))){rules.DeleteArrayElementAtIndex(i);break;}
                }
                if(rule.isExpanded)
                    using(new CombatInspectorIndentScope())
                        DrawSharedTransition(rule, set, onField: onField == null ? null : field => onField(id, field));
            }
            if(GUILayout.Button("添加组内共享跳转")){int index=rules.arraySize++;InitializeArrayItem(rules,index);}
            }
        }
        public static bool DrawTransitionInput(SerializedProperty rule, CombatActionSet set, float timeLimit)
        {
            var sequence = rule.FindPropertyRelative("sequence");
            bool wasAutomatic = IsAutomaticSequence(sequence);
            for (int i = 0; i < sequence.arraySize; i++)
            {
                if (!wasAutomatic)
                {
                    using var row = new EditorGUILayout.HorizontalScope();
                    EditorGUILayout.LabelField("输入第 " + (i + 1) + " 步", EditorStyles.miniBoldLabel);
                    if (GUILayout.Button("移除", GUILayout.Width(45)))
                    { sequence.DeleteArrayElementAtIndex(i); break; }
                }

                var token = sequence.GetArrayElementAtIndex(i);
                var gesture = token.FindPropertyRelative("gesture");
                int previous = gesture.enumValueIndex;
                using (new CombatInspectorIndentScope(hierarchyDepth > 0)) DrawInputToken(token, set);
                if (previous != gesture.enumValueIndex && gesture.enumValueIndex == (int)InputGesture.Automatic)
                {
                    for (int j = sequence.arraySize - 1; j >= 0; j--)
                        if (j != i) sequence.DeleteArrayElementAtIndex(j);
                    break;
                }
            }

            if (IsAutomaticSequence(sequence)) return true;
            if (GUILayout.Button("添加输入步骤"))
            {
                int index = sequence.arraySize++;
                InitializeArrayItem(sequence, index);
            }
            if (wasAutomatic && CombatValidation.Finite(timeLimit) && timeLimit > 0)
            {
                var start = rule.FindPropertyRelative("start");
                var end = rule.FindPropertyRelative("end");
                if (end.floatValue <= start.floatValue || end.floatValue > timeLimit || !CombatValidation.Finite(end.floatValue))
                {
                    float length = Mathf.Min(.15f, timeLimit);
                    start.floatValue = Mathf.Clamp(start.floatValue, 0, timeLimit - length);
                    end.floatValue = Mathf.Min(start.floatValue + length, timeLimit);
                }
            }
            return false;
        }

        internal static bool IsAutomaticSequence(SerializedProperty sequence)
            => sequence?.arraySize == 1 &&
                sequence.GetArrayElementAtIndex(0).FindPropertyRelative("gesture").enumValueIndex == (int)InputGesture.Automatic;

        internal static void DrawSetJumpAtEnd(SerializedProperty rule, float timeLimit)
        {
            if (GUILayout.Button("设为动作末尾")) rule.FindPropertyRelative("start").floatValue = timeLimit;
        }

        public static void DrawSharedTransition(SerializedProperty rule, CombatActionSet set, float? actionDuration = null,
            bool showBuffer = false, Action<string> onField = null)
        {
            foreach (string name in new[] { "displayName", "targetModuleId", "targetId" }) Draw(rule.FindPropertyRelative(name), set);
            onField?.Invoke(nameof(ActionTransition.targetId));
            float timeLimit = actionDuration ?? 1;
            bool automatic = DrawTransitionInput(rule, set, timeLimit);
            var start = rule.FindPropertyRelative("start");
            var end = rule.FindPropertyRelative("end");
            string unit = actionDuration.HasValue ? "时间（秒）" : "进度（0～1）";
            if (automatic)
            {
                EditorGUI.BeginChangeCheck();
                float point = EditorGUILayout.DelayedFloatField("跳转" + unit, start.floatValue);
                if (EditorGUI.EndChangeCheck() && CombatValidation.Finite(point))
                    start.floatValue = Mathf.Clamp(point, 0, timeLimit);
                onField?.Invoke(nameof(ActionTransition.start));
                DrawSetJumpAtEnd(rule, timeLimit);
            }
            else
            {
                start.floatValue = EditorGUILayout.DelayedFloatField("开始" + unit, start.floatValue);
                onField?.Invoke(nameof(ActionTransition.start));
                end.floatValue = EditorGUILayout.DelayedFloatField("结束" + unit, end.floatValue);
                onField?.Invoke(nameof(ActionTransition.end));
                if (showBuffer) Draw(rule.FindPropertyRelative("bufferSeconds"), set);
            }
            var sequence = rule.FindPropertyRelative("sequence");
            CombatPreInputGUI.Draw(rule, !actionDuration.HasValue);
            foreach(string name in new[]{"requiresHit","priority","blendSeconds"})Draw(rule.FindPropertyRelative(name),set);
            DrawConditions(rule.FindPropertyRelative("conditions"));
            var curve=rule.FindPropertyRelative("blendCurve");curve.isExpanded=EditorGUILayout.Foldout(curve.isExpanded,"输入与姿态衔接细节",true);
            if(curve.isExpanded)
            {
                using(new CombatInspectorIndentScope(hierarchyDepth>0))
                {
                if(sequence.arraySize>1)Draw(rule.FindPropertyRelative("sequenceGap"),set);
                for(int i=0;i<sequence.arraySize;i++)if(sequence.GetArrayElementAtIndex(i).FindPropertyRelative("gesture").enumValueIndex==(int)InputGesture.Hold)
                {Draw(rule.FindPropertyRelative("minimumHold"),set);break;}
                Draw(curve,set);Draw(rule.FindPropertyRelative("syncMode"),set);
                Draw(rule.FindPropertyRelative(rule.FindPropertyRelative("syncMode").enumValueIndex==(int)CombatTransitionSyncMode.Marker?"syncMarker":"targetStart"),set);
                }
            }
        }
        sealed class ReferencePicker:PopupWindowContent
        {
            readonly List<string> labels,ids,search;
            readonly Action<string> selected;
            string filter="";Vector2 scroll;int cursor;bool focus=true;
            public ReferencePicker(List<string> labels,List<string> ids,List<string> search,int cursor,Action<string> selected)
            {this.labels=labels;this.ids=ids;this.search=search;this.cursor=cursor;this.selected=selected;}
            public override Vector2 GetWindowSize()=>new Vector2(400,320);
            public override void OnGUI(Rect rect)
            {
                float labelWidth=EditorGUIUtility.labelWidth;EditorGUIUtility.labelWidth=36;
                GUI.SetNextControlName("战斗引用搜索");filter=EditorGUILayout.TextField("搜索",filter);
                EditorGUIUtility.labelWidth=labelWidth;
                if(focus&&Event.current.type==EventType.Repaint){EditorGUI.FocusTextInControl("战斗引用搜索");focus=false;}
                var visible=new List<int>();for(int i=0;i<labels.Count;i++)if(MatchesReferenceSearch(labels[i]+" "+search[i],filter))visible.Add(i);
                if(visible.Count>0&&!visible.Contains(cursor))cursor=visible[0];
                var evt=Event.current;
                if(evt.type==EventType.KeyDown)
                {
                    if(evt.keyCode==KeyCode.Escape){editorWindow.Close();evt.Use();return;}
                    if(visible.Count>0&&(evt.keyCode==KeyCode.DownArrow||evt.keyCode==KeyCode.UpArrow))
                    {int index=visible.IndexOf(cursor);cursor=visible[Mathf.Clamp(index+(evt.keyCode==KeyCode.DownArrow?1:-1),0,visible.Count-1)];evt.Use();editorWindow.Repaint();}
                    if(visible.Count>0&&(evt.keyCode==KeyCode.Return||evt.keyCode==KeyCode.KeypadEnter))
                    {Choose(cursor);evt.Use();return;}
                }
                scroll=EditorGUILayout.BeginScrollView(scroll);
                foreach(int index in visible)
                {
                    var style=new GUIStyle(EditorStyles.miniButton){alignment=TextAnchor.MiddleLeft,wordWrap=true};
                    Color color=GUI.backgroundColor;if(index==cursor)GUI.backgroundColor=new Color(.65f,.8f,1);
                    bool clicked=GUILayout.Button(new GUIContent(labels[index],search[index]),style,GUILayout.MinHeight(25));GUI.backgroundColor=color;
                    if(clicked){EditorGUILayout.EndScrollView();Choose(index);return;}
                }
                if(visible.Count==0)EditorGUILayout.LabelField("没有匹配项。支持中文名称、英文别名及输入标识。",EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.EndScrollView();
                EditorGUILayout.LabelField("↑↓ 选择 · 回车确认 · Esc 关闭",EditorStyles.miniLabel);
            }
            void Choose(int index){selected(ids[index]);editorWindow.Close();}
        }
        static string[] EnumLabels(SerializedProperty property)
        {
            // Unity may report nested enum properties as "Enum", rather than their declared C# type.
            switch(property.name)
            {
                case "gesture":return CombatText.GestureNames;
                case "shape":return new[]{"球体","胶囊体","盒体"};
                case "priority":return property.enumNames.Contains("Direction")?new[]{"输入方向优先","距离最近优先"}:property.enumDisplayNames;
                case "attachment":return new[]{"角色根节点","人形骨骼","模型节点／武器"};
                case "impactAttachment":return new[]{"世界空间","跟随受击角色","跟随受击骨骼"};
                case "bone":return CombatWorkbench.BoneLabels.Concat(new[]{"无效骨骼"}).ToArray();
                case "motionSource":return new[]{"策划位移曲线","动画根运动（烘焙）","保持位置与朝向"};
                case "syncMode":return new[]{"指定目标起点","同步标记对齐"};
                case "comboRecordMode":return new[]{"动作开始","到达时间点","首次命中确认","动作完成"};
                case "comboMemoryPolicy":return new[]{"清空记忆","保留记忆","跟随已记忆连招组"};
                case "defaultMemoryPolicy":return new[]{"清空记忆","保留记忆"};
                case "comboResumePolicy":return new[]{"跟随已记忆连招组","禁止攻击恢复","自定义恢复窗口"};
                case "mode":return new[]{"按住维持","连点续时"};
                case "playback":return new[]{"循环维持段","保持开始姿态"};
                case "kind":return property.enumNames.Length>0&&property.enumNames[0]=="Always"?new[]{"固定条件","属性比较","标签判断","命中确认","自定义判断","Buff 持有判断","Buff 层数比较","按键输入","概率判断"}:CombatText.WindowNames;
                case "trigger":return CombatWorkbench.HitTriggerNames;
                case "frequency":return new[]{"本动作一次","每个敌人一次","每次符合结果"};
                case "recipient":return new[]{"自身","本次行为来源"};
                case "inputGesture":return CombatText.GestureNames;
                case "impactDirection":return new[]{"自动跟随命中框","横向","竖向","自定义角度","预制体原方向"};
                case "direction":return property.enumNames.Contains("Front")?new[]{"任意方向","正面","背面","左侧","右侧"}:new[]{"任意方向","无方向","向前","向后","向左","向右","左前","右前","左后","右后"};
                case "strength":case "minimumStrength":case "maximumStrength":return new[]{"轻击","重击","击飞"};
                case "armorMode":return new[]{"无限霸体","次数霸体","韧性霸体"};
                case "role":return new[]{"防守方","攻击方"};
                case "outcome":return new[]{"普通命中","格挡成功","弹反成功","闪避成功","完美闪避成功","破防"};
                case "subject":return new[]{"自身","目标"};
                case "comparison":return new[]{"等于","不等于","大于","大于等于","小于","小于等于"};
                case "durationMode":return new[]{"立即执行","持续时间","直到移除"};
                case "stackPolicy":return new[]{"增加层数并刷新时间","刷新时间","替换原效果","忽略重复施加"};
                case "operation":return new[]{"加减数值","乘以倍率","覆盖数值"};
                case "target":return new[]{"自身","当前目标／命中敌人"};
                default:return property.enumDisplayNames;
            }
        }
        public static void InitializeComboGroup(SerializedProperty group)
        {
            ResetFromDefaults(group,"group");
            group.FindPropertyRelative("displayName").stringValue="新连招组";group.FindPropertyRelative("aliases").stringValue="combo";
        }
        public static void InitializeArrayItem(SerializedProperty array,int index)
        {
            var item=array.GetArrayElementAtIndex(index);
            if(item.propertyType==SerializedPropertyType.String){item.stringValue="";return;}
            if(item.propertyType==SerializedPropertyType.ObjectReference){item.objectReferenceValue=null;return;}
            switch(array.name)
            {
                case "comboGroups":InitializeComboGroup(item);break;
                case "actions":ResetFromDefaults(item,"action");break;
                case "windows":ResetFromDefaults(item,"window");break;
                case "interruptWindows":ResetFromDefaults(item,"interrupt");break;
                case "sequence":ResetFromDefaults(item,"token");break;
                case "transitions":case "entryTransitions":case "idleTransitions":case "sharedTransitions":
                    ResetFromDefaults(item,"transition");item.FindPropertyRelative("displayName").stringValue=array.name=="sharedTransitions"?"新共享动作跳转":"新动作派生";
                    if(array.name=="entryTransitions"||array.name=="idleTransitions")
                    {item.FindPropertyRelative("start").floatValue=0;item.FindPropertyRelative("end").floatValue=1;}
                    break;
                case "syncMarkers":ResetFromDefaults(item,"marker");break;
                case "buffCues":
                    ResetFromDefaults(item,"buffCue");
                    item.FindPropertyRelative("clearOnTrigger").boolValue = false;
                    break;
                case "audioCues":ResetFromDefaults(item,"audioCue");break;
                case "effectCues":ResetFromDefaults(item,"effectCue");break;
                case "cameraShots":ResetFromDefaults(item,"cameraShot");break;
                case "chargeLevels":
                    ResetFromDefaults(item,"level");item.FindPropertyRelative("displayName").stringValue="新蓄力等级";
                    float previous=index==0?-.5f:array.GetArrayElementAtIndex(index-1).FindPropertyRelative("minimumSeconds").floatValue;
                    item.FindPropertyRelative("minimumSeconds").floatValue=CombatValidation.Finite(previous)?Mathf.Max(0,previous+.5f):0;
                    break;
                case "bindings":ResetFromDefaults(item,"binding");break;
                case "damageRules":ResetFromDefaults(item,"damageRule");break;
                case "effectRules":ResetFromDefaults(item,"hitRule");break;
                case "applications":ResetFromDefaults(item,"application");break;
            }
            item.isExpanded=true;
        }
        static void ResetFromDefaults(SerializedProperty destination,string name)
        {
            var defaults=ScriptableObject.CreateInstance<CombatInspectorDefaults>();defaults.hideFlags=HideFlags.HideAndDontSave;
            try{var serialized=new SerializedObject(defaults);CopySerializedValue(serialized.FindProperty(name),destination);}
            finally{UnityEngine.Object.DestroyImmediate(defaults);}
        }
        static void CopySerializedValue(SerializedProperty source,SerializedProperty destination)
        {
            if(source.isArray&&source.propertyType!=SerializedPropertyType.String)
            {
                destination.arraySize=source.arraySize;
                for(int i=0;i<source.arraySize;i++)CopySerializedValue(source.GetArrayElementAtIndex(i),destination.GetArrayElementAtIndex(i));
                return;
            }
            switch(source.propertyType)
            {
                case SerializedPropertyType.Generic:
                    var iterator=source.Copy();var end=source.GetEndProperty();
                    if(!iterator.NextVisible(true))return;
                    do
                    {
                        if(SerializedProperty.EqualContents(iterator,end))break;
                        var target=destination.FindPropertyRelative(iterator.name);if(target!=null)CopySerializedValue(iterator,target);
                    }while(iterator.NextVisible(false));
                    break;
                case SerializedPropertyType.String:destination.stringValue=source.stringValue;break;
                case SerializedPropertyType.Boolean:destination.boolValue=source.boolValue;break;
                case SerializedPropertyType.Integer:destination.longValue=source.longValue;break;
                case SerializedPropertyType.Float:destination.doubleValue=source.doubleValue;break;
                case SerializedPropertyType.Enum:destination.enumValueIndex=source.enumValueIndex;break;
                case SerializedPropertyType.ObjectReference:destination.objectReferenceValue=source.objectReferenceValue;break;
                case SerializedPropertyType.Vector3:destination.vector3Value=source.vector3Value;break;
                case SerializedPropertyType.AnimationCurve:destination.animationCurveValue=CombatBlend.Copy(source.animationCurveValue);break;
            }
        }
        internal static void DrawProbability(SerializedProperty condition, CombatConditionKind previousKind)
        {
            var probability = condition.FindPropertyRelative("value");
            if (previousKind != CombatConditionKind.Probability)
            {
                probability.floatValue = 0.5f;
                condition.FindPropertyRelative("expected").boolValue = true;
                condition.FindPropertyRelative("subject").intValue = (int)CombatConditionSubject.Self;
            }
            var label = new GUIContent($"成功概率（{probability.floatValue:0.###%}）",
                "输入 0～1 的小数，0 表示必定失败，0.5 表示 50%，1 表示必定成功。取消勾选“期望成立”会反转结果。");
            EditorGUILayout.Slider(probability, 0f, 1f, label);
            if (!condition.FindPropertyRelative("expected").boolValue && CombatConditions.ValidProbability(probability.floatValue))
                EditorGUILayout.LabelField($"取反后，该条件的通过率为 {1f - probability.floatValue:0.###%}。", EditorStyles.miniLabel);
        }

        public static void DrawConditions(SerializedProperty list,CombatActionSet set=null)
        {
            if(list==null)return;
            list.isExpanded=EditorGUILayout.Foldout(list.isExpanded,Label(list.name)+"（"+list.arraySize+"，全部满足）",true);
            if(!list.isExpanded)return;
            using(new CombatInspectorIndentScope(hierarchyDepth>0))
            {
            for(int i=0;i<list.arraySize;i++)
            {
                var condition=list.GetArrayElementAtIndex(i);
                using(new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("条件 "+(i+1),EditorStyles.miniBoldLabel);
                    if(GUILayout.Button("删除",GUILayout.Width(45))){list.DeleteArrayElementAtIndex(i);break;}
                }
                using(new CombatInspectorIndentScope(hierarchyDepth>0))
                {
                var kindProperty = condition.FindPropertyRelative("kind");
                var previousKind = (CombatConditionKind)kindProperty.intValue;
                Draw(kindProperty);
                var kind = (CombatConditionKind)kindProperty.intValue;
                if (kind == CombatConditionKind.Probability) DrawProbability(condition, previousKind);
                if(kind==CombatConditionKind.Attribute||kind==CombatConditionKind.Tag||kind==CombatConditionKind.Effect||kind==CombatConditionKind.EffectStacks)Draw(condition.FindPropertyRelative("subject"));
                if(kind==CombatConditionKind.Effect||kind==CombatConditionKind.EffectStacks)CombatAbilityGUI.DrawEffectReference(condition.FindPropertyRelative("key"),set?.abilityLibrary,"Buff");
                if(kind==CombatConditionKind.Attribute||kind==CombatConditionKind.Tag||kind==CombatConditionKind.Registered)
                    EditorGUILayout.PropertyField(condition.FindPropertyRelative("key"),new GUIContent(kind==CombatConditionKind.Attribute?"属性标识":kind==CombatConditionKind.Tag?"标签标识":"注册判断标识"));
                if(kind==CombatConditionKind.Attribute||kind==CombatConditionKind.EffectStacks){Draw(condition.FindPropertyRelative("comparison"));Draw(condition.FindPropertyRelative("value"));}
                Draw(condition.FindPropertyRelative("expected"));
                }
            }
            if(GUILayout.Button("添加条件"))
            {
                int index=list.arraySize++;var item=list.GetArrayElementAtIndex(index);
                item.FindPropertyRelative("kind").enumValueIndex=(int)CombatConditionKind.Tag;item.FindPropertyRelative("subject").enumValueIndex=0;
                item.FindPropertyRelative("key").stringValue="";item.FindPropertyRelative("comparison").enumValueIndex=3;
                item.FindPropertyRelative("value").floatValue=0;item.FindPropertyRelative("expected").boolValue=true;
            }
            }
        }
        public static void DrawChildren(SerializedProperty parent, CombatActionSet set)
        {
            bool action=parent.FindPropertyRelative("clipStart")!=null&&parent.FindPropertyRelative("skill")!=null;
            bool buffCue = parent.FindPropertyRelative("triggerResult") != null;
            bool buffResult = parent.FindPropertyRelative("buffOperation") != null;
            var result = CombatBuffCueResult.Apply;
            if(action)
            {
                EditorGUILayout.LabelField("启动消耗、冷却与条件在时间轴启动配置中编辑；命中结果与条件强化在命中窗口中编辑。",EditorStyles.wordWrappedMiniLabel);
                if(set&&GUILayout.Button("在工作台编辑动作时间轴"))
                {
                    string id=parent.FindPropertyRelative("id").stringValue;
                    parent.serializedObject.ApplyModifiedProperties();CombatWorkbench.Open(set,id);parent.serializedObject.Update();
                }
            }
            var iterator = parent.Copy(); var end = parent.GetEndProperty();
            if (!iterator.NextVisible(true)) return;
            do
            {
                if (SerializedProperty.EqualContents(iterator, end)) break;
                if(action&&(iterator.name=="skill"))continue;
                if (buffCue || buffResult)
                {
                    if (iterator.name == "buffOperation") { result = CombatAbilityGUI.DrawBuffOperation(iterator.Copy()); continue; }
                    if (iterator.name == "triggerResult") { result = CombatAbilityGUI.DrawBuffCueResult(parent); continue; }
                    if (iterator.name == "stackCount")
                    {
                        if (result != CombatBuffCueResult.Clear)
                            CombatAbilityGUI.DrawStackCount(iterator.Copy(), result == CombatBuffCueResult.Reduce);
                        continue;
                    }
                    if (buffResult && iterator.name == "durationOverride" && result != CombatBuffCueResult.Apply) continue;
                    if (buffCue && iterator.name == "duration" && (result != CombatBuffCueResult.Apply ||
                        parent.FindPropertyRelative("mode").intValue == (int)CombatBuffCueMode.ConditionRange)) continue;
                }
                Draw(iterator.Copy(), set);
            }while(iterator.NextVisible(false));
        }
        public static void DrawObject(SerializedObject serialized, CombatActionSet set = null)
        {
            serialized.Update(); var property = serialized.GetIterator();
            if (property.NextVisible(true)) do { if (property.name != "m_Script") Draw(property.Copy(), set); } while (property.NextVisible(false));
            serialized.ApplyModifiedProperties();
        }
    }
    // GUILayout buttons and explanatory text do not follow EditorGUI.indentLevel.
    // Inset the whole child block so every control communicates the same hierarchy.
    internal sealed class CombatInspectorIndentScope : IDisposable
    {
        readonly bool enabled;
        public CombatInspectorIndentScope(bool enabled=true)
        {
            this.enabled=enabled;
            if(!enabled)return;
            EditorGUILayout.BeginHorizontal();GUILayout.Space(12);EditorGUILayout.BeginVertical();
        }
        public void Dispose()
        {
            if(!enabled)return;
            EditorGUILayout.EndVertical();EditorGUILayout.EndHorizontal();
        }
    }
    sealed class CombatInspectorDefaults:ScriptableObject
    {
        public CombatAction action=new CombatAction{motionSource=CombatMotionSource.BakedRootMotion};
        public CombatWindow window=new CombatWindow();
        public CombatInterruptWindow interrupt=new CombatInterruptWindow();
        public ActionTransition transition=new ActionTransition{displayName="新动作派生",sequence=new List<InputToken>{new InputToken{gesture=InputGesture.Press}}};
        public InputToken token=new InputToken{gesture=InputGesture.Press};
        public CombatComboGroup group=new CombatComboGroup();
        public CombatChargeLevel level=new CombatChargeLevel();
        public CombatSyncMarker marker=new CombatSyncMarker();
        public CombatBuffCue buffCue=new CombatBuffCue();
        public CombatAudioCue audioCue=new CombatAudioCue();
        public CombatEffectCue effectCue=new CombatEffectCue();
        public CombatCameraShot cameraShot=new CombatCameraShot();
        public CombatInputBinding binding=new CombatInputBinding{displayName="新输入",key="new_input",aliases="",controlPath="<Keyboard>/e"};
        public CombatAbilityDamageRule damageRule=new CombatAbilityDamageRule{displayName="新条件强化"};
        public CombatHitEffectRule hitRule=new CombatHitEffectRule{displayName="新命中结果规则"};
        public CombatEffectApplication application=new CombatEffectApplication();
    }
    [CustomEditor(typeof(CombatActionSet))]
    public sealed class ActionSetInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            if (GUILayout.Button("打开战斗工作台")) CombatWorkbench.Open((CombatActionSet)target);
            var actionSet = (CombatActionSet)target; var previousMovement = actionSet.locomotionProfile;
            ChineseInspector.DrawObject(serializedObject, (CombatActionSet)target);
            if (previousMovement != actionSet.locomotionProfile) CombatLocomotionInspectorGUI.LinkActionSet(actionSet.locomotionProfile, actionSet);
        }
    }
    [CustomEditor(typeof(HitFeedbackProfile))]
    public sealed class FeedbackInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            using var change = new EditorGUI.ChangeCheckScope();
            ChineseInspector.DrawObject(serializedObject);
            if (change.changed) ChineseInspector.NotifyReferenceChanged(target);
        }
    }
    [CustomEditor(typeof(CombatActionActor))]
    public sealed class ActorInspector : Editor
    { public override void OnInspectorGUI() => ChineseInspector.DrawObject(serializedObject); }
    [CustomEditor(typeof(CombatCameraShake))]
    public sealed class ShakeInspector : Editor
    { public override void OnInspectorGUI() => EditorGUILayout.HelpBox("由命中反馈驱动镜头震动；请在动作执行角色上指定此组件。", MessageType.Info); }
}
