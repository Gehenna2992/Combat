using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public static class CombatInterruptGUI
    {
        static readonly string[] defenseRequirementNames = { "不限", "格挡成功", "弹反成功" };
        static readonly string[] hitRequirementNames = { "不限", "有效命中", "挥空", "被格挡", "被弹反", "被闪避", "被完美闪避", "造成破防" };

        internal static string DefenseRequirementName(CombatInterruptDefenseRequirement requirement)
            => Enum.IsDefined(typeof(CombatInterruptDefenseRequirement), requirement)
                ? defenseRequirementNames[(int)requirement] : "未知防守结果";

        internal static string HitRequirementName(CombatInterruptHitRequirement requirement)
            => Enum.IsDefined(typeof(CombatInterruptHitRequirement), requirement)
                ? hitRequirementNames[(int)requirement] : "未知命中结果";

        public static List<CombatAction> Choices(CombatActionSet set, string filter = "")
            => ChineseInspector.CollectActionReferenceChoices(null, set)
                .Where(action => ChineseInspector.MatchesReferenceSearch(
                    string.Join(" ", action.displayName, action.aliases, action.module, action.id), filter)).ToList();

        public static bool TrySetAction(CombatActionSet set, string ownerId, string windowId, string actionId, bool enabled)
        {
            if (!set || string.IsNullOrWhiteSpace(actionId)) return false;
            int owner = set.actions?.FindIndex(action => action != null && action.id == ownerId) ?? -1;
            if (owner < 0) return false;
            int index = set.actions[owner].interruptWindows?.FindIndex(window => window != null && window.id == windowId) ?? -1;
            if (index < 0 || enabled && !Choices(set).Any(action => action.id == actionId)) return false;
            var serialized = new SerializedObject(set);
            var list = serialized.FindProperty("actions").GetArrayElementAtIndex(owner)
                .FindPropertyRelative("interruptWindows").GetArrayElementAtIndex(index).FindPropertyRelative("actionIds");
            bool contains = false;
            for (int i = 0; i < list.arraySize; i++) contains |= list.GetArrayElementAtIndex(i).stringValue == actionId;
            if (contains == enabled) return false;
            Undo.SetCurrentGroupName("修改允许打断的动作");
            if (enabled) list.GetArrayElementAtIndex(list.arraySize++).stringValue = actionId;
            else for (int i = list.arraySize - 1; i >= 0; i--)
                if (list.GetArrayElementAtIndex(i).stringValue == actionId) list.DeleteArrayElementAtIndex(i);
            if (!serialized.ApplyModifiedProperties()) return false;
            EditorUtility.SetDirty(set); ChineseInspector.NotifyReferenceChanged(set); return true;
        }

        static string OwnerId(SerializedProperty window)
        {
            int separator = window.propertyPath.IndexOf(".interruptWindows.", StringComparison.Ordinal);
            return separator < 0 ? null : window.serializedObject.FindProperty(window.propertyPath.Substring(0, separator) + ".id")?.stringValue;
        }

        public static string InputDescription(CombatActionSet set, string actionId)
        {
            var labels = EntryBindings(set, actionId).Select(binding =>
                (binding.module ? binding.module.displayName + "（当前模组时可用）" : "公共入口") + "：" + binding.entry.displayName).Distinct().ToList();
            return labels.Count > 0 ? string.Join("；", labels) : "暂无输入入口，可由技能或逻辑请求打断；按键触发需先配置公共／模组输入入口。";
        }

        internal static IEnumerable<(ActionTransition entry, CombatModule module)> EntryBindings(CombatActionSet set, string actionId)
        {
            foreach (var entry in set?.idleTransitions ?? Enumerable.Empty<ActionTransition>())
                if (entry != null && entry.targetId == actionId) yield return (entry, null);
            foreach (var module in set?.modules ?? Enumerable.Empty<CombatModule>())
                if (module)
                    foreach (var entry in module.entryTransitions ?? Enumerable.Empty<ActionTransition>())
                        if (entry != null && entry.targetId == actionId) yield return (entry, module);
        }

        public static void DrawWindow(SerializedProperty window, CombatActionSet set, bool timing)
        {
            ChineseInspector.Draw(window.FindPropertyRelative("displayName"), set);
            if (timing) { ChineseInspector.Draw(window.FindPropertyRelative("start"), set); ChineseInspector.Draw(window.FindPropertyRelative("end"), set); }
            var defenseRequirement = window.FindPropertyRelative("defenseRequirement");
            defenseRequirement.enumValueIndex = EditorGUILayout.Popup(new GUIContent("本次防守结果",
                "本次动作中出现选中的防守结果后，执行段内才允许打断。每次进入动作重新记录。"),
                defenseRequirement.enumValueIndex, defenseRequirementNames);
            var hitRequirement = window.FindPropertyRelative("hitRequirement");
            hitRequirement.enumValueIndex = EditorGUILayout.Popup(new GUIContent("本次命中结果",
                "检查本次动作打出的攻击。有效命中包含普通命中与破防。挥空在所有命中窗口结束后且没有攻击接触结果时成立。防守与命中条件同时设置时，两项都需满足。"),
                hitRequirement.enumValueIndex, hitRequirementNames);
            EditorGUILayout.Space(4);
            EditorGUILayout.LabelField("允许的打断来源", EditorStyles.boldLabel);
            using (new CombatInspectorIndentScope())
            {
                var movement = window.FindPropertyRelative("allowMovement");
                EditorGUILayout.PropertyField(window.FindPropertyRelative("allowRoleSwitch"),new GUIContent("允许换人","在此时间范围内允许普通队伍换人；换入成员的入场动作由队伍配置指定"));
                movement.boolValue = EditorGUILayout.ToggleLeft(new GUIContent("普通移动（WASD／摇杆）", "窗口内有方向输入时，从当前动作衔接到移动。每个打断窗口可指定自己的衔接。"), movement.boolValue, new GUIStyle(EditorStyles.label) { wordWrap = true }, GUILayout.MinHeight(25));
                string ownerId = OwnerId(window);
                if (movement.boolValue && set && !string.IsNullOrEmpty(ownerId))
                    DrawMovementExit(window, set, ownerId);
                EditorGUILayout.PropertyField(window.FindPropertyRelative("blendSeconds"), new GUIContent("姿态混合（秒）",
                    "当前动作淡出到目标姿态的时间，0 秒立即切换。直接衔接移动与本窗口允许的动作打断共用此值。沿用移动规则时，移动状态间的混合时长由对应规则决定。"));
                EditorGUILayout.Space(4); EditorGUILayout.LabelField("允许打断的动作（可多选）", EditorStyles.miniBoldLabel);
                var list = window.FindPropertyRelative("actionIds");
                string windowId = window.FindPropertyRelative("id").stringValue;
                var choices = Choices(set);
                for (int i = 0; i < list.arraySize; i++)
                {
                    string id = list.GetArrayElementAtIndex(i).stringValue;
                    var target = choices.Find(action => action.id == id);
                    bool remove;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField(new GUIContent(target?.displayName ?? "已缺失动作", target == null ? id : InputDescription(set,id)+"\n"+target.aliases), EditorStyles.wordWrappedLabel);
                        remove = GUILayout.Button("移除", GUILayout.Width(42));
                    }
                    if (remove)
                    {
                        window.serializedObject.ApplyModifiedProperties(); TrySetAction(set, ownerId, windowId, id, false);
                        window.serializedObject.Update(); return;
                    }
                    if(target==null)
                        EditorGUILayout.LabelField("此动作引用已失效，请移除或重新选择。",EditorStyles.wordWrappedMiniLabel);
                }
                if (list.arraySize == 0) EditorGUILayout.LabelField("尚未选择动作。可将闪避、大招及其他动作加入同一个窗口。", EditorStyles.wordWrappedMiniLabel);
                var picker = new GUIContent("选择允许打断的动作…", "所选动作沿用已有输入入口与条件。悬停动作名可查看输入入口。");
                var rect = GUILayoutUtility.GetRect(picker, EditorStyles.miniButton, GUILayout.Height(22));
                if (GUI.Button(rect, picker, EditorStyles.miniButton))
                {
                    if (window.serializedObject.ApplyModifiedProperties()) ChineseInspector.NotifyReferenceChanged(set);
                    PopupWindow.Show(rect, new ActionPicker(set, ownerId, windowId));
                }
            }
            EditorGUILayout.Space(6); CombatPreInputGUI.Draw(window);
            EditorGUILayout.Space(6);
            using (new CombatInspectorIndentScope())
            {
                var priority=window.FindPropertyRelative("priority");
                priority.isExpanded=EditorGUILayout.Foldout(priority.isExpanded,new GUIContent("高级：竞争优先级（"+priority.intValue+"）","窗口优先级参与和动作跳转的竞争；同级时动作输入优先于普通移动。"),true);
                if(priority.isExpanded)
                    using(new CombatInspectorIndentScope())ChineseInspector.Draw(priority,set);
            }
        }

        static void DrawMovementExit(SerializedProperty window, CombatActionSet set, string actionId)
        {
            var profile = set.locomotionProfile;
            using (new CombatInspectorIndentScope())
            {
                if (!profile || MovementRuleStates(profile).Count == 0 || profile.control?.enabled != true)
                {
                    var label = !profile ? "绑定移动衔接…" : "打开移动衔接设置…";
                    if (GUILayout.Button(new GUIContent(label, "指定待机状态并启用自动移动衔接后，即可在打断窗口配置目标。"), EditorStyles.miniButton))
                    {
                        if (window.serializedObject.ApplyModifiedProperties()) ChineseInspector.NotifyReferenceChanged(set);
                        EditorApplication.delayCall += () =>
                        {
                            if (profile) CombatWorkbench.OpenLocomotion(profile);
                            else if (set) CombatConfigurationWindow.Open(set);
                        };
                    }
                    return;
                }

                var exit = window.FindPropertyRelative("movementExit");
                var targetId = exit.FindPropertyRelative("targetStateId");
                var states = MovementRuleStates(profile);
                int previous = states.FindIndex(state => state.id == targetId.stringValue);
                var targetNames = new List<string> { "沿用移动规则" };
                targetNames.AddRange(states.Select(state => state.displayName + " · " + state.stateFullPath));
                if (previous < 0 && !string.IsNullOrEmpty(targetId.stringValue))
                {
                    previous = targetNames.Count - 1;
                    targetNames.Add("目标状态已缺失");
                }
                int index = EditorGUILayout.Popup(new GUIContent("衔接到", "此窗口从当前战斗动画切到所选移动状态。"), previous + 1, targetNames.ToArray());
                if (index != previous + 1)
                {
                    targetId.stringValue = index == 0 ? "" : states[index - 1].id;
                    exit.FindPropertyRelative("targetFootstepId").stringValue = "";
                    exit.FindPropertyRelative("targetStartTime").floatValue = 0;
                }
                if (index == 0) { DrawExistingMovementRules(profile, actionId); return; }
                if (index > states.Count) return;

                var material = states[index - 1].footstepProfile;
                var mode = exit.FindPropertyRelative("startMode");
                mode.intValue = EditorGUILayout.Popup(new GUIContent("起播方式"), mode.intValue, new[] { "指定目标时间", "指定落地标记" });
                if (mode.intValue == (int)CombatMovementInterruptStartMode.Footstep)
                    DrawLandingMarker(exit.FindPropertyRelative("targetFootstepId"), profile.footstepSet, material);
                else
                {
                    var time = exit.FindPropertyRelative("targetStartTime");
                    time.floatValue = Mathf.Clamp(EditorGUILayout.DelayedFloatField(new GUIContent("目标素材时间（秒）"), time.floatValue), 0, material ? material.Duration : 0);
                }

                var speedMode = exit.FindPropertyRelative("speedMode");
                speedMode.intValue = EditorGUILayout.Popup(new GUIContent("起步控制速度", "用于移动速度条件。使用手动速度时也参与位移计算。"),
                    speedMode.intValue, new[] { "继承动作前速度", "指定速度" });
                if (speedMode.intValue == (int)CombatMovementInterruptSpeedMode.Specified)
                {
                    var speed = exit.FindPropertyRelative("entrySpeed");
                    speed.floatValue = Mathf.Max(0, EditorGUILayout.DelayedFloatField(new GUIContent("速度（米／秒）"), speed.floatValue));
                }
            }
        }

        static void DrawLandingMarker(SerializedProperty markerId, CombatFootstepSet set, CombatFootstepProfile material)
        {
            var markers = material?.markers?.Where(marker => marker != null &&
                (marker.kind == CombatFootstepEvent.LeftDown || marker.kind == CombatFootstepEvent.RightDown))
                .OrderBy(marker => marker.time).ToList() ?? new List<CombatFootstepMarker>();
            var names = new List<string> { string.IsNullOrEmpty(markerId.stringValue) ? "选择落地标记" : "落地标记已缺失" };
            names.AddRange(markers.Select(marker => (marker.kind == CombatFootstepEvent.LeftDown ? "左脚落地" : "右脚落地") + $" · {marker.time:0.###} 秒"));
            int previous = markers.FindIndex(marker => marker.id == markerId.stringValue) + 1;
            int index = EditorGUILayout.Popup(new GUIContent("目标落地标记"), previous, names.ToArray());
            if (index != previous) markerId.stringValue = index == 0 ? "" : markers[index - 1].id;
            if (markers.Count == 0 && set && set.Contains(material) && GUILayout.Button("编辑目标脚步标记…", EditorStyles.miniButton))
                EditorApplication.delayCall += () => { if (set && set.Contains(material)) CombatWorkbench.OpenFootstepSet(set, material); };
        }

        static void DrawExistingMovementRules(CombatLocomotionProfile profile, string actionId)
        {
            var rules = profile.transitions?.Where(rule => rule != null &&
                rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted &&
                rule.completedActionIds?.Contains(actionId) == true).ToList();
            if (rules == null || rules.Count == 0) return;
            var label = new GUIContent("查看已有衔接…", "查看按底层移动状态匹配的既有规则。");
            var rect = GUILayoutUtility.GetRect(label, EditorStyles.miniButton);
            if (!GUI.Button(rect, label, EditorStyles.miniButton)) return;
            var menu = new GenericMenu { allowDuplicateNames = true };
            foreach (var rule in rules)
            {
                string id = rule.id;
                menu.AddItem(new GUIContent(MovementRuleLabel(profile, rule).Replace('/', '／')), false,
                    () => CombatWorkbench.OpenLocomotionRule(profile, id));
            }
            menu.DropDown(rect);
        }

        static string MovementRuleLabel(CombatLocomotionProfile profile, CombatLocomotionTransitionRule rule)
        {
            string source = profile.Find(rule.sourceId)?.displayName ?? "缺失状态";
            string target = profile.Find(rule.targetId)?.displayName ?? "缺失状态";
            var settings = rule.EffectiveSettings;
            string start = settings?.mode == CombatLocomotionTransitionMode.FixedStart ? $"{settings.targetStartTime:0.###} 秒起播" : "左右脚阶段同步";
            return $"{(rule.enabled ? "" : "（停用）")}{source} → {target} · {start}";
        }

        static List<CombatLocomotionStateBinding> MovementRuleStates(CombatLocomotionProfile profile)
        {
            var states = profile.states ?? new List<CombatLocomotionStateBinding>();
            var idle = states.FindAll(state => state != null && state.role == CombatLocomotionStateRole.Idle);
            if (idle.Count != 1 || string.IsNullOrWhiteSpace(idle[0].id)) return new List<CombatLocomotionStateBinding>();
            return states.FindAll(state => state != null && state.layer == idle[0].layer && !string.IsNullOrWhiteSpace(state.id));
        }

        sealed class ActionPicker : PopupWindowContent
        {
            readonly CombatActionSet set; readonly string ownerId, windowId;
            string filter = ""; Vector2 scroll; bool focus = true;
            public ActionPicker(CombatActionSet set, string ownerId, string windowId) { this.set = set; this.ownerId = ownerId; this.windowId = windowId; }
            public override Vector2 GetWindowSize() => new Vector2(420, 360);
            public override void OnGUI(Rect rect)
            {
                var owner = set ? set.actions?.Find(action => action != null && action.id == ownerId) : null;
                var window = owner?.interruptWindows?.Find(item => item != null && item.id == windowId);
                if (window == null) { editorWindow.Close(); return; }
                if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape) { editorWindow.Close(); Event.current.Use(); return; }
                float labelWidth=EditorGUIUtility.labelWidth;EditorGUIUtility.labelWidth=38;
                GUI.SetNextControlName("打断动作搜索"); filter = EditorGUILayout.TextField("搜索", filter);EditorGUIUtility.labelWidth=labelWidth;
                if (focus && Event.current.type == EventType.Repaint) { EditorGUI.FocusTextInControl("打断动作搜索"); focus = false; }
                EditorGUILayout.LabelField("按中文名称、英文别名搜索；勾选多个动作。", EditorStyles.wordWrappedMiniLabel);
                scroll = EditorGUILayout.BeginScrollView(scroll);
                var choices = Choices(set, filter);
                foreach (var action in choices)
                {
                    bool selected = window.actionIds?.Contains(action.id) == true;
                    bool next = EditorGUILayout.ToggleLeft(new GUIContent(action.displayName + "（" + action.module + "）", InputDescription(set, action.id) + "\n" + action.aliases), selected);
                    if (next != selected) TrySetAction(set, ownerId, windowId, action.id, next);
                }
                if (choices.Count == 0) EditorGUILayout.LabelField("没有匹配的动作。", EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.EndScrollView();
                EditorGUILayout.LabelField("已选 " + (window.actionIds?.Count ?? 0) + " 个动作", EditorStyles.miniLabel);
                if (GUILayout.Button("完成")) editorWindow.Close();
            }
        }
    }
}
