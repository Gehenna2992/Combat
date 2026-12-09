using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CombatEditor.Authoring
{
    public sealed class CombatActionTimelineMigrationResult
    {
        public bool Changed { get; internal set; }
        public int AddedItems { get; internal set; }
        public string BackupDirectory { get; internal set; } = "";
        public List<string> Errors { get; } = new List<string>();
        public List<Object> AffectedAssets { get; } = new List<Object>();
    }

    /// <summary>Plans all shared references first, then transfers gameplay settings in one undo transaction.</summary>
    public static class CombatActionTimelineMigration
    {
        const string UndoName = "将技能配置迁移到动作时间轴与命中窗口";

        static bool LegacyAbility(CombatAbilityDefinition value) => value != null &&
            (value.cooldown != 0 || (value.costs?.Count ?? 0) > 0 || (value.conditions?.Count ?? 0) > 0 ||
             (value.damageRules?.Count ?? 0) > 0 || (value.onActivateEffects?.Count ?? 0) > 0 || (value.onHitEffects?.Count ?? 0) > 0);

        public static bool HasLegacyConfiguration(CombatAbilityLibrary library, CombatActionSet knownSet = null)
        {
            if (!library) return false;
            if (library.abilities?.Any(LegacyAbility) == true) return true;
            var references = knownSet ? new List<CombatActionSet> { knownSet } : Inventory(null).Where(set => set.abilityLibrary == library).ToList();
            foreach (var set in references)
                foreach (var action in CombatConfigurationValidation.CollectActions(set, new List<string>()))
                {
                    if (action == null) continue;
                    if (action.buffCues?.Any(cue => cue?.mode == CombatBuffCueMode.HitRange) == true) return true;
                    var ability = library.abilities?.Find(value => value != null && value.actionId == action.id);
                    if (ability != null && (action.skill == null || !action.skill.enabled || action.skill.abilityId != ability.id)) return true;
                    if (action.skill?.enabled == true && !string.IsNullOrEmpty(action.skill.abilityId) &&
                        library.abilities?.Any(value => value != null && value.id == action.skill.abilityId && value.actionId == action.id) != true) return true;
                }
            return false;
        }

        public static CombatActionTimelineMigrationResult MigrateLibrary(CombatAbilityLibrary library, CombatActionSet knownSet = null)
            => MigrateLibrary(library, Inventory(knownSet), true);

        // The explicit inventory overload is useful for isolated authoring tools and deterministic tests.
        public static CombatActionTimelineMigrationResult MigrateLibrary(CombatAbilityLibrary library,
            IReadOnlyList<CombatActionSet> candidateSets, bool createBackup = true)
        {
            var result = new CombatActionTimelineMigrationResult();
            if (!library) { result.Errors.Add("动作时间轴迁移失败：尚未选择技能与 Buff 库，旧配置已保留。"); return result; }
            if (candidateSets == null) { result.Errors.Add("动作时间轴迁移失败：缺少完整动作集引用清单，旧配置已保留。"); return result; }
            var candidates = candidateSets.Where(set => set).Distinct().ToList();
            var references = candidates.Where(set => set.abilityLibrary == library).ToList();
            bool hasLegacyLibrary = library.abilities?.Any(LegacyAbility) == true;
            bool hasLegacyActions = references.Any(set => HasLegacyConfiguration(library, set));
            if (!hasLegacyLibrary && !hasLegacyActions) return result;
            if (references.Count == 0)
            { result.Errors.Add("动作时间轴迁移失败：该技能库尚未装配到动作集，请先选择动作集；旧配置已保留。"); return result; }
            result.Errors.AddRange(CombatAbilityValidation.Validate(library));
            if (result.Errors.Count != 0) return result;

            var owners = new Dictionary<CombatAction, List<CombatActionSet>>();
            foreach (var set in candidates)
                foreach (var action in set.actions ?? new List<CombatAction>())
                {
                    if (action == null) continue;
                    if (!owners.TryGetValue(action, out var list)) owners.Add(action, list = new List<CombatActionSet>());
                    list.Add(set);
                }
            var plans = new Dictionary<CombatAction, CombatAction>();
            var bound = library.abilities.ToDictionary(ability => ability.actionId, ability => ability.id, StringComparer.Ordinal);
            string libraryKey = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(library));
            if (string.IsNullOrEmpty(libraryKey)) libraryKey = library.GetInstanceID().ToString();

            foreach (var set in references)
            {
                var localErrors = new List<string>();
                var actions = CombatConfigurationValidation.CollectActions(set, localErrors);
                var groups = CombatComboValidation.CollectGroups(set, actions, localErrors);
                result.Errors.AddRange(localErrors);
                var byId = new Dictionary<string, CombatAction>(StringComparer.Ordinal);
                foreach (var action in actions)
                    if (action != null && !string.IsNullOrWhiteSpace(action.id))
                    {
                        if (byId.ContainsKey(action.id)) result.Errors.Add(set.displayName + "：动作标识重复，无法安全迁移：" + action.id);
                        else byId.Add(action.id, action);
                    }
                // A binding edit changes identity only. Preserve the former action's gameplay settings.
                foreach (var action in actions.Where(value => value?.skill?.enabled == true && !string.IsNullOrEmpty(value.skill.abilityId)))
                    if (!library.abilities.Any(ability => ability.id == action.skill.abilityId && ability.actionId == action.id))
                    {
                        var planned = Plan(action, owners, plans, result);
                        if (planned != null) planned.skill.abilityId = "";
                    }
                foreach (var ability in library.abilities)
                {
                    if (!byId.TryGetValue(ability.actionId, out var entry))
                    { result.Errors.Add(set.displayName + "：技能“" + ability.displayName + "”的入口动作缺失，旧配置已保留。"); continue; }
                    var plannedEntry = Plan(entry, owners, plans, result);
                    if (plannedEntry == null) continue;
                    PlanActivation(plannedEntry, entry, ability, result);
                    for (int i = 0; i < ability.onActivateEffects.Count; i++)
                    {
                        var application = ability.onActivateEffects[i];
                        var cue = new CombatBuffCue
                        {
                            id = StableId(libraryKey + ":" + ability.id + ":start:" + i),
                            displayName = "动作启动：" + library.FindEffect(application.effectId).displayName,
                            effectId = application.effectId, target = application.target, duration = application.durationOverride,
                            mode = CombatBuffCueMode.ActionStart, start = 0, end = 0, requiredAbilityId = ability.id,
                            hitFrequency = CombatBuffHitFrequency.EveryHit
                        };
                        AddCue(plannedEntry, cue, result);
                    }
                    int migratedWindows = 0;
                    var pending = new Queue<CombatAction>(); pending.Enqueue(entry);
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    while (pending.Count > 0)
                    {
                        var action = pending.Dequeue();
                        if (!visited.Add(action.id)) continue;
                        if (action != entry && bound.TryGetValue(action.id, out var next) && next != ability.id) continue;
                        if (LegacyAbility(ability) && (ability.damageRules.Count > 0 || ability.onHitEffects.Count > 0))
                        {
                            var planned = Plan(action, owners, plans, result);
                            if (planned != null)
                                foreach (var window in planned.windows.Where(window => window?.kind == CombatWindowKind.Hit))
                                {
                                    migratedWindows++;
                                    foreach (var source in ability.damageRules)
                                    {
                                        var rule = source.Copy(); rule.requiredAbilityId = ability.id;
                                        rule.id = StableId(libraryKey + ":" + ability.id + ":damage:" + source.id + ":" + window.id);
                                        AddDamageRule(window, rule, action, result);
                                    }
                                    for (int i = 0; i < ability.onHitEffects.Count; i++)
                                    {
                                        var application = ability.onHitEffects[i];
                                        // Earlier migration versions may already have created this exact cue.
                                        string oldCueId = StableId(libraryKey + ":" + ability.id + ":hit:" + i);
                                        var oldCue = action.buffCues?.Find(cue => cue != null && cue.id == oldCueId);
                                        if (oldCue != null)
                                        {
                                            if (oldCue.mode != CombatBuffCueMode.HitRange || oldCue.effectId != application.effectId ||
                                                oldCue.target != application.target || oldCue.duration != application.durationOverride ||
                                                oldCue.requiredAbilityId != ability.id || oldCue.hitFrequency != CombatBuffHitFrequency.EveryHit ||
                                                oldCue.start != 0 || oldCue.end != action.duration || oldCue.conditions == null || oldCue.conditions.Count != 0)
                                                result.Errors.Add(action.displayName + "：已有迁移条目与旧技能命中 Buff 内容不一致，旧配置已保留。");
                                            continue;
                                        }
                                        var rule = new CombatHitEffectRule
                                        {
                                            id = StableId(libraryKey + ":" + ability.id + ":hit-rule:" + i + ":" + window.id),
                                            displayName = "命中施加：" + library.FindEffect(application.effectId).displayName,
                                            trigger = CombatHitEffectTrigger.Hit, frequency = CombatHitEffectFrequency.EveryHit,
                                            requiredAbilityId = ability.id,
                                            applications = new List<CombatEffectApplication> { application.Copy() }
                                        };
                                        AddEffectRule(window, rule, action, result);
                                    }
                                }
                        }
                        var group = groups.Find(value => value != null && value.id == action.comboGroupId);
                        foreach (string targetId in Successors(action, group))
                            if (!string.IsNullOrEmpty(targetId) && byId.TryGetValue(targetId, out var target)) pending.Enqueue(target);
                    }
                    if ((ability.damageRules.Count > 0 || ability.onHitEffects.Count > 0) && migratedWindows == 0)
                        result.Errors.Add(ability.displayName + "：技能动作链没有命中窗口，无法承接原命中效果或伤害强化；旧配置已保留。");
                }
                foreach (var action in actions)
                {
                    if (action == null || action.buffCues?.Any(cue => cue?.mode == CombatBuffCueMode.HitRange) != true) continue;
                    var planned = Plan(action, owners, plans, result);
                    if (planned == null) continue;
                    foreach (var cue in action.buffCues.Where(cue => cue?.mode == CombatBuffCueMode.HitRange))
                        PlanHitCue(action, planned, cue, library, result);
                }
            }

            var touched = new HashSet<CombatAction>(plans.Keys);
            foreach (var set in candidates.Where(set => set.abilityLibrary != library))
                if (CombatConfigurationValidation.CollectActions(set, new List<string>()).Any(touched.Contains))
                    result.Errors.Add(set.displayName + "：与当前技能库共享待迁移动作，但使用了不同的技能库；旧配置已保留。");
            if (result.Errors.Count != 0) return result;
            var changed = plans.Where(pair => JsonUtility.ToJson(pair.Key) != JsonUtility.ToJson(pair.Value)).ToList();
            var affected = changed.SelectMany(pair => owners[pair.Key]).Cast<Object>().Distinct().ToList();
            if (hasLegacyLibrary) affected.Add(library);
            if (affected.Count == 0) return result;
            if (affected.Any(asset => AssetDatabase.Contains(asset) && !AssetDatabase.IsOpenForEdit(asset)))
            { result.Errors.Add("动作时间轴迁移失败：相关资产不可编辑，旧配置已保留。"); return result; }
            try { if (createBackup) result.BackupDirectory = Backup(affected); }
            catch (Exception error) { result.Errors.Add("动作时间轴迁移失败：无法备份，旧配置已保留。" + error.Message); return result; }
            Undo.IncrementCurrentGroup(); int undoGroup = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName(UndoName);
            try
            {
                Undo.RegisterCompleteObjectUndo(affected.ToArray(), UndoName);
                foreach (var pair in changed)
                {
                    pair.Key.skill = pair.Value.skill; pair.Key.cost = pair.Value.cost;
                    pair.Key.buffCues = pair.Value.buffCues; pair.Key.windows = pair.Value.windows;
                }
                foreach (var ability in library.abilities)
                {
                    ability.cooldown = 0; ability.costs.Clear(); ability.conditions.Clear();
                    ability.damageRules.Clear(); ability.onActivateEffects.Clear(); ability.onHitEffects.Clear();
                }
                foreach (var asset in affected) EditorUtility.SetDirty(asset);
                Undo.CollapseUndoOperations(undoGroup); Undo.IncrementCurrentGroup();
                result.Changed = true; result.AffectedAssets.AddRange(affected);
            }
            catch (Exception error)
            {
                Undo.RevertAllDownToGroup(undoGroup);
                result.Errors.Add("动作时间轴迁移失败，已恢复原配置：" + error.Message);
            }
            return result;
        }

        static CombatAction Plan(CombatAction action, Dictionary<CombatAction, List<CombatActionSet>> owners,
            Dictionary<CombatAction, CombatAction> plans, CombatActionTimelineMigrationResult result)
        {
            if (plans.TryGetValue(action, out var planned)) return planned;
            if (!owners.ContainsKey(action)) { result.Errors.Add(action.displayName + "：找不到动作来源资产，旧配置已保留。"); return null; }
            if (!CombatValidation.Finite(action.duration) || action.duration <= 0 || !CombatValidation.Finite(action.cost) || action.cost < 0 ||
                action.windows == null || action.buffCues == null || action.windows.Any(window => window == null ||
                    string.IsNullOrWhiteSpace(window.id) || !CombatValidation.Finite(window.start) || !CombatValidation.Finite(window.end) ||
                    window.start < 0 || window.end <= window.start || window.end > action.duration) ||
                action.windows.Where(window => window != null).Select(window => window.id).Distinct().Count() != action.windows.Count)
            { result.Errors.Add(action.displayName + "：动作时长、启动消耗、命中窗口或 Buff 列表无效，旧配置已保留。"); return null; }
            planned = action.Copy(); plans.Add(action, planned); return planned;
        }

        static void PlanActivation(CombatAction planned, CombatAction original, CombatAbilityDefinition ability,
            CombatActionTimelineMigrationResult result)
        {
            var expected = new CombatActionSkill
            {
                enabled = true, abilityId = ability.id, cooldown = ability.cooldown,
                costs = ability.costs.ConvertAll(cost => cost.Copy()), conditions = ability.conditions.ConvertAll(condition => condition.Copy())
            };
            if (!expected.costs.Any(cost => cost.attributeId == CombatAttributeKeys.Resource) && original.cost > 0)
                expected.costs.Add(new CombatAbilityCost { attributeId = CombatAttributeKeys.Resource, amount = original.cost });
            if (planned.skill?.enabled == true)
            {
                bool legacyActivation = ability.cooldown != 0 || ability.costs.Count > 0 || ability.conditions.Count > 0;
                if (!string.IsNullOrEmpty(planned.skill.abilityId) && planned.skill.abilityId != ability.id || legacyActivation &&
                    (planned.skill.cooldown != expected.cooldown || JsonUtility.ToJson(new SkillLists(planned.skill)) != JsonUtility.ToJson(new SkillLists(expected))))
                { result.Errors.Add(original.displayName + "：动作启动配置与旧技能配置冲突，未覆盖现有编辑；旧配置已保留。"); return; }
                if (original.cost > 0 && !planned.skill.costs.Any(cost => cost.attributeId == CombatAttributeKeys.Resource))
                    planned.skill.costs.Add(new CombatAbilityCost { attributeId = CombatAttributeKeys.Resource, amount = original.cost });
                planned.skill.abilityId = ability.id;
            }
            else
            {
                if (planned.skill != null && (!string.IsNullOrEmpty(planned.skill.abilityId) || planned.skill.cooldown != 0 ||
                    (planned.skill.costs?.Count ?? 0) > 0 || (planned.skill.conditions?.Count ?? 0) > 0))
                { result.Errors.Add(original.displayName + "：存在未启用的动作启动配置，无法安全覆盖；旧配置已保留。"); return; }
                planned.skill = expected; result.AddedItems++;
            }
            planned.cost = 0;
        }

        [Serializable] sealed class SkillLists
        {
            public List<CombatAbilityCost> costs;
            public List<CombatCondition> conditions;
            public SkillLists(CombatActionSkill skill) { costs = skill.costs; conditions = skill.conditions; }
        }

        static void PlanHitCue(CombatAction original, CombatAction planned, CombatBuffCue cue, CombatAbilityLibrary library,
            CombatActionTimelineMigrationResult result)
        {
            var effect = library.FindEffect(cue.effectId);
            int errorsBefore = result.Errors.Count;
            CombatConfigurationValidation.ValidateConditions(cue.conditions, result.Errors, original.displayName + "：旧命中 Buff 条件：");
            foreach (var condition in cue.conditions ?? new List<CombatCondition>())
            {
                if (condition?.kind == CombatConditionKind.Effect && library.FindEffect(condition.key) == null)
                    result.Errors.Add(original.displayName + "：旧命中 Buff 的条件 Buff 不存在：" + condition.key);
                if (condition?.kind == CombatConditionKind.Attribute &&
                    !CombatAttributeKeys.Defaults().Any(attribute => attribute.id == condition.key) &&
                    !library.attributes.Any(attribute => attribute?.id == condition.key))
                    result.Errors.Add(original.displayName + "：旧命中 Buff 的条件属性不存在：" + condition.key);
            }
            if (errorsBefore != result.Errors.Count || string.IsNullOrWhiteSpace(cue.id) || original.buffCues.Count(value => value?.id == cue.id) != 1 ||
                effect == null || effect.durationMode == CombatEffectDurationMode.Instant && cue.duration > 0 ||
                !string.IsNullOrEmpty(cue.requiredAbilityId) && !library.abilities.Any(ability => ability.id == cue.requiredAbilityId) || cue.conditions == null ||
                !CombatValidation.Finite(cue.start) || !CombatValidation.Finite(cue.end) || cue.start < 0 || cue.end <= cue.start || cue.end > original.duration ||
                !CombatValidation.Finite(cue.duration) || cue.duration < 0 || !Enum.IsDefined(typeof(CombatEffectTarget), cue.target) ||
                !Enum.IsDefined(typeof(CombatBuffHitFrequency), cue.hitFrequency))
            { result.Errors.Add(original.displayName + "：旧命中 Buff 配置无效，未清除该条目。"); return; }
            var windows = planned.windows.Where(window => window?.kind == CombatWindowKind.Hit && cue.start < window.end && cue.end >= window.start).ToList();
            if (windows.Count == 0)
            { result.Errors.Add(original.displayName + "：命中 Buff“" + cue.displayName + "”的范围内没有命中窗口，旧配置已保留。"); return; }
            foreach (var window in windows)
            {
                var rule = new CombatHitEffectRule
                {
                    id = StableId("hit-cue:" + cue.id + ":" + window.id), displayName = cue.displayName,
                    trigger = CombatHitEffectTrigger.Hit,
                    frequency = cue.hitFrequency == CombatBuffHitFrequency.OncePerTarget ? CombatHitEffectFrequency.OncePerTarget : CombatHitEffectFrequency.EveryHit,
                    requiredAbilityId = cue.requiredAbilityId, sharedScopeId = cue.id,
                    useTriggerRange = true, triggerStart = cue.start, triggerEnd = cue.end,
                    conditions = cue.conditions.ConvertAll(condition => condition?.Copy()),
                    applications = new List<CombatEffectApplication> { new CombatEffectApplication { effectId = cue.effectId, target = cue.target, durationOverride = cue.duration } }
                };
                AddEffectRule(window, rule, original, result);
            }
            planned.buffCues.RemoveAll(value => value?.id == cue.id);
        }

        static void AddCue(CombatAction action, CombatBuffCue cue, CombatActionTimelineMigrationResult result)
        {
            var existing = action.buffCues.Where(value => value?.id == cue.id).ToList();
            if (existing.Count > 0)
            {
                if (existing.Count != 1 || existing[0].effectId != cue.effectId || existing[0].target != cue.target ||
                    existing[0].mode != cue.mode || existing[0].duration != cue.duration || existing[0].start != 0 || existing[0].end != 0 ||
                    existing[0].requiredAbilityId != cue.requiredAbilityId || existing[0].conditions == null || existing[0].conditions.Count != 0)
                    result.Errors.Add(action.displayName + "：同标识启动 Buff 与旧技能内容冲突，旧配置已保留。");
                return;
            }
            action.buffCues.Add(cue); result.AddedItems++;
        }

        static void AddEffectRule(CombatWindow window, CombatHitEffectRule rule, CombatAction action, CombatActionTimelineMigrationResult result)
        {
            if (window.effectRules == null) { result.Errors.Add(action.displayName + "：命中结果规则列表为空，旧配置已保留。"); return; }
            var existing = window.effectRules.Where(value => value?.id == rule.id).ToList();
            if (existing.Count > 0)
            {
                if (existing.Count != 1 || JsonUtility.ToJson(existing[0]) != JsonUtility.ToJson(rule))
                    result.Errors.Add(action.displayName + "：同标识命中规则内容冲突，旧配置已保留。");
                return;
            }
            window.effectRules.Add(rule); result.AddedItems++;
        }

        static void AddDamageRule(CombatWindow window, CombatAbilityDamageRule rule, CombatAction action, CombatActionTimelineMigrationResult result)
        {
            if (window.damageRules == null) { result.Errors.Add(action.displayName + "：命中强化规则列表为空，旧配置已保留。"); return; }
            var existing = window.damageRules.Where(value => value?.id == rule.id).ToList();
            if (existing.Count > 0)
            {
                if (existing.Count != 1 || JsonUtility.ToJson(existing[0]) != JsonUtility.ToJson(rule))
                    result.Errors.Add(action.displayName + "：同标识伤害强化内容冲突，旧配置已保留。");
                return;
            }
            window.damageRules.Add(rule); result.AddedItems++;
        }

        static List<CombatActionSet> Inventory(CombatActionSet knownSet)
        {
            var candidates = AssetDatabase.FindAssets("t:CombatActionSet").Select(AssetDatabase.GUIDToAssetPath)
                .SelectMany(AssetDatabase.LoadAllAssetsAtPath).OfType<CombatActionSet>()
                .Concat(Resources.FindObjectsOfTypeAll<CombatActionSet>()).Where(set => set).Distinct().ToList();
            if (knownSet && !candidates.Contains(knownSet)) candidates.Add(knownSet);
            for (int i = 0; i < candidates.Count; i++)
                foreach (var module in candidates[i].modules ?? new List<CombatModule>())
                    if (module && module.actionSet && !candidates.Contains(module.actionSet)) candidates.Add(module.actionSet);
            return candidates;
        }

        static IEnumerable<string> Successors(CombatAction action, CombatComboGroup group)
        {
            foreach (var edge in CombatComboRules.EffectiveTransitions(action, group)) if (edge != null) yield return edge.targetId;
            var sustain = action.sustain;
            if (sustain == null || !sustain.enabled) yield break;
            yield return sustain.releaseActionId; yield return sustain.exhaustedActionId; yield return sustain.maximumActionId;
            foreach (var level in sustain.chargeLevels ?? new List<CombatChargeLevel>()) if (level != null) yield return level.actionId;
        }

        static string StableId(string key)
        {
            using (var digest = SHA256.Create())
                return BitConverter.ToString(digest.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 16).Replace("-", "").ToLowerInvariant();
        }

        static string Backup(IReadOnlyList<Object> affected)
        {
            string folder = Path.Combine("Temp", "CombatEditorValidation", "ActionTimelineMigration-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(folder); var manifest = new List<string>();
            foreach (var asset in affected)
            {
                string path = AssetDatabase.GetAssetPath(asset); string stem = asset.GetType().Name + "-" + asset.GetInstanceID();
                File.WriteAllText(Path.Combine(folder, stem + ".json"), EditorJsonUtility.ToJson(asset, true), Encoding.UTF8);
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Copy(path, Path.Combine(folder, stem + Path.GetExtension(path)), false);
                    if (File.Exists(path + ".meta")) File.Copy(path + ".meta", Path.Combine(folder, stem + ".meta"), false);
                }
                manifest.Add(stem + "\t" + path);
            }
            File.WriteAllLines(Path.Combine(folder, "manifest.txt"), manifest, Encoding.UTF8); return Path.GetFullPath(folder);
        }
    }
}
