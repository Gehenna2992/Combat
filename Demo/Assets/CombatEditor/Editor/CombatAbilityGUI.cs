using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public static class CombatAbilityGUI
    {
        static void Field(SerializedProperty parent, string name, string label = null, string tooltip = null)
        {
            var property = parent.FindPropertyRelative(name); if (property == null) return;
            if (label == null) ChineseInspector.Draw(property);
            else EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip ?? label), false);
        }
        static void Section(string title, Action draw)
        {
            EditorGUILayout.Space(7);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
                using (new CombatInspectorIndentScope()) draw();
            }
        }
        public static void DrawIdentity(SerializedProperty item)
        {
            Field(item, "displayName"); Field(item, "aliases");
            var id = item.FindPropertyRelative("id");
            id.isExpanded = EditorGUILayout.Foldout(id.isExpanded, "稳定标识与引用", true);
            if (id.isExpanded)
            {
                using (new CombatInspectorIndentScope())
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.PropertyField(id, new GUIContent("稳定标识", "内部引用使用该标识；改中文名称和别名不会破坏引用"));
            }
        }
        public static void DrawAttribute(SerializedProperty item, Action<string> onField = null)
        {
            Section("初始数值与取值范围", () =>
            {
                foreach (string name in new[] { "defaultValue", "minimum", "maximum" })
                {
                    Field(item, name);
                    onField?.Invoke(name);
                }
            });
            string hint = item.FindPropertyRelative("id").stringValue switch
            {
                CombatAttributeKeys.MaximumPoise => "有受击响应配置时，使用该配置的基础韧性。Buff 修改有效上限，已承受的削韧会保留。",
                CombatAttributeKeys.DamageMultiplier => "玩家与敌人造成伤害时均读取此倍率。给攻击方施加“乘以 1.2”的 Buff，即可使其造成的伤害提高 20%。",
                CombatAttributeKeys.DamageTakenMultiplier => "玩家与敌人承受伤害时均读取此倍率。可用于减伤与易伤。",
                _ => "瞬时和周期属性变化直接修改余额。"
            };
            EditorGUILayout.LabelField(hint, EditorStyles.wordWrappedMiniLabel);
        }
        public static void DrawStateRule(SerializedProperty item, CombatAbilityLibrary library, CombatActionSet set = null, Action<string> onField = null)
        {
            EditorGUILayout.PropertyField(item.FindPropertyRelative("enabled"), new GUIContent("启用规则"));
            Section("何时执行", () =>
            {
                EditorGUILayout.LabelField("全部条件从不满足变为满足时执行一次；持续满足不会每帧重复执行。", EditorStyles.wordWrappedMiniLabel);
                DrawStateConditions(item.FindPropertyRelative("conditions"), library);
                EditorGUILayout.PropertyField(item.FindPropertyRelative("fireOnInitialMatch"), new GUIContent("初始已满足时也执行", "角色状态初始化后，如果已满足条件，在首次状态更新时执行一次"));
                Field(item, "cooldown", "再次触发间隔（秒）", "两次触发的最短间隔；间隔内重新满足的条件保持成立时，在间隔结束后执行；条件回落则取消");
                onField?.Invoke("cooldown");
            });
            Section("执行结果", () =>
            {
                DrawAttributeChanges(item.FindPropertyRelative("attributeChanges"), library, true);
                DrawEffectApplications(item.FindPropertyRelative("applications"), library, true);
                DrawOpportunities(item.FindPropertyRelative("opportunities"), library, set);
                if (GUILayout.Button("添加结果 ▾")) ShowStateResultMenu(item);
                EditorGUILayout.LabelField("状态规则作用于持有此库的角色。攻击对敌人的影响在动作的命中结果中配置。", EditorStyles.wordWrappedMiniLabel);
            });
        }
        static void DrawStateConditions(SerializedProperty array, CombatAbilityLibrary library)
        {
            if (array.arraySize == 0) EditorGUILayout.LabelField("至少添加一个条件；需要初始执行一次时，可使用固定条件并勾选初始执行。", EditorStyles.wordWrappedMiniLabel);
            var kinds = new[] { CombatConditionKind.Attribute, CombatConditionKind.Tag, CombatConditionKind.Effect, CombatConditionKind.EffectStacks, CombatConditionKind.Always };
            var labels = new[] { "属性比较", "标签判断", "Buff 判断", "Buff 层数", "固定条件" };
            for (int i = 0; i < array.arraySize; i++)
            {
                var condition = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("条件 " + (i + 1), array, i)) break;
                    var kind = condition.FindPropertyRelative("kind");
                    int index = Array.IndexOf(kinds, (CombatConditionKind)kind.intValue);
                    var choices = index < 0 ? new[] { "属性比较", "标签判断", "Buff 判断", "Buff 层数", "固定条件", "无效类型，请重新选择" } : labels;
                    EditorGUI.BeginChangeCheck(); index = EditorGUILayout.Popup("条件类型", index < 0 ? kinds.Length : index, choices);
                    if (EditorGUI.EndChangeCheck() && index < kinds.Length) kind.intValue = (int)kinds[index];
                    var subject = condition.FindPropertyRelative("subject");
                    EditorGUILayout.LabelField("条件对象", subject.intValue == (int)CombatConditionSubject.Self ? "自身" : "无效：状态规则只能检查自身");
                    if (subject.intValue != (int)CombatConditionSubject.Self && GUILayout.Button("将条件对象改为自身")) subject.intValue = (int)CombatConditionSubject.Self;
                    switch ((CombatConditionKind)kind.intValue)
                    {
                        case CombatConditionKind.Attribute:
                            DrawAttributeReference(condition.FindPropertyRelative("key"), library, "比较属性"); Field(condition, "comparison"); Field(condition, "value"); break;
                        case CombatConditionKind.Tag: Field(condition, "key", "标签标识"); break;
                        case CombatConditionKind.Effect: DrawEffectReference(condition.FindPropertyRelative("key"), library, "持有的 Buff"); break;
                        case CombatConditionKind.EffectStacks:
                            DrawEffectReference(condition.FindPropertyRelative("key"), library, "比较层数的 Buff");
                            Field(condition, "comparison"); Field(condition, "value", "层数"); break;
                    }
                    Field(condition, "expected", "要求判断成立", "勾选要求判断成立；取消则要求判断不成立");
                }
            }
            if (GUILayout.Button("＋ 添加条件"))
            {
                var condition = array.GetArrayElementAtIndex(array.arraySize++);
                condition.FindPropertyRelative("kind").intValue = (int)CombatConditionKind.Attribute;
                condition.FindPropertyRelative("subject").intValue = (int)CombatConditionSubject.Self;
                condition.FindPropertyRelative("key").stringValue = "";
                condition.FindPropertyRelative("comparison").intValue = (int)CombatAttributeComparison.GreaterOrEqual;
                condition.FindPropertyRelative("value").floatValue = 0;
                condition.FindPropertyRelative("expected").boolValue = true;
            }
        }
        static void ShowStateResultMenu(SerializedProperty rule)
        {
            var owner = rule.serializedObject.targetObject as CombatAbilityLibrary;
            string id = rule.FindPropertyRelative("id").stringValue;
            rule.serializedObject.ApplyModifiedProperties();
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("修改属性"), false, () => Add("attributeChanges"));
            AddBuffResultMenu(menu, operation => Add("applications", operation));
            menu.AddItem(new GUIContent("开放动作机会"), false, () => Add("opportunities"));
            menu.ShowAsContext();
            void Add(string collection, CombatBuffCueResult operation = CombatBuffCueResult.Apply)
            {
                if (!owner) return;
                var serialized = new SerializedObject(owner); serialized.Update();
                int index = owner.stateRules?.FindIndex(value => value != null && value.id == id) ?? -1;
                if (index < 0) return;
                var resolved = serialized.FindProperty("stateRules").GetArrayElementAtIndex(index).FindPropertyRelative(collection); if (resolved == null) return;
                if (collection == "attributeChanges") AddAttributeChange(resolved, CombatEffectTarget.Self);
                else if (collection == "applications") AddEffectApplication(resolved, CombatEffectTarget.Self, operation);
                else AddOpportunity(resolved);
                resolved.isExpanded = true;
                Undo.SetCurrentGroupName("添加状态规则结果"); serialized.ApplyModifiedProperties();
                EditorUtility.SetDirty(owner); ChineseInspector.NotifyReferenceChanged(owner);
            }
        }
        public static void AddAttributeChange(SerializedProperty array, CombatEffectTarget target)
        {
            var item = array.GetArrayElementAtIndex(array.arraySize++);
            item.FindPropertyRelative("target").intValue = (int)target;
            item.FindPropertyRelative("attributeId").stringValue = "";
            item.FindPropertyRelative("operation").intValue = (int)CombatAttributeOperation.Add;
            item.FindPropertyRelative("magnitude").floatValue = 0;
            item.isExpanded = true; array.isExpanded = true;
        }
        static readonly string[] BuffOperationLabels = { "施加 Buff", "减少 Buff 层数", "移除 Buff（全部层数）" };
        internal static void AddBuffResultMenu(GenericMenu menu, Action<CombatBuffCueResult> add)
        {
            foreach (CombatBuffCueResult operation in Enum.GetValues(typeof(CombatBuffCueResult)))
                menu.AddItem(new GUIContent(BuffOperationLabels[(int)operation]), false, () => add(operation));
        }
        internal static CombatBuffCueResult DrawBuffOperation(SerializedProperty operation)
        {
            int selected = EditorGUILayout.Popup("Buff 操作", operation.intValue, BuffOperationLabels);
            if (selected >= 0 && selected < BuffOperationLabels.Length && selected != operation.intValue)
                operation.intValue = selected;
            return (CombatBuffCueResult)operation.intValue;
        }
        public static void AddEffectApplication(SerializedProperty array, CombatEffectTarget target,
            CombatBuffCueResult operation = CombatBuffCueResult.Apply)
        {
            var item = array.GetArrayElementAtIndex(array.arraySize++);
            item.FindPropertyRelative("target").intValue = (int)target;
            item.FindPropertyRelative("buffOperation").intValue = (int)operation;
            item.FindPropertyRelative("effectId").stringValue = "";
            item.FindPropertyRelative("stackCount").intValue = 1;
            item.FindPropertyRelative("durationOverride").floatValue = 0;
            item.isExpanded = true; array.isExpanded = true;
        }
        public static void DrawAttributeChanges(SerializedProperty array, CombatAbilityLibrary library, bool selfOnly)
        {
            if (array == null || array.arraySize == 0) return;
            array.isExpanded = EditorGUILayout.Foldout(array.isExpanded, "修改属性（" + array.arraySize + "）", true);
            if (!array.isExpanded) return;
            using (new CombatInspectorIndentScope())
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("属性结果 " + (i + 1), array, i)) break;
                    DrawResultTarget(item.FindPropertyRelative("target"), selfOnly);
                    DrawAttributeReference(item.FindPropertyRelative("attributeId"), library);
                    Field(item, "operation");
                    int operation = item.FindPropertyRelative("operation").intValue;
                    Field(item, "magnitude", operation == (int)CombatAttributeOperation.Multiply ? "乘数（1 = 不变）" : operation == (int)CombatAttributeOperation.Override ? "设置为" : "增减值（负数 = 减少）");
                    EditorGUILayout.LabelField("直接修改基础数值；不会在规则结束后自动撤回。", EditorStyles.wordWrappedMiniLabel);
                }
            }
        }
        static void DrawResultTarget(SerializedProperty target, bool selfOnly)
        {
            if (!selfOnly) target.intValue = EditorGUILayout.Popup("作用对象", target.intValue, new[] { "自身", "本次接触敌人" });
            else
            {
                EditorGUILayout.LabelField("作用对象", target.intValue == (int)CombatEffectTarget.Self ? "自身" : "无效：此处只能影响自身");
                if (target.intValue != (int)CombatEffectTarget.Self && GUILayout.Button("将作用对象改为自身")) target.intValue = (int)CombatEffectTarget.Self;
            }
        }
        static readonly string[] BuffCueResultLabels = { "施加 Buff", "减少 Buff", "清空 Buff" };

        internal static CombatBuffCueResult ReadBuffCueResult(SerializedProperty cue)
        {
            var result = (CombatBuffCueResult)cue.FindPropertyRelative("triggerResult").intValue;
            return result == CombatBuffCueResult.Apply && cue.FindPropertyRelative("clearOnTrigger").boolValue
                ? CombatBuffCueResult.Clear : result;
        }

        internal static CombatBuffCueResult DrawBuffCueResult(SerializedProperty cue)
        {
            var result = ReadBuffCueResult(cue);
            int selected = EditorGUILayout.Popup("触发结果", (int)result, BuffCueResultLabels);
            if (selected >= 0 && selected < BuffCueResultLabels.Length && selected != (int)result)
            {
                cue.FindPropertyRelative("triggerResult").intValue = selected;
                cue.FindPropertyRelative("clearOnTrigger").boolValue = false;
                result = (CombatBuffCueResult)selected;
            }
            return result;
        }

        internal static string BuffCueOperationLabel(CombatBuffCueResult result) => result switch
        {
            CombatBuffCueResult.Reduce => "减少",
            CombatBuffCueResult.Clear => "清空",
            _ => "施加"
        };

        internal static void DrawStackCount(SerializedProperty property, bool reduce = false)
        {
            var label = reduce ? new GUIContent("减少层数", "单次触发减少的层数。扣至零时移除 Buff，剩余层数保留原持续时间。") :
                new GUIContent("施加层数", "单次触发施加的层数。最终层数受 Buff 定义的层数上限和重复施加方式影响。");
            var rect = EditorGUILayout.GetControlRect();
            using (var scope = new EditorGUI.PropertyScope(rect, label, property))
            {
                EditorGUI.BeginChangeCheck();
                int value = EditorGUI.IntField(rect, scope.content, Mathf.Max(1, property.intValue));
                if (EditorGUI.EndChangeCheck()) property.intValue = Mathf.Max(1, value);
            }
        }
        public static void DrawEffectApplications(SerializedProperty array, CombatAbilityLibrary library, bool selfOnly)
        {
            if (array == null || array.arraySize == 0) return;
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("Buff 结果 " + (i + 1), array, i)) break;
                    var operation = DrawBuffOperation(item.FindPropertyRelative("buffOperation"));
                    DrawResultTarget(item.FindPropertyRelative("target"), selfOnly);
                    DrawEffectReference(item.FindPropertyRelative("effectId"), library, "Buff 定义");
                    var effect = library?.FindEffect(item.FindPropertyRelative("effectId").stringValue);
                    var stacks = item.FindPropertyRelative("stackCount");
                    if (operation != CombatBuffCueResult.Apply)
                    {
                        if (effect?.durationMode == CombatEffectDurationMode.Instant)
                            EditorGUILayout.HelpBox("瞬时效果没有可以减少或移除的层数。", MessageType.Warning);
                        else if (operation == CombatBuffCueResult.Reduce)
                        {
                            DrawStackCount(stacks, true);
                            EditorGUILayout.LabelField("先扣最早施加的层数，减至零时移除。剩余层数保留原时长。", EditorStyles.wordWrappedMiniLabel);
                        }
                        else EditorGUILayout.LabelField("移除该对象身上所有来源的指定 Buff，其他 Buff 不受影响。", EditorStyles.wordWrappedMiniLabel);
                        continue;
                    }
                    var duration = item.FindPropertyRelative("durationOverride");
                    if (effect?.durationMode == CombatEffectDurationMode.Instant)
                    {
                        EditorGUILayout.LabelField("瞬时效果立即执行一次，不保留层数。", EditorStyles.wordWrappedMiniLabel);
                        if (duration.floatValue != 0 && GUILayout.Button("清除无效时长覆盖")) duration.floatValue = 0;
                    }
                    else
                    {
                        DrawStackCount(stacks);
                        if (effect != null && stacks.intValue > effect.maxStacks)
                            EditorGUILayout.HelpBox("该 Buff 每个来源最多 " + effect.maxStacks + " 层，超出的层数不会生效。", MessageType.Info);
                        if (effect?.stackPolicy == CombatEffectStackPolicy.Refresh)
                            EditorGUILayout.LabelField("同一来源重复施加时只刷新时长。若要逐次叠层，请在 Buff 定义中选择“增加层数并刷新时间”。", EditorStyles.wordWrappedMiniLabel);
                        bool custom = duration.floatValue != 0;
                        bool next = EditorGUILayout.Toggle("自定义持续时间", custom);
                        if (next != custom) duration.floatValue = next ? Mathf.Max(.01f, effect?.duration ?? 1) : 0;
                        if (next) Field(item, "durationOverride", "持续时间（秒）", "填正数覆盖默认时长，填 0 沿用 Buff 定义。");
                        else EditorGUILayout.LabelField("持续时间", effect == null ? "沿用 Buff 定义" : effect.durationMode == CombatEffectDurationMode.Infinite ? "直到移除" : effect.duration.ToString("0.###") + " 秒");
                    }
                }
            }
        }
        public static void AddOpportunity(SerializedProperty array)
        {
            var item = array.GetArrayElementAtIndex(array.arraySize++);
            item.FindPropertyRelative("id").stringValue = Guid.NewGuid().ToString("N");
            item.FindPropertyRelative("displayName").stringValue = "新动作机会";
            item.FindPropertyRelative("aliases").stringValue = "opportunity followup";
            item.FindPropertyRelative("duration").floatValue = 1.5f;
            item.FindPropertyRelative("executions").intValue = 1;
            item.FindPropertyRelative("eachChoiceOnce").boolValue = true;
            item.FindPropertyRelative("forceReleaseControl").boolValue = false;
            item.FindPropertyRelative("requireLivingTarget").boolValue = false;
            item.FindPropertyRelative("recipient").intValue = (int)CombatOpportunityRecipient.Self;
            item.FindPropertyRelative("recipientActionSet").objectReferenceValue = null;
            item.FindPropertyRelative("choices").ClearArray();
            AddOpportunityChoice(item.FindPropertyRelative("choices"));
            item.isExpanded = true; array.isExpanded = true;
        }
        public static void AddOpportunityChoice(SerializedProperty array)
        {
            var item = array.GetArrayElementAtIndex(array.arraySize++);
            item.FindPropertyRelative("id").stringValue = Guid.NewGuid().ToString("N");
            item.FindPropertyRelative("displayName").stringValue = "可执行动作";
            item.FindPropertyRelative("memberId").stringValue = "";
            item.FindPropertyRelative("actionId").stringValue = "";
            item.FindPropertyRelative("inputKey").stringValue = "";
            item.FindPropertyRelative("inputGesture").intValue = (int)InputGesture.Press;
            item.FindPropertyRelative("conditions").ClearArray();
            item.isExpanded = true;
        }
        public static void DrawOpportunities(SerializedProperty array, CombatAbilityLibrary library, CombatActionSet set)
        {
            if (array == null || array.arraySize == 0) return;
            array.isExpanded = EditorGUILayout.Foldout(array.isExpanded, "开放动作机会（" + array.arraySize + "）", true);
            if (!array.isExpanded) return;
            using (new CombatInspectorIndentScope())
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("动作机会 " + (i + 1), array, i)) break;
                    item.isExpanded = EditorGUILayout.Foldout(item.isExpanded, item.FindPropertyRelative("displayName").stringValue, true);
                    if (!item.isExpanded) continue;
                    using (new CombatInspectorIndentScope())
                    {
                        DrawIdentity(item);
                        var recipient=item.FindPropertyRelative("recipient");
                        ChineseInspector.Draw(recipient);
                        var context=set;
                        if(recipient.intValue==(int)CombatOpportunityRecipient.Instigator)
                        {
                            Field(item,"recipientActionSet","来源动作集","提供来源角色的动作、队伍与输入模板；运行时由实际行为来源获得机会，并按其真实配置检查候选动作");
                            context=item.FindPropertyRelative("recipientActionSet").objectReferenceValue as CombatActionSet;
                            EditorGUILayout.LabelField("由引起此次变化的角色获得机会；没有可追溯来源时，记录原因并跳过该机会。",EditorStyles.wordWrappedMiniLabel);
                        }
                        Field(item, "duration", "有效时间（秒）", "从首次开放开始计时；同一机会对同一目标重复触发不会刷新期限或执行次数");
                        Field(item, "executions", "总可执行次数", "在有效期内共可执行多少次候选动作");
                        Field(item, "eachChoiceOnce", "每个候选仅执行一次");
                        Field(item, "requireLivingTarget", "必须绑定存活目标", "开启后目标不能为空，且须提供大于零的生命值。场景角色死亡、禁用或退场时，无论此开关是否开启，绑定机会均会失效");
                        var advanced = item.FindPropertyRelative("forceReleaseControl");
                        advanced.isExpanded = EditorGUILayout.Foldout(advanced.isExpanded, "高级：动作打断", true);
                        if (advanced.isExpanded)
                            using (new CombatInspectorIndentScope())
                                Field(item, "forceReleaseControl", "允许机会打断当前动作", "仅跳过动作的时间窗口许可；仍检查生命、受击锁定、启动条件、费用与冷却");
                        DrawOpportunityChoices(item.FindPropertyRelative("choices"), library, context);
                    }
                }
            }
        }
        static void DrawOpportunityChoices(SerializedProperty array, CombatAbilityLibrary library, CombatActionSet set)
        {
            EditorGUILayout.Space(4); EditorGUILayout.LabelField("可执行动作（" + array.arraySize + "）", EditorStyles.miniBoldLabel);
            if (!set) EditorGUILayout.LabelField("先在上方选择动作集，便可搜索自身或队员的动作。", EditorStyles.wordWrappedMiniLabel);
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("候选 " + (i + 1), array, i)) break;
                    Field(item, "displayName", "选项名称");
                    var source = set;
                    var member = item.FindPropertyRelative("memberId");
                    var labels = new List<string> { "自身" }; var ids = new List<string> { "" }; var terms = new List<string> { "self current" };
                    if (set && set.teamDefinition)
                        foreach (var candidate in set.teamDefinition.members ?? new List<CombatTeamMemberDefinition>())
                            if (candidate != null && !ids.Contains(candidate.id))
                            { labels.Add(candidate.displayName); ids.Add(candidate.id); terms.Add(candidate.displayName + " " + candidate.aliases + " " + candidate.id); }
                    string previous = member.stringValue;
                    ChineseInspector.DrawReferencePopup(member, "执行角色", labels, ids, terms);
                    if (previous != member.stringValue) item.FindPropertyRelative("actionId").stringValue = "";
                    if (!string.IsNullOrEmpty(member.stringValue)) source = set && set.teamDefinition ? set.teamDefinition.FindMember(member.stringValue)?.actionSet : null;
                    using (new EditorGUI.DisabledScope(!source))
                        DrawActionReference(item.FindPropertyRelative("actionId"), source, "执行动作");
                    DrawOpportunityInput(item, set);
                    var conditions = item.FindPropertyRelative("conditions");
                    conditions.isExpanded = EditorGUILayout.Foldout(conditions.isExpanded, conditions.arraySize == 0 ? "可用条件 · 无条件" : "可用条件（" + conditions.arraySize + "，全部满足）", true);
                    if (conditions.isExpanded)
                        using (new CombatInspectorIndentScope())
                        {
                            EditorGUILayout.LabelField("自身指候选执行角色；目标指此次机会绑定的敌人。选择动作时重新检查条件。", EditorStyles.wordWrappedMiniLabel);
                            DrawConditions(conditions, source ? source.abilityLibrary : library, false, false, false, false, false, true, library);
                        }
                }
            }
            if (GUILayout.Button("＋ 添加可执行动作")) AddOpportunityChoice(array);
        }
        static void DrawOpportunityInput(SerializedProperty item, CombatActionSet set)
        {
            var labels = new List<string> { "由界面或代码选择" }; var ids = new List<string> { "" }; var terms = new List<string> { "none api ui" };
            if (set && set.inputProfile)
                foreach (var binding in set.inputProfile.bindings ?? new List<CombatInputBinding>())
                    if (binding != null && !ids.Contains(binding.key))
                    { labels.Add(binding.displayName); ids.Add(binding.key); terms.Add(binding.displayName + " " + binding.aliases + " " + binding.key); }
            var input = item.FindPropertyRelative("inputKey");
            ChineseInspector.DrawReferencePopup(input, "选择输入", labels, ids, terms);
            if (string.IsNullOrEmpty(input.stringValue)) return;
            var gesture = item.FindPropertyRelative("inputGesture");
            var gestures = new[] { InputGesture.Press, InputGesture.Tap, InputGesture.Hold, InputGesture.Release };
            int index = Array.IndexOf(gestures, (InputGesture)gesture.intValue);
            var names = index < 0 ? new[] { "按下", "短按", "长按", "松开", "无效方式，请重新选择" } : new[] { "按下", "短按", "长按", "松开" };
            EditorGUI.BeginChangeCheck(); index = EditorGUILayout.Popup("输入方式", index < 0 ? 4 : index, names);
            if (EditorGUI.EndChangeCheck() && index < gestures.Length) gesture.intValue = (int)gestures[index];
            EditorGUILayout.LabelField("读取当前前台角色的输入；各可操作角色的输入配置应包含此输入标识。", EditorStyles.wordWrappedMiniLabel);
        }
        public static void DrawEffect(SerializedProperty item, CombatAbilityLibrary library, CombatActionSet set = null, Action<string> onField = null)
        {
            var duration = item.FindPropertyRelative("durationMode");
            Section("持续与重复施加", () =>
            {
                ChineseInspector.Draw(duration);
                var seconds = item.FindPropertyRelative("duration");
                if (duration.enumValueIndex == (int)CombatEffectDurationMode.Duration || seconds.floatValue < 0 || !CombatValidation.Finite(seconds.floatValue))
                {
                    Field(item, "duration", "默认持续时间（秒）", "时间点或动作启动时施加 Buff，以及命中结果规则，均可覆盖该值。卡肉期间仍正常计时。");
                    onField?.Invoke("duration");
                }
                if (duration.enumValueIndex != (int)CombatEffectDurationMode.Instant)
                {
                    Field(item, "clearOnConfirmedHit", "受击时清除", "承受普通命中或破防时清除该 Buff 的全部层数，成功格挡与弹反会保留。");
                    Field(item, "stackPolicy");
                }
                if (item.FindPropertyRelative("maxStacks").intValue < 1 ||
                    duration.enumValueIndex != (int)CombatEffectDurationMode.Instant)
                {
                    Field(item, "maxStacks", "层数上限", "每个来源的层数上限，首次施加多层也受此限制。");
                    onField?.Invoke("maxStacks");
                }
                DrawBuffForm(item.FindPropertyRelative("formChange"), set);
            });
            bool instant = duration.enumValueIndex == (int)CombatEffectDurationMode.Instant;
            Section(instant ? "立即属性变化" : "持有期间属性修饰", () =>
            {
                DrawModifiers(item.FindPropertyRelative("modifiers"), library);
                EditorGUILayout.LabelField(instant ? "加减数值直接改变余额，例如当前韧性 -1。" : "退出 Buff 后撤回修饰。生命、战斗资源与当前韧性余额使用立即或周期属性变化。", EditorStyles.wordWrappedMiniLabel);
            });
            float period = item.FindPropertyRelative("period").floatValue;
            bool invalidPeriod = period <= 0 || !CombatValidation.Finite(period);
            if (instant)
            {
                if (invalidPeriod) { Field(item, "period", "周期间隔（秒）"); onField?.Invoke("period"); }
                var periodic=item.FindPropertyRelative("periodicModifiers");var tags=item.FindPropertyRelative("grantedTags");var removal=item.FindPropertyRelative("removalConditions");
                if(periodic.arraySize>0||tags.arraySize>0||removal.arraySize>0)
                    Section("需要清理的持续配置",()=>
                    {
                        EditorGUILayout.LabelField("立即效果不持有标签、不周期执行，也没有提前移除条件。切换持续方式时保留了原配置，可切回继续编辑或在这里清理。",EditorStyles.wordWrappedMiniLabel);
                        if(GUILayout.Button("清除立即效果不支持的持续配置")){periodic.ClearArray();tags.ClearArray();removal.ClearArray();}
                    });
                return;
            }
            Section("持有期间标签", () => DrawStrings(item.FindPropertyRelative("grantedTags"), "标签", "标签用于技能条件及战斗状态；state.invulnerable 表示无敌。Buff 移除时撤回自己授予的标签。"));
            Section("周期属性变化", () =>
            {
                var periodic = item.FindPropertyRelative("periodicModifiers");
                if (periodic.arraySize > 0 || invalidPeriod)
                {
                    Field(item, "period", "周期间隔（秒）", "按试打时钟执行，例如每秒生命 -5；卡肉不会暂停 Buff 时间");
                    onField?.Invoke("period");
                }
                DrawModifiers(periodic, library);
            });
            Section("提前移除条件", () => DrawConditions(item.FindPropertyRelative("removalConditions"), library, true));
        }

        static void DrawBuffForm(SerializedProperty change, CombatActionSet set)
        {
            var enabled = change.FindPropertyRelative("enabled");
            EditorGUILayout.PropertyField(enabled, new GUIContent("生效时切换形态", "切换施加给 Buff 接收者，当前动作继续播放。"));
            if (!enabled.boolValue) return;
            using (new CombatInspectorIndentScope())
            {
                var switchModule = change.FindPropertyRelative("switchModule");
                EditorGUILayout.PropertyField(switchModule, new GUIContent("切换战斗模组"));
                if (switchModule.boolValue)
                {
                    var moduleId = change.FindPropertyRelative("moduleId");
                    if (set)
                    {
                        var names = new List<string> { "基础动作集" };
                        var ids = new List<string> { "" };
                        var search = new List<string> { "base" };
                        foreach (var module in set.modules ?? new List<CombatModule>())
                        {
                            if (!module || string.IsNullOrEmpty(module.id)) continue;
                            names.Add(module.displayName);
                            ids.Add(module.id);
                            search.Add(module.displayName + " " + module.id);
                        }
                        ChineseInspector.DrawReferencePopup(moduleId, "目标模组", names, ids, search);
                    }
                    else EditorGUILayout.PropertyField(moduleId, new GUIContent("目标模组标识", "留空切回基础动作集。"));
                }
                EditorGUILayout.PropertyField(change.FindPropertyRelative("locomotion"), new GUIContent("目标移动配置"));
                EditorGUILayout.PropertyField(change.FindPropertyRelative("weaponMountPath"), new GUIContent("目标武器挂点路径", "从接收者的角色根对象填写路径。"));
                EditorGUILayout.LabelField("留空的移动配置和武器挂点沿用当前值。可用另一个 Buff 切回原形态。", EditorStyles.wordWrappedMiniLabel);
            }
        }
        public static void DrawAbility(SerializedProperty item, CombatAbilityLibrary library, CombatActionSet set, Action<string> onField = null)
        {
            Section("入口动作", () =>
            {
                var action = item.FindPropertyRelative("actionId");
                if (set) DrawActionReference(action, set);
                else Field(item, "actionId", "入口动作标识", "选择动作集后可按中文名称或英文别名搜索入口动作");
                onField?.Invoke("actionId");
                EditorGUILayout.LabelField("一个入口动作绑定一个技能。连招后续段沿用本次技能；单独绑定技能的动作按自己的启动规则结算。", EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField("更换入口只改变技能身份：原动作的消耗、条件与冷却保留为独立启动配置，新入口在自己的时间轴配置玩法。",EditorStyles.wordWrappedMiniLabel);
            });
            Section("动作时间轴配置", () =>
            {
                EditorGUILayout.LabelField("此处只维护技能名称、搜索别名与入口动作。消耗、冷却和启动条件在时间轴的“启动配置”中编辑；伤害强化及命中／未命中 Buff 在对应“命中”窗口中编辑。", EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(!set || string.IsNullOrEmpty(item.FindPropertyRelative("actionId").stringValue)))
                    if (GUILayout.Button("在工作台编辑动作时间轴"))
                    {
                        string actionId = item.FindPropertyRelative("actionId").stringValue;
                        item.serializedObject.ApplyModifiedProperties();
                        CombatWorkbench.Open(set, actionId);
                    }
            });
        }
        public static void DrawEffectReference(SerializedProperty property, CombatAbilityLibrary library, string label = "Buff")
        {
            if (property == null) return;
            var labels = new List<string> { "未指定" }; var ids = new List<string> { "" }; var search = new List<string> { "none" };
            if (library)
                foreach (var effect in library.effects ?? new List<CombatEffectDefinition>())
                    if (effect != null && !ids.Contains(effect.id))
                    { labels.Add(effect.displayName); ids.Add(effect.id); search.Add(effect.displayName + " " + effect.aliases + " " + effect.id); }
            ChineseInspector.DrawReferencePopup(property, label, labels, ids, search);
        }
        public static void DrawRequiredAbility(SerializedProperty property, CombatAbilityLibrary library)
        {
            if(property == null) return;
            property.isExpanded = EditorGUILayout.Foldout(property.isExpanded, string.IsNullOrEmpty(property.stringValue) ? "高级：限定技能链（不限定）" : "高级：限定技能链（已设置）", true);
            if(!property.isExpanded) return;
            using(new CombatInspectorIndentScope())
            {
                var labels = new List<string>{"不限定"}; var ids = new List<string>{""}; var search = new List<string>{"none any"};
                foreach(var ability in library ? library.abilities ?? new List<CombatAbilityDefinition>() : new List<CombatAbilityDefinition>())
                    if(ability != null && !ids.Contains(ability.id))
                    { labels.Add(ability.displayName); ids.Add(ability.id); search.Add(ability.displayName+" "+ability.aliases+" "+ability.id); }
                ChineseInspector.DrawReferencePopup(property, "限定技能链", labels, ids, search);
                EditorGUILayout.LabelField("通常保持不限定。共用动作时，可只允许指定技能及其继承动作链执行该规则。", EditorStyles.wordWrappedMiniLabel);
            }
        }
        public static void DrawAttributeReference(SerializedProperty property, CombatAbilityLibrary library, string label = "属性")
        {
            var labels = new List<string> { "未指定" }; var ids = new List<string> { "" }; var search = new List<string> { "none" };
            if (library)
                foreach (var attribute in library.AttributeDefinitions)
                    if (!ids.Contains(attribute.id))
                    { labels.Add(attribute.displayName); ids.Add(attribute.id); search.Add(attribute.displayName + " " + attribute.aliases + " " + attribute.id); }
            ChineseInspector.DrawReferencePopup(property, label, labels, ids, search);
        }
        internal static void DrawActionReference(SerializedProperty property, CombatActionSet set, string label = "入口动作")
        {
            var labels = new List<string> { label == "入口动作" ? "未绑定入口" : "未指定动作" }; var ids = new List<string> { "" }; var search = new List<string> { "none" };
            if (set) foreach (var action in CombatConfigurationValidation.CollectActions(set, new List<string>()))
                if (action != null && !ids.Contains(action.id))
                { labels.Add(action.displayName + "（" + action.module + "）"); ids.Add(action.id); search.Add(action.displayName + " " + action.aliases + " " + action.module + " " + action.id); }
            ChineseInspector.DrawReferencePopup(property, label, labels, ids, search);
        }
        static void DrawModifiers(SerializedProperty array, CombatAbilityLibrary library)
        {
            if (array.arraySize == 0) EditorGUILayout.LabelField("未配置属性变化。", EditorStyles.miniLabel);
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("属性变化 " + (i + 1), array, i)) break;
                    DrawAttributeReference(item.FindPropertyRelative("attributeId"), library);
                    Field(item, "operation");
                    var operation = item.FindPropertyRelative("operation").enumValueIndex;
                    Field(item, "magnitude", operation == (int)CombatAttributeOperation.Multiply ? "乘数（1 = 不变）" : operation == (int)CombatAttributeOperation.Override ? "覆盖为" : "增减值（负数 = 减少）");
                }
            }
            if (GUILayout.Button("＋ 添加属性变化"))
            {
                int index = array.arraySize++; var item = array.GetArrayElementAtIndex(index);
                item.FindPropertyRelative("attributeId").stringValue = "";
                item.FindPropertyRelative("operation").enumValueIndex = (int)CombatAttributeOperation.Add;
                item.FindPropertyRelative("magnitude").floatValue = 0;
            }
        }
        public static void DrawCosts(SerializedProperty array, CombatAbilityLibrary library)
        {
            if (array.arraySize == 0) EditorGUILayout.LabelField("未配置额外消耗。", EditorStyles.miniLabel);
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("消耗 " + (i + 1), array, i)) break;
                    DrawAttributeReference(item.FindPropertyRelative("attributeId"), library, "消耗属性"); Field(item, "amount");
                }
            }
            if (GUILayout.Button("＋ 添加启动消耗"))
            {
                int index = array.arraySize++; var item = array.GetArrayElementAtIndex(index);
                item.FindPropertyRelative("attributeId").stringValue = "resource"; item.FindPropertyRelative("amount").floatValue = 10;
            }
        }
        public static void DrawDamageRules(SerializedProperty array,CombatAbilityLibrary library)
        {
            if(array==null)return;
            if(array.arraySize==0)EditorGUILayout.LabelField("未配置条件强化。",EditorStyles.miniLabel);
            for(int i=0;i<array.arraySize;i++)
            {
                var rule=array.GetArrayElementAtIndex(i);
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if(RowHeader("强化规则 "+(i+1),array,i))break;
                    Field(rule,"displayName","规则名称");
                    Field(rule,"multiplier","伤害倍率（1 = 不变）","本窗口命中时满足规则的所有条件才使用此倍率；多个成立的强化规则相乘。不会修改其他命中窗口。");
                    DrawRequiredAbility(rule.FindPropertyRelative("requiredAbilityId"), library);
                    using(new CombatInspectorIndentScope())DrawConditions(rule.FindPropertyRelative("conditions"),library,false,true);
                }
            }
            if(GUILayout.Button("＋ 添加条件强化"))
            {
                int index=array.arraySize++;var rule=array.GetArrayElementAtIndex(index);
                rule.FindPropertyRelative("id").stringValue=Guid.NewGuid().ToString("N");
                rule.FindPropertyRelative("displayName").stringValue="新条件强化";
                rule.FindPropertyRelative("multiplier").floatValue=1;
                rule.FindPropertyRelative("conditions").ClearArray();
                var required = rule.FindPropertyRelative("requiredAbilityId"); if(required != null) required.stringValue="";
            }
            EditorGUILayout.LabelField("例如强化 Buff 授予自身标签后，让重斩满足该标签时增伤，而普通攻击保持原伤害。空条件表示始终成立。",EditorStyles.wordWrappedMiniLabel);
        }
        static void DrawStrings(SerializedProperty array, string label, string tooltip)
        {
            if (array.arraySize == 0) EditorGUILayout.LabelField("未配置标签。", EditorStyles.miniLabel);
            for (int i = 0; i < array.arraySize; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var item = array.GetArrayElementAtIndex(i);
                    item.stringValue = EditorGUILayout.DelayedTextField(new GUIContent(label + " " + (i + 1), tooltip), item.stringValue);
                    if (GUILayout.Button("删除", GUILayout.Width(43))) { array.DeleteArrayElementAtIndex(i); break; }
                }
            }
            if (GUILayout.Button("＋ 添加标签")) { int index = array.arraySize++; array.GetArrayElementAtIndex(index).stringValue = ""; }
        }
        static bool RowHeader(string name, SerializedProperty array, int index)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(name, EditorStyles.miniBoldLabel);
                if (GUILayout.Button("删除", GUILayout.Width(43))) { array.DeleteArrayElementAtIndex(index); return true; }
            }
            return false;
        }
        static readonly CombatConditionKind[] ActivationConditionKinds =
        {
            CombatConditionKind.Always, CombatConditionKind.Attribute, CombatConditionKind.Tag,
            CombatConditionKind.HitConfirmed, CombatConditionKind.Registered, CombatConditionKind.Effect, CombatConditionKind.Probability
        };
        static readonly string[] ActivationConditionLabels =
        {
            "固定条件", "属性比较", "标签判断", "命中确认", "自定义判断", "Buff 持有判断", "概率判断"
        };
        static readonly string[] BuffStackCheckLabels = { "任意层数", "比较层数" };

        static void DrawActivationConditionKind(SerializedProperty kind)
        {
            var current = (CombatConditionKind)kind.intValue;
            int index = Array.IndexOf(ActivationConditionKinds,
                current == CombatConditionKind.EffectStacks ? CombatConditionKind.Effect : current);
            int selected = EditorGUILayout.Popup("条件类型", index, ActivationConditionLabels);
            if (selected != index && selected >= 0)
                kind.intValue = (int)ActivationConditionKinds[selected];
        }

        static void DrawActivationBuffCondition(SerializedProperty item, SerializedProperty kind, CombatAbilityLibrary library)
        {
            DrawEffectReference(item.FindPropertyRelative("key"), library, "持有的 Buff");

            bool wasComparing = kind.intValue == (int)CombatConditionKind.EffectStacks;
            bool compareStacks = EditorGUILayout.Popup(new GUIContent("检查方式", "任意层数检查是否持有。比较层数时，未持有按 0 层计算。"),
                wasComparing ? 1 : 0, BuffStackCheckLabels) == 1;
            if (compareStacks != wasComparing)
                kind.intValue = (int)(compareStacks ? CombatConditionKind.EffectStacks : CombatConditionKind.Effect);
            if (!compareStacks) return;

            var comparison = item.FindPropertyRelative("comparison");
            var stacks = item.FindPropertyRelative("value");
            if (!wasComparing && stacks.floatValue == 0 && comparison.intValue == (int)CombatAttributeComparison.GreaterOrEqual)
                stacks.floatValue = 1;

            ChineseInspector.Draw(comparison);
            var rect = EditorGUILayout.GetControlRect();
            var label = new GUIContent("层数", "输入非负整数。0 表示未持有。");
            using (var scope = new EditorGUI.PropertyScope(rect, label, stacks))
            {
                EditorGUI.BeginChangeCheck();
                float count = EditorGUI.DelayedFloatField(rect, scope.content, stacks.floatValue);
                if (EditorGUI.EndChangeCheck() && CombatValidation.Finite(count))
                    stacks.floatValue = Mathf.Max(0, Mathf.Round(count));
            }
        }

        public static void DrawConditions(SerializedProperty array, CombatAbilityLibrary library, bool removal, bool strengthening=false, bool buffTrigger=false, bool hitResult=false, bool noTarget=false, bool opportunity=false, CombatAbilityLibrary opportunityTargetLibrary=null, CombatActionSet inputSet=null)
        {
            bool activation = !removal && !strengthening && !buffTrigger && !hitResult && !opportunity && !inputSet;
            if (array.arraySize == 0) EditorGUILayout.LabelField(removal ? "未配置提前移除条件。" : strengthening?"空条件表示始终强化。":buffTrigger?"没有额外触发条件。":opportunity?"没有额外可用条件。":"没有额外启动条件。", EditorStyles.miniLabel);
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    if (RowHeader("条件 " + (i + 1), array, i)) break;
                    var kind = item.FindPropertyRelative("kind");
                    if (removal)
                    {
                        int choice = kind.enumValueIndex == (int)CombatConditionKind.Attribute ? 0 : kind.enumValueIndex == (int)CombatConditionKind.Tag ? 1 : 2;
                        var labels = choice == 2 ? new[] { "属性比较", "标签判断", "无效类型，请重新选择" } : new[] { "属性比较", "标签判断" };
                        EditorGUI.BeginChangeCheck(); choice = EditorGUILayout.Popup("条件类型", choice, labels);
                        if (EditorGUI.EndChangeCheck() && choice < 2) kind.enumValueIndex = (int)(choice == 0 ? CombatConditionKind.Attribute : CombatConditionKind.Tag);
                        EditorGUILayout.LabelField("条件对象", "Buff 接收者");
                        var subject = item.FindPropertyRelative("subject");
                        if (subject.enumValueIndex != (int)CombatConditionSubject.Target && GUILayout.Button("将条件对象修正为 Buff 接收者")) subject.enumValueIndex = (int)CombatConditionSubject.Target;
                    }
                    else
                    {
                        var previousKind = (CombatConditionKind)kind.intValue;
                        if (activation) DrawActivationConditionKind(kind);
                        else ChineseInspector.Draw(kind);
                        if (kind.intValue == (int)CombatConditionKind.Probability)
                            ChineseInspector.DrawProbability(item, previousKind);
                        if (kind.enumValueIndex == (int)CombatConditionKind.Attribute || kind.enumValueIndex == (int)CombatConditionKind.Tag || kind.enumValueIndex == (int)CombatConditionKind.Effect || kind.enumValueIndex == (int)CombatConditionKind.EffectStacks)
                        {
                            var subject=item.FindPropertyRelative("subject");
                            if(noTarget)
                            {
                                EditorGUILayout.LabelField("条件对象",subject.enumValueIndex==(int)CombatConditionSubject.Self?"自身":"无效：未命中没有本次敌人");
                                if(subject.enumValueIndex!=(int)CombatConditionSubject.Self&&GUILayout.Button("将条件对象改为自身"))subject.enumValueIndex=(int)CombatConditionSubject.Self;
                            }
                            else if(hitResult)subject.enumValueIndex=EditorGUILayout.Popup("条件对象",subject.enumValueIndex,new[]{"自身","本次接触的敌人"});
                            else Field(item,"subject");
                        }
                    }
                    var value = (CombatConditionKind)kind.enumValueIndex;
                    if (value == CombatConditionKind.InputPress)
                    {
                        var key = item.FindPropertyRelative("key");
                        DrawPressKey(key, inputSet);
                        item.FindPropertyRelative("subject").intValue = (int)CombatConditionSubject.Self;
                        item.FindPropertyRelative("expected").boolValue = true;
                        continue;
                    }
                    var referenceLibrary = opportunity && item.FindPropertyRelative("subject").intValue == (int)CombatConditionSubject.Target
                        ? opportunityTargetLibrary : library;
                    if (value == CombatConditionKind.Attribute)
                    {
                        DrawAttributeReference(item.FindPropertyRelative("key"), referenceLibrary, "比较属性"); Field(item, "comparison"); Field(item, "value");
                    }
                    else if (value == CombatConditionKind.Tag) Field(item, "key", "标签标识", "例如 state.empowered；可用 Buff 的持有期间标签满足该条件");
                    else if (value == CombatConditionKind.Effect || value == CombatConditionKind.EffectStacks)
                    {
                        if (activation) DrawActivationBuffCondition(item, kind, referenceLibrary);
                        else if (value == CombatConditionKind.Effect)
                            DrawEffectReference(item.FindPropertyRelative("key"), referenceLibrary, "持有的 Buff");
                        else
                        {
                            DrawEffectReference(item.FindPropertyRelative("key"), referenceLibrary, "比较层数的 Buff");
                            Field(item, "comparison"); Field(item, "value", "层数");
                        }
                    }
                    else if (value == CombatConditionKind.Registered)
                    {
                        Field(item, "key", "自定义判断标识");
                        if (opportunity) EditorGUILayout.LabelField("由候选执行角色注册的判断处理；未注册时不成立。", EditorStyles.wordWrappedMiniLabel);
                    }
                    else if (value == CombatConditionKind.HitConfirmed)
                        EditorGUILayout.LabelField(opportunity ? "检查候选执行角色当前动作是否已确认普通命中；候选处于空闲时视为未命中。" : buffTrigger ? "检查当前动作是否已确认普通命中；命中结果规则会在本次结算确认后检查。" : strengthening ? "检查当前动作此前是否已有普通命中；本次正在结算的命中还未记入。" : "检查启动前的上一动作是否已确认命中；从空闲启动时视为未命中。", EditorStyles.wordWrappedMiniLabel);
                    Field(item, "expected", "期望条件成立", "取消勾选表示要求该判断不成立。所有条件同时满足才"+(removal?"提前移除 Buff":strengthening?"使用这条伤害倍率":opportunity?"允许此候选动作":hitResult?"执行本条规则":buffTrigger?"执行 Buff 的触发结果":"允许技能启动"));
                }
            }
            if (GUILayout.Button(removal ? "＋ 添加提前移除条件" : strengthening?"＋ 添加强化条件":opportunity?"＋ 添加可用条件":buffTrigger?"＋ 添加触发条件":"＋ 添加启动条件"))
            {
                int index = array.arraySize++; var item = array.GetArrayElementAtIndex(index);
                item.FindPropertyRelative("kind").enumValueIndex = (int)CombatConditionKind.Tag;
                item.FindPropertyRelative("subject").enumValueIndex = (int)(removal ? CombatConditionSubject.Target : CombatConditionSubject.Self);
                item.FindPropertyRelative("key").stringValue = "";
                item.FindPropertyRelative("comparison").enumValueIndex = (int)CombatAttributeComparison.GreaterOrEqual;
                item.FindPropertyRelative("value").floatValue = 0; item.FindPropertyRelative("expected").boolValue = true;
            }
            if (removal) EditorGUILayout.LabelField("只检查 Buff 接收者的属性与标签；条件全部满足时提前移除。", EditorStyles.wordWrappedMiniLabel);
        }

        internal static int FindInputCondition(SerializedProperty array)
        {
            for (int i = 0; i < array.arraySize; i++)
                if (array.GetArrayElementAtIndex(i).FindPropertyRelative("kind").intValue == (int)CombatConditionKind.InputPress)
                    return i;
            return -1;
        }

        static void DrawPressKey(SerializedProperty key, CombatActionSet set)
        {
            const string tooltip = "仅在区间内新按下一次时触发。按住进入区间时不会触发。";
            if (set && set.inputProfile)
            {
                var labels = new List<string> { "选择按键" };
                var ids = new List<string> { "" };
                var search = new List<string> { "" };
                foreach (var binding in set.inputProfile.bindings ?? new List<CombatInputBinding>())
                {
                    if (binding == null || string.IsNullOrWhiteSpace(binding.key) || ids.Contains(binding.key)) continue;
                    labels.Add(binding.displayName + "（" + binding.key + "）");
                    ids.Add(binding.key);
                    search.Add(binding.displayName + " " + binding.aliases + " " + binding.key + " " + binding.controlPath);
                }
                ChineseInspector.DrawReferencePopup(key, "按下按键", labels, ids, search, tooltip);
            }
            else EditorGUILayout.PropertyField(key, new GUIContent("按下按键", tooltip));
        }
    }
}
