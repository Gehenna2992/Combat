using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    [CustomEditor(typeof(CombatFootstepProfile))]
    public sealed class CombatFootstepInspector : Editor
    {
        static readonly string[] Events = { "左脚落地", "左脚离地", "右脚落地", "右脚离地" };
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var entry = (CombatFootstepProfile)target;
            var set = AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GetAssetPath(entry)) as CombatFootstepSet;
            if (!set || !set.Contains(entry))
            {
                EditorGUILayout.HelpBox("请在脚步集中创建和编辑脚步素材。", MessageType.Info);
                return;
            }
            if (GUILayout.Button("打开脚步时间轴")) CombatWorkbench.OpenFootstepSet(set, entry);
            Field("displayName", "素材名称"); Field("aliases", "搜索别名"); Field("clip", "动画片段"); Field("looping", "循环素材"); Field("authoringFps", "编辑帧率");
            var markers = serializedObject.FindProperty("markers");
            EditorGUILayout.Space(); EditorGUILayout.LabelField(new GUIContent("脚步标记", "时间基于完整素材，可标记到最后一帧。非循环末帧事件结束前一阶段；循环首尾为同一时刻，同一只脚只标一次。"), EditorStyles.boldLabel);
            for (int i = 0; i < markers.arraySize; i++)
            {
                var marker = markers.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var kind = marker.FindPropertyRelative("kind");
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUI.BeginChangeCheck(); int index = EditorGUILayout.Popup("脚步事件", Mathf.Clamp(kind.intValue, 0, 3), Events);
                        if (EditorGUI.EndChangeCheck()) kind.intValue = index;
                        if (GUILayout.Button("删除", GUILayout.Width(46))) { markers.DeleteArrayElementAtIndex(i); break; }
                    }
                    EditorGUILayout.PropertyField(marker.FindPropertyRelative("time"), new GUIContent("素材时间（秒）", CombatLocomotionInspectorGUI.Tooltip("素材时间（秒）")));
                }
            }
            if (GUILayout.Button("添加脚步标记"))
            {
                int index = markers.arraySize; markers.InsertArrayElementAtIndex(index); var marker = markers.GetArrayElementAtIndex(index);
                marker.FindPropertyRelative("id").stringValue = Guid.NewGuid().ToString("N"); marker.FindPropertyRelative("kind").intValue = 0; marker.FindPropertyRelative("time").floatValue = 0;
            }
            serializedObject.ApplyModifiedProperties();
            var errors = new List<string>(); CombatFootstepPlanner.Validate((CombatFootstepProfile)target, errors);
            if (errors.Count > 0) EditorGUILayout.HelpBox(string.Join("\n", errors), MessageType.Warning);
        }
        void Field(string property, string label) => EditorGUILayout.PropertyField(serializedObject.FindProperty(property), new GUIContent(label));
    }
    [CustomEditor(typeof(CombatFootstepSet))]
    public sealed class CombatFootstepSetInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            if (!(target is CombatFootstepSet set) || !set) return;
            EditorGUILayout.LabelField("脚步素材", (set.entries?.Count(entry => entry) ?? 0).ToString());
            if (GUILayout.Button("打开脚步集")) CombatWorkbench.OpenFootstepSet(set);
        }
    }

    [CustomEditor(typeof(CombatLocomotionProfile))]
    public sealed class CombatLocomotionInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            if (GUILayout.Button("打开移动衔接工作台")) CombatWorkbench.OpenLocomotion((CombatLocomotionProfile)target);
            var currentProfile = (CombatLocomotionProfile)target; var previousActionSet = currentProfile.actionSet;
            Field("displayName", "名称"); Field("aliases", "搜索别名"); Field("controller", "基础动画控制器");
            Field("actionSet", "关联战斗动作集");
            var footstepSet = serializedObject.FindProperty("footstepSet");
            var previousSet = currentProfile.footstepSet;
            EditorGUILayout.PropertyField(footstepSet, new GUIContent("关联脚步集"));
            var selectedSet = footstepSet.objectReferenceValue as CombatFootstepSet;
            CombatLocomotionInspectorGUI.DrawControl(serializedObject.FindProperty("control"));
            Field("minimumRateScale", "协调最小倍率"); Field("maximumRateScale", "协调最大倍率");
            var states = serializedObject.FindProperty("states");
            EditorGUILayout.Space(); EditorGUILayout.LabelField("控制器状态绑定", EditorStyles.boldLabel);
            for (int i = 0; i < states.arraySize; i++)
            {
                var binding = states.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var name = binding.FindPropertyRelative("displayName");
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        binding.isExpanded = EditorGUILayout.Foldout(binding.isExpanded, name.stringValue, true);
                        if (GUILayout.Button("删除", GUILayout.Width(46))) { states.DeleteArrayElementAtIndex(i); break; }
                    }
                    var material = binding.FindPropertyRelative("footstepProfile");
                    if (selectedSet != previousSet && (!selectedSet || !selectedSet.Contains(material.objectReferenceValue as CombatFootstepProfile)))
                        material.objectReferenceValue = null;
                    if (!binding.isExpanded) continue;
                    Relative(binding, "displayName", "状态名称"); Relative(binding, "aliases", "搜索别名"); Relative(binding, "stateFullPath", "完整状态路径");
                    Relative(binding, "layer", "控制器层索引");
                    DrawFootstepBinding(material, selectedSet);
                    CombatLocomotionInspectorGUI.DrawStatePurpose(binding);
                    CombatLocomotionInspectorGUI.DrawStateMotionSource(binding);
                    if (currentProfile.control.speedSource == CombatLocomotionSpeedSource.StateTarget &&
                        binding.FindPropertyRelative("role").intValue != (int)CombatLocomotionStateRole.Idle && binding.FindPropertyRelative("role").intValue != (int)CombatLocomotionStateRole.Stop)
                    {
                        Relative(binding, "overrideMovementSpeed", "单独设置目标速度");
                        if (binding.FindPropertyRelative("overrideMovementSpeed").boolValue) Relative(binding, "movementSpeed", "目标控制速度（米／秒）");
                    }
                    Relative(binding, "baselineSpeed", "Animator 基础播放倍率"); Relative(binding, "speedParameter", "专属播放倍率参数");
                    Relative(binding, "adaptAnimationRate", "按移动速度适配动画倍率");
                    if (binding.FindPropertyRelative("adaptAnimationRate").boolValue)
                    {
                        Relative(binding, "animationReferenceSpeed", "原倍率对应速度（米／秒）");
                        Relative(binding, "minimumAnimationRate", "最小相对倍率"); Relative(binding, "maximumAnimationRate", "最大相对倍率");
                    }
                }
            }
            if (GUILayout.Button("添加状态绑定"))
            {
                int index = states.arraySize; states.InsertArrayElementAtIndex(index); var binding = states.GetArrayElementAtIndex(index);
                binding.FindPropertyRelative("id").stringValue = Guid.NewGuid().ToString("N"); binding.FindPropertyRelative("displayName").stringValue = "移动状态";
                binding.FindPropertyRelative("aliases").stringValue = "locomotion"; binding.FindPropertyRelative("stateFullPath").stringValue = "基础移动.走路";
                binding.FindPropertyRelative("footstepProfile").objectReferenceValue = null; binding.FindPropertyRelative("layer").intValue = 0;
                binding.FindPropertyRelative("baselineSpeed").floatValue = 1; binding.FindPropertyRelative("speedParameter").stringValue = "";
                binding.FindPropertyRelative("role").intValue = 0;
                binding.FindPropertyRelative("motionSource").intValue = (int)CombatLocomotionMotionSource.BakedRootMotion;
                binding.FindPropertyRelative("overrideMovementSpeed").boolValue = false; binding.FindPropertyRelative("movementSpeed").floatValue = 2;
                binding.FindPropertyRelative("adaptAnimationRate").boolValue = false; binding.FindPropertyRelative("animationReferenceSpeed").floatValue = 2;
                binding.FindPropertyRelative("minimumAnimationRate").floatValue = .5f; binding.FindPropertyRelative("maximumAnimationRate").floatValue = 2;
            }
            CombatLocomotionInspectorGUI.DrawTransitions(serializedObject, (CombatLocomotionProfile)target);
            serializedObject.ApplyModifiedProperties();
            if (previousActionSet != currentProfile.actionSet) CombatLocomotionInspectorGUI.LinkActionSet(currentProfile, currentProfile.actionSet);
            if (GUILayout.Button("校验并生成运行绑定"))
            { CombatLocomotionControllerValidation.Validate((CombatLocomotionProfile)target); AssetDatabase.SaveAssets(); }
            var errors = CombatLocomotionControllerValidation.Validate((CombatLocomotionProfile)target, false);
            if (errors.Count > 0) EditorGUILayout.HelpBox(string.Join("\n", errors), MessageType.Warning);
        }
        static void DrawFootstepBinding(SerializedProperty property, CombatFootstepSet set)
        {
            var current = property.objectReferenceValue as CombatFootstepProfile;
            var entries = CombatFootstepWindow.FootstepBindingChoices(set);
            var names = entries.Select(CombatFootstepWindow.FootstepName).ToArray();
            int selected = Mathf.Max(0, entries.IndexOf(current));
            using (new EditorGUI.DisabledScope(!set || entries.Count == 1))
            {
                int next = EditorGUILayout.Popup("脚步素材", selected, names);
                if (next != selected) property.objectReferenceValue = entries[next];
            }
        }

        void Field(string property, string label) => EditorGUILayout.PropertyField(serializedObject.FindProperty(property), new GUIContent(label));
        static void Relative(SerializedProperty parent, string property, string label) => EditorGUILayout.PropertyField(parent.FindPropertyRelative(property), new GUIContent(label, CombatLocomotionInspectorGUI.Tooltip(label)));
    }

    [CustomEditor(typeof(CombatLocomotionTransitionStrategy))]
    public sealed class CombatLocomotionStrategyInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty("displayName"), new GUIContent("策略名称"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("aliases"), new GUIContent("搜索别名"));
            EditorGUILayout.LabelField(new GUIContent("公共策略设置", "修改公共策略会影响所有未启用覆盖的引用规则。目标锚点和起点使用完整动画素材的秒数。"), EditorStyles.boldLabel);
            CombatLocomotionInspectorGUI.DrawSettings(serializedObject.FindProperty("settings"));
            serializedObject.ApplyModifiedProperties();
        }
    }

    public static class CombatLocomotionInspectorGUI
    {
        internal static readonly string[] Modes = { "左右脚阶段同步", "指定目标起点" };
        static readonly string[] Grounded = { "不限", "必须着地", "必须腾空" };
        static readonly string[] Unavailable = { "拒绝请求", "等待可衔接" };
        static readonly string[] Feet = { "左脚", "右脚" };

        internal const string EndingProgressLabel = "来源播放进度（%）";
        internal const string EndingWindowEndLabel = "最晚离开进度（%）";

        internal static float EndingWindowEnd(float start, float end) => end > start ? Mathf.Clamp01(end) : 1;

        internal static string Tooltip(string label) => label switch
        {
            "触发方式" => "决定何时提出切换请求。来源状态计时从进入该状态开始；动画播放结束适用于非循环素材。请求满足后还会检查来源离开时机与附加条件。",
            "来源状态持续（秒）" => "进入来源状态后经过多少秒才触发。循环播放不重置；切换状态、战斗动作开始或失去控制时重置；暂停时不累计。与跨状态的连续输入时长分开计时。",
            EndingProgressLabel => "适用于非循环素材。填 70 表示播到 70% 后可以切换，填 100 表示完整播完。输入要求和附加条件仍需满足。",
            EndingWindowEndLabel => "限制规则最晚在何时执行。默认 100%，允许播完后继续检查条件。填得不晚于来源播放进度时，会恢复为 100%。",
            "移动输入要求" => "触发时是否仍需移动输入。例如走路两秒后跑步可选择仍有移动输入。松键后不再满足该规则。",
            "优先级（大者优先）" => "同一来源的多条规则同时满足时，优先执行数值最大的规则。同优先级冲突会在 Console 提示。",
            "着地要求" => "筛选角色在地面或腾空时允许执行的规则，不改变角色的落地状态。",
            "连续移动输入时长" => "连续按住移动键的时间，跨起步与循环状态累计。松键、战斗动作开始或失去控制时重置；暂停时不累计。需要在来源状态内计时时，请选择来源状态持续指定时长。",
            "至少持续（秒）" => "连续移动输入累计达到此时长后才满足；计时跨移动状态保留。",
            "速度范围（米／秒）" => "筛选控制速度，包含上下限。普通移动打断使用进入战斗动作前的控制速度。双向切换可留出差值，例如 ≥8 跑步、≤7.5 走路。",
            "转向角范围（度）" => "筛选输入方向相对角色朝向的夹角绝对值，范围为 0～180 度。快速转向检测还读取运行控制的检测时长与最小夹角。",
            "离开来源的时机" => "立即：条件满足后从当前姿态切换。等待下一脚步标记：条件满足后预约下一个指定事件，再切换。目标起播方式只决定目标姿态，不改变来源等待方式。",
            "等待来源事件" => "预约来源动画的下一次指定事件。来源必须有真实标记；最长等待应覆盖下一事件的间隔。",
            "来源时间窗口（归一化）" => "只允许在素材的指定进度区间离开。0～1 为完整素材；循环素材允许开始大于结束，表示跨越尾帧与首帧。来源动画播放结束默认使用 1～1。",
            "暂不可衔接时" => "拒绝请求：本次不执行。等待可衔接：保留请求并重试，直到成功、输入条件变化或超时。等待下一脚步标记会自动采用等待方式。",
            "最长等待（秒）" => "从条件满足并提出请求后计算的等待上限；不包含等待来源状态持续时长的时间。等待脚步标记时请覆盖可能的事件间隔。",
            "起播方式" => "左右脚阶段同步：有脚支撑时保持支撑阶段进度；双脚腾空时，保持腾空区间进度并匹配下一次落地侧别，需要完整的落地和离地标记。指定目标起点：从手填素材秒数进入。是否等待来源脚步标记由来源离开时机决定。",
            "姿态混合（秒）" => "来源与目标姿态的混合时长，按游戏秒计。进入采用烘焙根运动的转向状态时，角色从目标起播点按素材转角转身。过长的混合可能造成脚滑。",
            "目标素材起点（秒）" => "目标完整素材的起播时间，适用于起步、转身和返回 Idle 等固定入口。此方式不执行左右脚阶段匹配。",
            "混合期速度协调" => "只在左右脚阶段同步时使用。协调目标播放倍率以保持双方支撑或腾空阶段进度，需要仅供目标状态使用的 float 播放倍率参数；不是角色移动速度。",
            "指定目标脚步区间" => "目标包含多段兼容脚步时指定其中一段以消除歧义。普通单步态循环通常无需开启。腾空切换请选择摆动区间；实际起点仍由来源支撑或腾空阶段进度确定。",
            "匹配脚" => "选择用于定位目标脚步区间的左脚或右脚。支撑切换选择支撑区间；双脚腾空切换选择摆动区间。",
            "区间内素材时间（秒）" => "用目标素材中的一个时间点选中这只脚的支撑或摆动区间；不是最终起播时间。",
            "公共策略" => "复用目标起播方式和姿态混合设置。触发、来源窗口与条件仍属于各自规则。",
            "覆盖公共策略" => "将公共设置复制到本规则并单独调整，不修改其他引用公共策略的规则。",
            "启用自动移动衔接" => "由 CombatActionActor 接管基础水平移动、转向和状态衔接。已有自定义移动脚本时请关闭，避免重复移动。Play 模拟与实际角色共用此控制器。",
            "速度来源" => "决定控制速度的目标。当前状态目标速度允许各状态单独设置，统一目标速度让移动状态共用一个目标。",
            "位移来源" => "手动速度按控制速度移动。烘焙根运动按素材位移和播放倍率移动，缺少有效烘焙时使用手动速度。",
            "加速度（米／秒²）" => "控制速度每秒增加的量。0 表示立即达到目标。输入强度影响目标速度。",
            "减速度（米／秒²）" => "松键或降低目标速度时，控制速度每秒减少的量。待机和停步的目标控制速度为零。",
            "转向速度（度／秒）" => "基础移动每秒最多转过的角度。",
            "转向检测时长（秒）" => "在这段时间内比较移动输入方向，检测快速转向。",
            "转向最小夹角（度）" => "输入方向短时间变化达到此夹角时，满足快速转向触发。",
            "单独设置目标速度" => "为这个状态覆盖运行控制中的默认目标速度。待机和停步始终以零为目标。",
            "按移动速度适配动画倍率" => "根据控制速度调整动画倍率。烘焙根运动的实际位移随倍率变化。需要状态专属 float 播放倍率参数，移动混合期间暂停适配。",
            "原倍率对应速度（米／秒）" => "填动画按原倍率播放时对应的速度。使用烘焙根运动时，可填该倍率下的平均位移速度。",
            "专属播放倍率参数" => "Animator 状态绑定的 float 播放倍率参数，用于动画速度适配或脚步协调；不能与其他状态共用。",
            "素材时间（秒）" => "时间基于完整动画素材。循环素材末尾与开头是同一个时刻。",
            "搜索别名" => "额外的中英文搜索关键词，不影响运行行为。",
            "启用规则" => "关闭后保留配置，但运行时不参与规则选择。",
            "来源状态" => "当前处于这个 Controller 状态时才检查此规则；从图中建立连线会自动填写。",
            "目标状态" => "条件满足并通过来源离开检查后，切换到这个 Controller 状态。",
            "基础动画控制器" => "使用由移动衔接管理的单 AnimationClip 状态。复杂 Blend Tree、镜像和自动过渡会给出校验提示。起步、停步与转身需选择对应素材。",
            "状态用途" => "用于识别待机、起步、循环、转身和停步。待机与停步的速度目标为零；实际跳转由连线规则决定。",
            "完整状态路径" => "Controller 中包含层与子状态机的完整路径，例如 Base Layer.Grounded.Walk。导入状态可自动填写。",
            "控制器层索引" => "状态所在的 Animator 层，从 0 开始。来源与目标必须处于同一层。",
            "协调最小倍率" => "左右脚阶段同步进行速度协调时，允许的最低相对播放倍率。",
            "协调最大倍率" => "左右脚阶段同步进行速度协调时，允许的最高相对播放倍率。",
            "规则名称" => "显示在连线、列表与 Console 中，建议描述触发和目标，例如走路两秒后跑步。",
            "目标控制速度（米／秒）" => "用于衔接的速度条件和动画倍率适配。位移来源为手动速度时，也决定实际移动速度。",
            "默认目标速度（米／秒）" => "没有单独覆盖速度的移动状态使用此目标；按加速度逐渐达到。",
            "目标速度上限（米／秒）" => "统一速度模式下持续移动向此速度加速，动画切换不改变这个目标。",
            _ => ""
        };

        public static void LinkActionSet(CombatLocomotionProfile profile, CombatActionSet actionSet)
        {
            if (!profile) return;
            // Update only the selected authoring/runtime pair; other action sets may share the profile.
            if (profile.actionSet != actionSet) { Undo.RecordObject(profile, "关联移动与战斗动作集"); profile.actionSet = actionSet; EditorUtility.SetDirty(profile); }
            if (actionSet && actionSet.locomotionProfile != profile)
            { Undo.RecordObject(actionSet, "关联移动与战斗动作集"); actionSet.locomotionProfile = profile; EditorUtility.SetDirty(actionSet); }
        }

        public static void DrawStatePurpose(SerializedProperty binding)
        {
            DrawEnum(binding.FindPropertyRelative("role"), "状态用途", CombatFootstepWindow.RoleNames);
        }

        internal static void DrawStateMotionSource(SerializedProperty binding)
        {
            DrawEnum(binding.FindPropertyRelative("motionSource"), "位移来源", CombatFootstepWindow.MotionSourceNames);
        }

        public static void DrawControl(SerializedProperty control)
        {
            if (control == null) return;
            control.isExpanded = EditorGUILayout.Foldout(control.isExpanded, "运行控制 · 移动速度与转向", true);
            if (!control.isExpanded) return;
            Relative(control, "enabled", "启用自动移动衔接");
            var speedSource = control.FindPropertyRelative("speedSource");
            speedSource.enumValueIndex = EditorGUILayout.Popup(new GUIContent("速度来源", Tooltip("速度来源")),
                speedSource.enumValueIndex, CombatFootstepWindow.SpeedSourceNames);
            Relative(control, "targetSpeed", speedSource.intValue == (int)CombatLocomotionSpeedSource.GlobalTarget ? "目标速度上限（米／秒）" : "默认目标速度（米／秒）");
            Relative(control, "acceleration", "加速度（米／秒²）");
            Relative(control, "turnSpeed", "转向速度（度／秒）"); Relative(control, "deceleration", "减速度（米／秒²）");
            Relative(control, "quickTurnSeconds", "转向检测时长（秒）"); Relative(control, "quickTurnMinAngle", "转向最小夹角（度）");
        }

        public static void DrawTransitions(SerializedObject serialized, CombatLocomotionProfile profile)
        {
            var list = serialized.FindProperty("transitions");
            EditorGUILayout.Space();
            list.isExpanded = EditorGUILayout.Foldout(list.isExpanded, "移动衔接规则（" + list.arraySize + "）", true);
            if (list.isExpanded)
                for (int i = 0; i < list.arraySize; i++)
                {
                    var rule = list.GetArrayElementAtIndex(i); string id = rule.FindPropertyRelative("id").stringValue;
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            rule.isExpanded = EditorGUILayout.Foldout(rule.isExpanded, rule.FindPropertyRelative("displayName").stringValue, true);
                            if (GUILayout.Button("复制", GUILayout.Width(46)))
                            {
                                serialized.ApplyModifiedProperties(); var original = profile.FindTransition(id);
                                if (original != null)
                                {
                                    Undo.RecordObject(profile, "复制移动衔接规则"); var copy = original.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += "（副本）";
                                    profile.transitions.Add(copy); EditorUtility.SetDirty(profile);
                                }
                                serialized.Update(); break;
                            }
                            if (GUILayout.Button("删除", GUILayout.Width(46))) { list.DeleteArrayElementAtIndex(i); break; }
                        }
                        if (!rule.isExpanded) continue;
                        Relative(rule, "displayName", "规则名称"); Relative(rule, "aliases", "搜索别名"); Relative(rule, "enabled", "启用规则");
                        DrawState(rule.FindPropertyRelative("sourceId"), "来源状态", profile);
                        Relative(rule, "requestAction", "执行战斗动作");
                        bool action = rule.FindPropertyRelative("requestAction").boolValue;
                        if (action)
                        {
                            DrawActionDestination(rule, profile);
                            Relative(rule, "minimumSourceStateSeconds", "连续静止时长（秒）");
                        }
                        else
                        {
                            DrawState(rule.FindPropertyRelative("targetId"), "目标状态", profile);
                            DrawTrigger(rule, profile);
                        }
                        Relative(rule, "priority", "优先级（大者优先）");
                        bool sameState = rule.FindPropertyRelative("trigger").intValue == (int)CombatLocomotionTrigger.ActionMovementInterrupted &&
                            rule.FindPropertyRelative("sourceId").stringValue == rule.FindPropertyRelative("targetId").stringValue;
                        DrawEnum(rule.FindPropertyRelative("groundedRequirement"), "着地要求", Grounded);
                        DrawRange(rule, "useSpeedRange", "速度范围（米／秒）", "minSpeed", "maxSpeed");
                        if (!action)
                        {
                            Relative(rule, "useMovingInputDuration", "连续移动输入时长");
                            if (rule.FindPropertyRelative("useMovingInputDuration").boolValue) Relative(rule, "minimumMovingInputSeconds", "至少持续（秒）");
                            DrawRange(rule, "useTurnAngleRange", "转向角范围（度）", "minTurnAngle", "maxTurnAngle");
                        }
                        ChineseInspector.DrawConditions(rule.FindPropertyRelative("conditions"), profile.actionSet);
                        if (action) continue;
                        DrawEnum(rule.FindPropertyRelative("departureMode"), "离开来源的时机", new[] { "立即（条件满足时）", "等待下一脚步标记" });
                        if (rule.FindPropertyRelative("departureMode").intValue == (int)CombatLocomotionDepartureMode.NextFootstep)
                        {
                            DrawEnum(rule.FindPropertyRelative("departureEvent"), "等待来源事件", new[] { "左脚落地", "左脚离地", "右脚落地", "右脚离地" });
                        }
                        if (rule.FindPropertyRelative("trigger").intValue == (int)CombatLocomotionTrigger.StateEnding) DrawEndingWindow(rule);
                        else DrawRange(rule, "useSourceWindow", "来源时间窗口（归一化）", "windowStart", "windowEnd");
                        DrawEnum(rule.FindPropertyRelative("unavailableMode"), "暂不可衔接时", Unavailable);
                        if (rule.FindPropertyRelative("unavailableMode").intValue == (int)CombatLocomotionUnavailableMode.Wait ||
                            rule.FindPropertyRelative("departureMode").intValue == (int)CombatLocomotionDepartureMode.NextFootstep)
                            Relative(rule, "maxWaitSeconds", "最长等待（秒）");
                        Relative(rule, "strategy", "公共策略");
                        var strategy = rule.FindPropertyRelative("strategy").objectReferenceValue as CombatLocomotionTransitionStrategy;
                        var overrideProperty = rule.FindPropertyRelative("overrideStrategy"); bool wasOverride = overrideProperty.boolValue;
                        if (strategy)
                        {
                            Relative(rule, "overrideStrategy", "覆盖公共策略");
                            if (!wasOverride && overrideProperty.boolValue) WriteSettings(rule.FindPropertyRelative("settings"), strategy.settings ?? new CombatLocomotionTransitionSettings());
                        }
                        if (strategy && !overrideProperty.boolValue)
                        {
                            var shared = new SerializedObject(strategy); shared.Update();
                            using (new EditorGUI.DisabledScope(true)) DrawSettings(shared.FindProperty("settings"), sameState);
                            if (GUILayout.Button("定位公共策略")) Selection.activeObject = strategy;
                        }
                        else DrawSettings(rule.FindPropertyRelative("settings"), sameState);
                    }
                }
            if (GUILayout.Button("添加移动衔接规则"))
            {
                serialized.ApplyModifiedProperties(); Undo.RecordObject(profile, "添加移动衔接规则");
                var states = profile.states?.Where(value => value != null).ToList() ?? new List<CombatLocomotionStateBinding>();
                var source = states.FirstOrDefault(); var target = states.Skip(1).FirstOrDefault();
                profile.transitions ??= new List<CombatLocomotionTransitionRule>();
                profile.transitions.Add(new CombatLocomotionTransitionRule { sourceId = source?.id, targetId = target?.id, trigger = CombatLocomotionTrigger.MovementInput, inputRequirement = CombatLocomotionInputRequirement.Moving });
                EditorUtility.SetDirty(profile); serialized.Update();
            }
        }

        internal static void DrawActionDestination(SerializedProperty rule, CombatLocomotionProfile profile)
        {
            CombatAbilityGUI.DrawActionReference(rule.FindPropertyRelative("requestedActionId"), profile.actionSet, "执行动作");
            Relative(rule, "actionBlendSeconds", "动作混合（秒）");
        }

        public static void DrawSettings(SerializedProperty settings, bool sameState = false)
        {
            if (settings == null) return;
            DrawEnum(settings.FindPropertyRelative("mode"), "起播方式", Modes);
            if (!sameState) Relative(settings, "blendSeconds", "姿态混合（秒）");
            if (settings.FindPropertyRelative("mode").intValue == (int)CombatLocomotionTransitionMode.FixedStart)
            { Relative(settings, "targetStartTime", "目标素材起点（秒）"); return; }
            if (!sameState) Relative(settings, "synchronizeRate", "混合期速度协调");
            Relative(settings, "useTargetAnchor", "指定目标脚步区间");
            if (settings.FindPropertyRelative("useTargetAnchor").boolValue)
            {
                DrawEnum(settings.FindPropertyRelative("anchorFoot"), "匹配脚", Feet);
                Relative(settings, "targetAnchorTime", "区间内素材时间（秒）");
            }
        }

        static void DrawTrigger(SerializedProperty rule, CombatLocomotionProfile profile)
        {
            var trigger = rule.FindPropertyRelative("trigger"); int previous = trigger.intValue;
            const int firstTrigger = (int)CombatLocomotionTrigger.MovementInput;
            EditorGUI.BeginChangeCheck();
            int triggerIndex = previous - firstTrigger;
            int selectedTrigger = EditorGUILayout.Popup(new GUIContent("触发方式", Tooltip("触发方式")),
                triggerIndex >= 0 && triggerIndex < CombatFootstepWindow.TriggerNames.Length ? triggerIndex : -1, CombatFootstepWindow.TriggerNames);
            if (EditorGUI.EndChangeCheck()) trigger.intValue = selectedTrigger + firstTrigger;
            if (previous == (int)CombatLocomotionTrigger.StateEnding && trigger.intValue != previous &&
                rule.FindPropertyRelative("useSourceWindow").boolValue && rule.FindPropertyRelative("windowStart").floatValue == 1 && rule.FindPropertyRelative("windowEnd").floatValue == 1)
                rule.FindPropertyRelative("useSourceWindow").boolValue = false;
            if (previous != trigger.intValue && (trigger.intValue == (int)CombatLocomotionTrigger.MovementInput || trigger.intValue == (int)CombatLocomotionTrigger.StateDuration)) rule.FindPropertyRelative("inputRequirement").intValue = (int)CombatLocomotionInputRequirement.Moving;
            if (previous != trigger.intValue && trigger.intValue == (int)CombatLocomotionTrigger.MovementStopped) rule.FindPropertyRelative("inputRequirement").intValue = (int)CombatLocomotionInputRequirement.Stationary;
            bool interrupted = trigger.intValue == (int)CombatLocomotionTrigger.ActionMovementInterrupted;
            if (previous != trigger.intValue && interrupted) rule.FindPropertyRelative("inputRequirement").intValue = (int)CombatLocomotionInputRequirement.Moving;
            if (trigger.intValue == (int)CombatLocomotionTrigger.StateEnding && previous != trigger.intValue && !rule.FindPropertyRelative("useSourceWindow").boolValue)
            { rule.FindPropertyRelative("useSourceWindow").boolValue = true; rule.FindPropertyRelative("windowStart").floatValue = 1; rule.FindPropertyRelative("windowEnd").floatValue = 1; rule.FindPropertyRelative("unavailableMode").intValue = (int)CombatLocomotionUnavailableMode.Wait; }
            if (trigger.intValue == (int)CombatLocomotionTrigger.StateEnding)
            {
                float percent = rule.FindPropertyRelative("windowStart").floatValue * 100;
                float edited = EditorGUILayout.DelayedFloatField(new GUIContent(EndingProgressLabel, Tooltip(EndingProgressLabel)), percent);
                if (edited != percent && CombatValidation.Finite(edited)) WriteEndingProgress(rule, Mathf.Clamp01(edited / 100));
            }
            if (trigger.intValue == (int)CombatLocomotionTrigger.StateDuration) Relative(rule, "minimumSourceStateSeconds", "来源状态持续（秒）");
            if (trigger.intValue != (int)CombatLocomotionTrigger.MovementInput && trigger.intValue != (int)CombatLocomotionTrigger.MovementStopped && !interrupted)
                DrawEnum(rule.FindPropertyRelative("inputRequirement"), "移动输入要求", CombatFootstepWindow.InputNames);
            if (!CombatLocomotionRules.IsActionTrigger((CombatLocomotionTrigger)trigger.intValue)) return;
            var selected = rule.FindPropertyRelative("completedActionIds");
            if (!profile.actionSet) { EditorGUILayout.HelpBox("请先指定关联战斗动作集，再选择触发规则的动作。", MessageType.Info); return; }
            EditorGUILayout.LabelField(interrupted ? "哪些战斗动作被移动打断时触发" : "哪些战斗动作结束后触发", EditorStyles.boldLabel);
            foreach (var action in profile.actionSet.actions ?? new List<CombatAction>())
            {
                if (action == null) continue;
                int index = -1; for (int i = 0; i < selected.arraySize; i++) if (selected.GetArrayElementAtIndex(i).stringValue == action.id) { index = i; break; }
                bool enabled = EditorGUILayout.ToggleLeft(action.displayName, index >= 0);
                if (enabled && index < 0) { int added = selected.arraySize; selected.InsertArrayElementAtIndex(added); selected.GetArrayElementAtIndex(added).stringValue = action.id; }
                else if (!enabled && index >= 0) selected.DeleteArrayElementAtIndex(index);
            }
        }

        static void WriteEndingProgress(SerializedProperty rule, float progress)
        {
            rule.FindPropertyRelative("useSourceWindow").boolValue = true;
            rule.FindPropertyRelative("windowStart").floatValue = progress;
            var end = rule.FindPropertyRelative("windowEnd");
            end.floatValue = EndingWindowEnd(progress, end.floatValue);
        }

        static void DrawEndingWindow(SerializedProperty rule)
        {
            var end = rule.FindPropertyRelative("windowEnd");
            float percent = end.floatValue * 100;
            float edited = EditorGUILayout.DelayedFloatField(new GUIContent(EndingWindowEndLabel, Tooltip(EndingWindowEndLabel)), percent);
            if (edited != percent && CombatValidation.Finite(edited)) end.floatValue = EndingWindowEnd(rule.FindPropertyRelative("windowStart").floatValue, edited / 100);
        }

        static void WriteSettings(SerializedProperty property, CombatLocomotionTransitionSettings settings)
        {
            property.FindPropertyRelative("mode").intValue = (int)settings.mode;
            property.FindPropertyRelative("blendSeconds").floatValue = settings.blendSeconds;
            property.FindPropertyRelative("synchronizeRate").boolValue = settings.synchronizeRate;
            property.FindPropertyRelative("useTargetAnchor").boolValue = settings.useTargetAnchor;
            property.FindPropertyRelative("anchorFoot").intValue = (int)settings.anchorFoot;
            property.FindPropertyRelative("targetAnchorTime").floatValue = settings.targetAnchorTime;
            property.FindPropertyRelative("targetStartTime").floatValue = settings.targetStartTime;
        }

        static void DrawRange(SerializedProperty parent, string toggleName, string label, string minimum, string maximum)
        {
            Relative(parent, toggleName, label); if (!parent.FindPropertyRelative(toggleName).boolValue) return;
            Relative(parent, minimum, "最小值／开始"); Relative(parent, maximum, "最大值／结束");
        }
        static void DrawEnum(SerializedProperty property, string label, string[] labels)
        { property.intValue = EditorGUILayout.Popup(new GUIContent(label, Tooltip(label)), Mathf.Clamp(property.intValue, 0, labels.Length - 1), labels); }
        static void Relative(SerializedProperty parent, string property, string label) => EditorGUILayout.PropertyField(parent.FindPropertyRelative(property), new GUIContent(label, Tooltip(label)));
        static void DrawState(SerializedProperty property, string label, CombatLocomotionProfile profile)
        {
            var names = new List<string> { "未指定" }; var ids = new List<string> { "" };
            foreach (var state in profile.states ?? new List<CombatLocomotionStateBinding>())
                if (state != null) { ids.Add(state.id); names.Add(state.displayName + " · " + state.stateFullPath); }
            if (!ids.Contains(property.stringValue)) { ids.Add(property.stringValue); names.Add("缺失状态：" + property.stringValue); }
            property.stringValue = ids[EditorGUILayout.Popup(label, Mathf.Max(0, ids.IndexOf(property.stringValue)), names.ToArray())];
        }
    }
}
