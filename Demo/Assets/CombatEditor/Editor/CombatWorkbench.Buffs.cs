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
        bool buffsExpanded = true;
        void SelectBuffFromOverview(string id) => timeline.SelectBuff(id);

        void DrawActionBuffs(SerializedProperty action, SerializedObject serialized)
        {
            EditorGUILayout.LabelField("Buff 轨道配置启动／时间点施加与区间持有。依赖命中、未命中或防御结果的 Buff，请点选对应“命中”窗口编辑。", EditorStyles.wordWrappedMiniLabel);
            var cues = action.FindPropertyRelative("buffCues");
            for (int i = 0; i < cues.arraySize; i++)
            {
                var cue = cues.GetArrayElementAtIndex(i); string id = cue.FindPropertyRelative("id").stringValue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(cue.FindPropertyRelative("displayName").stringValue, EditorStyles.wordWrappedLabel);
                    if (GUILayout.Button("编辑", GUILayout.Width(42)))
                    { serialized.ApplyModifiedProperties(); SelectBuffFromOverview(id); serialized.Update(); return; }
                }
                using (new CombatInspectorIndentScope())
                {
                    var mode = (CombatBuffCueMode)cue.FindPropertyRelative("mode").enumValueIndex;
                    bool point = mode == CombatBuffCueMode.PointTimed;
                    bool onHit = mode == CombatBuffCueMode.HitRange;
                    var effect = set.abilityLibrary ? set.abilityLibrary.FindEffect(cue.FindPropertyRelative("effectId").stringValue) : null;
                    float start = cue.FindPropertyRelative("start").floatValue;
                    string time = mode == CombatBuffCueMode.ActionStart ? "动作启动时施加" : point ? start.ToString("0.###") + " 秒施加" :
                        start.ToString("0.###") + "～" + cue.FindPropertyRelative("end").floatValue.ToString("0.###") + (onHit ? " 秒内命中施加" : " 秒持有");
                    string target = cue.FindPropertyRelative("target").enumValueIndex == (int)CombatEffectTarget.Self ? "自身" : onHit ? "本次命中敌人" : "当前目标";
                    EditorGUILayout.LabelField(time + " · " + target + " · " + (effect?.displayName ?? "尚未选择 Buff"), EditorStyles.wordWrappedMiniLabel);
                }
            }
            EditorGUILayout.LabelField("在动作时间轴右键 → 添加窗口 → Buff → 选择施加方式。", EditorStyles.wordWrappedMiniLabel);
            int legacyCount = Selected.windows?.Count(window => window?.kind == CombatWindowKind.Invulnerable) ?? 0;
            if (legacyCount > 0)
            {
                EditorGUILayout.Space(5);
                EditorGUILayout.LabelField("本动作保留了 " + legacyCount + " 个旧无敌窗口，运行行为继续兼容。迁移后改用区间 Buff 配置。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button(new GUIContent("迁移旧无敌窗口", "将本动作旧无敌窗口改为区间持有 Buff；必要时自动创建技能与 Buff 库及无敌定义，支持撤销。")))
                {
                    serialized.ApplyModifiedProperties();
                    string selectedId = MigrateLegacyInvulnerability(set, Selected);
                    serialized.Update(); RefreshAll();
                    if (!string.IsNullOrEmpty(selectedId)) timeline.SelectBuff(selectedId);
                }
            }
        }

        void DrawSelectedBuff(SerializedProperty action)
        {
            int index = Selected.buffCues?.FindIndex(cue => cue != null && cue.id == timeline.SelectionId) ?? -1;
            if (index < 0) return;
            var cue = action.FindPropertyRelative("buffCues").GetArrayElementAtIndex(index);
            DrawFields(cue, "displayName");
            var mode = cue.FindPropertyRelative("mode");
            if(mode.enumValueIndex == (int)CombatBuffCueMode.HitRange)
            {
                EditorGUILayout.LabelField("这是旧版命中 Buff，原行为暂时兼容。请迁移到命中窗口，再与伤害强化及其他结果规则一起编辑。", EditorStyles.wordWrappedMiniLabel);
                using(new EditorGUI.DisabledScope(true))
                {
                    CombatAbilityGUI.DrawEffectReference(cue.FindPropertyRelative("effectId"),set.abilityLibrary,"保留的 Buff");
                    EditorGUILayout.LabelField("触发范围",cue.FindPropertyRelative("start").floatValue.ToString("0.###")+"～"+cue.FindPropertyRelative("end").floatValue.ToString("0.###")+" 秒");
                }
                if(GUILayout.Button("迁移到命中窗口"))
                { action.serializedObject.ApplyModifiedProperties();MigrateLegacySkillBuffs();action.serializedObject.Update();RefreshAll(); }
                return;
            }
            int previousMode = mode.enumValueIndex;
            var modes=new[]{CombatBuffCueMode.PointTimed,CombatBuffCueMode.HeldRange,CombatBuffCueMode.ActionStart};
            int selectedMode=Array.IndexOf(modes,(CombatBuffCueMode)previousMode);
            selectedMode=EditorGUILayout.Popup(new GUIContent("触发方式", "时间点：到达该时刻施加；区间：只在区间持有；启动：动作成功启动事件施加。命中结果请在命中窗口配置。"),
                selectedMode,new[]{"时间点施加","区间持有","动作启动时施加"});
            if(selectedMode>=0&&selectedMode<modes.Length)mode.enumValueIndex=(int)modes[selectedMode];
            if (mode.enumValueIndex != previousMode)
            {
                var start = cue.FindPropertyRelative("start"); var end = cue.FindPropertyRelative("end");
                if (mode.enumValueIndex == (int)CombatBuffCueMode.ActionStart) { start.floatValue = 0; end.floatValue = 0; }
                else if (mode.enumValueIndex == (int)CombatBuffCueMode.PointTimed) end.floatValue = start.floatValue;
                else if (mode.enumValueIndex == (int)CombatBuffCueMode.HitRange &&
                    (previousMode == (int)CombatBuffCueMode.PointTimed || previousMode == (int)CombatBuffCueMode.ActionStart))
                { start.floatValue = 0; end.floatValue = Selected.duration; }
                else
                {
                    float frame = Mathf.Min(Selected.duration, 1f / Mathf.Max(1, set.authoringFps));
                    start.floatValue = Mathf.Clamp(start.floatValue, 0, Mathf.Max(0, Selected.duration - frame));
                    end.floatValue = Mathf.Clamp(Mathf.Max(end.floatValue, start.floatValue + frame), start.floatValue + frame, Selected.duration);
                }
            }
            bool onHit = mode.enumValueIndex == (int)CombatBuffCueMode.HitRange;
            bool held = mode.enumValueIndex == (int)CombatBuffCueMode.HeldRange;
            bool startup = mode.enumValueIndex == (int)CombatBuffCueMode.ActionStart;
            if (held || onHit)
                if (GUILayout.Button(new GUIContent("覆盖整个动作", onHit ? "在整个动作内允许实际命中触发；覆盖范围不会在挥空时施加 Buff。" : "从动作开始到结束持有 Buff。")))
                { cue.FindPropertyRelative("start").floatValue = 0; cue.FindPropertyRelative("end").floatValue = Selected.duration; }
            InspectorSection("施加设置",()=>
            {
                CombatAbilityGUI.DrawEffectReference(cue.FindPropertyRelative("effectId"), set.abilityLibrary, "Buff 定义");
                var target = cue.FindPropertyRelative("target");
                target.enumValueIndex = EditorGUILayout.Popup(new GUIContent("施加对象", onHit ? "选择本次命中敌人时，使用实际命中的敌人，不依赖锁定目标；选择自身则施加到攻击者。" : "选择自身时施加到本角色；选择当前目标时，由战斗目标接口提供对象，没有有效目标时不施加。"),
                    target.enumValueIndex, new[] { "自身", onHit ? "本次命中敌人" : "当前目标" });
            });
            var effect = set.abilityLibrary ? set.abilityLibrary.FindEffect(cue.FindPropertyRelative("effectId").stringValue) : null;
            if (onHit)
            {
                var frequency = cue.FindPropertyRelative("hitFrequency");
                frequency.enumValueIndex = EditorGUILayout.Popup(new GUIContent("命中施加次数", "每个敌人一次：同一动作实例对同一敌人最多成功施加一次；每次有效命中：多段攻击可重复施加，遵循 Buff 的叠层或刷新规则。"),
                    frequency.enumValueIndex, new[] { "每个敌人一次", "每次有效命中" });
            }
            if (!held && effect?.durationMode != CombatEffectDurationMode.Instant)
            {
                EditorGUILayout.Space(4);EditorGUILayout.LabelField("效果持续时间",EditorStyles.miniBoldLabel);
                using(new CombatInspectorIndentScope())
                {
                    var duration = cue.FindPropertyRelative("duration");
                    bool custom = duration.floatValue > 0;
                    bool next = EditorGUILayout.Toggle(new GUIContent("自定义持续时间", "开启时以这里的游戏秒数覆盖 Buff 默认时长。"), custom);
                    if (next != custom) duration.floatValue = next ? Mathf.Max(.01f, effect?.duration ?? 1) : 0;
                    if (next) duration.floatValue = Mathf.Max(.01f, EditorGUILayout.FloatField("持续时间（秒）", duration.floatValue));
                    else EditorGUILayout.LabelField("持续时间", effect?.durationMode == CombatEffectDurationMode.Infinite ? "沿用定义：永久，直到主动移除" : effect != null ? "沿用定义：" + effect.duration.ToString("0.###") + " 秒" : "沿用 Buff 定义");
                }
            }
            else if (!held && cue.FindPropertyRelative("duration").floatValue != 0)
            {
                EditorGUILayout.LabelField("立即效果没有持续时间，请清除之前的时长覆盖。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button(new GUIContent("清除无效时长覆盖", "立即效果不使用持续时间，清除之前保留的时长覆盖。"))) cue.FindPropertyRelative("duration").floatValue = 0;
            }
            EditorGUILayout.Space(4);
            string explanation=onHit ? "条形范围表示允许触发的动作阶段；只有普通命中成功才施加，挥空、格挡、弹反与闪避都不触发。命中后按 Buff 时长持有，离开范围或动作结束不会撤回。" : held ?
                "区间 Buff 随动作持有，离开区间、条件不成立、动作结束或被打断时移除本次持有。立即效果请使用时间点、启动或命中触发。" : startup ?
                "动作成功启动时执行一次；衔接从动作中途开始也会触发。Buff 持续时间独立于动作，结束或被打断后继续生效。" :
                "到达此动作时间点时执行一次。Buff 持续时间独立于动作，结束或被打断后继续生效。";
            string summary=onHit?"范围内普通命中时施加；持续时间独立于动作。":held?"仅在时间轴区间内持有；结束或打断时移除。":startup?"动作成功启动时施加；持续时间独立于动作。":"到达标记时施加；持续时间独立于动作。";
            EditorGUILayout.LabelField(new GUIContent(summary,explanation),EditorStyles.wordWrappedMiniLabel);
            var conditions = cue.FindPropertyRelative("conditions");
            EditorGUILayout.Space(5);
            conditions.isExpanded = EditorGUILayout.Foldout(conditions.isExpanded,
                new GUIContent(conditions.arraySize==0?"施加条件 · 无条件":"施加条件（" + conditions.arraySize + "，全部满足）",
                    onHit?"条件中的目标是本次实际命中的敌人；普通命中时全部条件满足才施加 Buff。":held?"条件中的目标是当前目标；条件不成立时撤回本次持有的 Buff。":"条件中的目标是当前目标；触发时全部条件满足才施加 Buff。"), true);
            if (conditions.isExpanded)
                using (new CombatInspectorIndentScope())
                {
                    EditorGUILayout.LabelField(onHit?"条件中的“目标”指本次实际命中的敌人。":"条件中的“目标”指当前目标。",EditorStyles.wordWrappedMiniLabel);
                    CombatAbilityGUI.DrawConditions(conditions, set.abilityLibrary, false, false, true);
                }
            var ability = cue.FindPropertyRelative("requiredAbilityId");
            ability.isExpanded = EditorGUILayout.Foldout(ability.isExpanded, string.IsNullOrEmpty(ability.stringValue) ? "高级：限定技能链（不限定）" : "高级：限定技能链（已设置）", true);
            if (ability.isExpanded)
                using (new CombatInspectorIndentScope())
                {
                    var labels = new List<string> { "不限定：所有技能与普通动作" };
                    var ids = new List<string> { "" }; var search = new List<string> { "all none 所有 不限定" };
                    if (set.abilityLibrary)
                        foreach (var item in set.abilityLibrary.abilities ?? new List<CombatAbilityDefinition>())
                            if (item != null && !ids.Contains(item.id))
                            { labels.Add(item.displayName); ids.Add(item.id); search.Add(item.displayName + " " + item.aliases + " " + item.id); }
                    ChineseInspector.DrawReferencePopup(ability, "限定技能链", labels, ids, search);
                    EditorGUILayout.LabelField(new GUIContent("仅在所选技能及其动作链中生效。","一般无需设置；迁移旧技能效果时会保留原技能归属。"), EditorStyles.wordWrappedMiniLabel);
                }
            if (!set.abilityLibrary) EditorGUILayout.LabelField("先在工作台绑定技能与 Buff 库，再选择 Buff 定义。", EditorStyles.wordWrappedMiniLabel);
        }

        internal static string MigrateLegacyInvulnerability(CombatActionSet value, CombatAction action)
        {
            if (!value || action == null || value.actions?.Contains(action) != true) return null;
            var legacy = action.windows?.Where(window => window?.kind == CombatWindowKind.Invulnerable).ToList();
            if (legacy == null || legacy.Count == 0) return null;
            Undo.IncrementCurrentGroup(); int group = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("迁移旧无敌窗口为 Buff");
            var library = value.abilityLibrary;
            bool createdLibrary = !library;
            if (createdLibrary)
            {
                library = ScriptableObject.CreateInstance<CombatAbilityLibrary>(); library.name = value.name + " 技能与Buff";
            }
            else Undo.RegisterCompleteObjectUndo(library, "添加无敌 Buff 定义");
            library.effects = library.effects ?? new List<CombatEffectDefinition>();
            // Migration must preserve the old window's single responsibility. A composite Buff that
            // also changes attributes, grants other tags or removes itself is not equivalent.
            var effect = library.effects.Find(item => item != null && !string.IsNullOrEmpty(item.id) &&
                (item.durationMode == CombatEffectDurationMode.Duration || item.durationMode == CombatEffectDurationMode.Infinite) &&
                item.grantedTags?.Count == 1 && item.grantedTags[0] == CombatTags.Invulnerable &&
                item.modifiers?.Count == 0 && item.periodicModifiers?.Count == 0 && item.removalConditions?.Count == 0);
            if (effect == null)
            {
                effect = new CombatEffectDefinition { id = Guid.NewGuid().ToString("N"), displayName = "无敌", aliases = "invulnerable invincibility",
                    durationMode = CombatEffectDurationMode.Infinite, grantedTags = new List<string> { CombatTags.Invulnerable } };
                library.effects.Add(effect);
            }
            if (createdLibrary)
            {
                string path = AssetDatabase.GetAssetPath(value);
                if (!string.IsNullOrEmpty(path))
                {
                    string directory = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "Assets";
                    AssetDatabase.CreateAsset(library, AssetDatabase.GenerateUniqueAssetPath(directory + "/" + library.name + ".asset"));
                }
                // Register creation before recording the referencing asset. Undo must remove the reference
                // before destroying this object; redo must recreate it before restoring the reference.
                Undo.RegisterCreatedObjectUndo(library, "创建技能与 Buff 库");
            }
            Undo.RegisterCompleteObjectUndo(value, "迁移旧无敌窗口为 Buff");
            value.abilityLibrary = library;
            action.buffCues = action.buffCues ?? new List<CombatBuffCue>(); string first = null;
            foreach (var window in legacy)
            {
                var cue = new CombatBuffCue { displayName = window.displayName, effectId = effect.id, mode = CombatBuffCueMode.HeldRange,
                    target = CombatEffectTarget.Self, start = window.start, end = window.end };
                action.buffCues.Add(cue); if (first == null) first = cue.id;
            }
            action.windows.RemoveAll(window => window?.kind == CombatWindowKind.Invulnerable);
            EditorUtility.SetDirty(value); EditorUtility.SetDirty(library);
            Undo.CollapseUndoOperations(group); Undo.IncrementCurrentGroup(); ChineseInspector.NotifyReferenceChanged(value);
            return first;
        }
    }
}
