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
    public sealed class CombatBuffTimelineMigrationResult
    {
        public bool Changed { get; internal set; }
        public int AddedCues { get; internal set; }
        public string BackupFolder { get; internal set; } = "";
        public List<string> Errors { get; } = new List<string>();
        public List<Object> AffectedAssets { get; } = new List<Object>();
    }

    /// <summary>Moves legacy skill effects into their owning actions as one undoable transaction.</summary>
    public static class CombatBuffTimelineMigration
    {
        const string UndoName = "将技能 Buff 迁移到动作时间轴";

        sealed class Addition
        {
            public CombatActionSet owner;
            public CombatAction action;
            public CombatBuffCue cue;
        }

        public static bool HasLegacyEffects(CombatAbilityLibrary library)
            => library && library.abilities != null && library.abilities.Any(ability => ability != null &&
                ((ability.onActivateEffects?.Count ?? 0) > 0 || (ability.onHitEffects?.Count ?? 0) > 0));

        public static CombatBuffTimelineMigrationResult MigrateLibrary(CombatAbilityLibrary library, CombatActionSet currentSet = null)
        {
            var candidates = AssetDatabase.FindAssets("t:CombatActionSet")
                .Select(AssetDatabase.GUIDToAssetPath)
                .SelectMany(AssetDatabase.LoadAllAssetsAtPath).OfType<CombatActionSet>()
                .Concat(Resources.FindObjectsOfTypeAll<CombatActionSet>())
                .Where(set => set).Distinct().ToList();
            if (currentSet && !candidates.Contains(currentSet)) candidates.Add(currentSet);
            for (int i = 0; i < candidates.Count; i++)
                foreach (var module in candidates[i].modules ?? new List<CombatModule>())
                    if (module && module.actionSet && !candidates.Contains(module.actionSet)) candidates.Add(module.actionSet);
            return MigrateLibrary(library, candidates, true);
        }

        // Supplying the complete candidate inventory also allows deterministic tests on temporary assets.
        public static CombatBuffTimelineMigrationResult MigrateLibrary(CombatAbilityLibrary library,
            IReadOnlyList<CombatActionSet> candidateSets, bool createBackup = true)
        {
            var result = new CombatBuffTimelineMigrationResult();
            if (!HasLegacyEffects(library)) return result;
            if (candidateSets == null)
            { result.Errors.Add("Buff 时间轴迁移失败：缺少动作集引用清单，旧配置已保留。"); return result; }
            var candidates = candidateSets.Where(set => set).Distinct().ToList();
            var references = candidates.Where(set => set.abilityLibrary == library).ToList();
            if (references.Count == 0)
            { result.Errors.Add("Buff 时间轴迁移失败：该技能库尚未装配到动作集，旧配置已保留。先选择或装配动作集再迁移。"); return result; }
            result.Errors.AddRange(CombatAbilityValidation.Validate(library));
            if (result.Errors.Count != 0) return result;
            var additions = new List<Addition>();
            var plannedIds = new Dictionary<CombatAction, HashSet<string>>();
            var owners = new Dictionary<CombatAction, CombatActionSet>();
            foreach (var set in candidates)
                foreach (var action in set.actions ?? new List<CombatAction>())
                    if (action != null && !owners.ContainsKey(action)) owners.Add(action, set);
            foreach (var set in references)
                foreach (var module in set.modules ?? new List<CombatModule>())
                    if (module && module.actionSet)
                        foreach (var action in module.actionSet.actions ?? new List<CombatAction>())
                            if (action != null && !owners.ContainsKey(action)) owners.Add(action, module.actionSet);
            var bound = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var ability in library.abilities)
                if (ability != null && !string.IsNullOrEmpty(ability.actionId)) bound[ability.actionId] = ability.id;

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
                        if (byId.ContainsKey(action.id)) result.Errors.Add(set.displayName + "：动作标识重复，无法安全迁移 Buff：" + action.id);
                        else byId.Add(action.id, action);
                    }
                foreach (var ability in library.abilities)
                {
                    if (ability == null || (ability.onActivateEffects.Count == 0 && ability.onHitEffects.Count == 0)) continue;
                    if (!byId.TryGetValue(ability.actionId, out var entry))
                    {
                        result.Errors.Add(set.displayName + "：技能“" + ability.displayName + "”的入口动作缺失，未迁移任何配置；旧 Buff 已保留。");
                        continue;
                    }
                    for (int i = 0; i < ability.onActivateEffects.Count; i++)
                        Plan(entry, ability, ability.onActivateEffects[i], i, false, library, owners, additions, plannedIds, result);
                    if (ability.onHitEffects.Count == 0) continue;
                    var pending = new Queue<CombatAction>(); pending.Enqueue(entry);
                    var visited = new HashSet<string>(StringComparer.Ordinal);
                    while (pending.Count > 0)
                    {
                        var action = pending.Dequeue();
                        if (!visited.Add(action.id)) continue;
                        if (action != entry && bound.TryGetValue(action.id, out var nextAbility) && nextAbility != ability.id) continue;
                        for (int i = 0; i < ability.onHitEffects.Count; i++)
                            Plan(action, ability, ability.onHitEffects[i], i, true, library, owners, additions, plannedIds, result);
                        var group = groups.Find(value => value != null && value.id == action.comboGroupId);
                        foreach (string targetId in Successors(action, group))
                            if (!string.IsNullOrEmpty(targetId) && byId.TryGetValue(targetId, out var target)) pending.Enqueue(target);
                    }
                }
            }

            // A cue is stored on the source action asset. A different consuming library would otherwise
            // observe this cue too, so reject the whole migration rather than changing another actor's behaviour.
            var touchedActions = new HashSet<CombatAction>(plannedIds.Keys);
            foreach (var set in candidates.Where(value => value.abilityLibrary != library))
            {
                var actions = CombatConfigurationValidation.CollectActions(set, new List<string>());
                if (actions.Any(touchedActions.Contains))
                    result.Errors.Add(set.displayName + "：与当前技能库共享待迁移动作，但使用了不同的技能库；请先统一这些动作集的技能库，旧配置已保留。");
            }
            foreach (var owner in additions.Select(value => value.owner).Distinct())
                if (owner.abilityLibrary != library && !candidates.Contains(owner))
                    result.Errors.Add(owner.displayName + "：共享动作来源未装配当前技能库，无法安全迁移；旧配置已保留。");
            if (result.Errors.Count != 0) return result;

            var affected = additions.Select(value => (Object)value.owner).Distinct().ToList();
            affected.Add(library);
            if (affected.Any(value => AssetDatabase.Contains(value) && !AssetDatabase.IsOpenForEdit(value)))
            { result.Errors.Add("Buff 时间轴迁移失败：相关资产不可编辑，旧配置已保留。"); return result; }
            try
            {
                if (createBackup) result.BackupFolder = Backup(affected);
            }
            catch (Exception error)
            { result.Errors.Add("Buff 时间轴迁移失败：无法备份相关资产，旧配置已保留。" + error.Message); return result; }
            Undo.IncrementCurrentGroup(); int groupId = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName(UndoName);
            try
            {
                Undo.RegisterCompleteObjectUndo(affected.ToArray(), UndoName);
                foreach (var addition in additions)
                {
                    addition.action.buffCues = addition.action.buffCues ?? new List<CombatBuffCue>();
                    addition.action.buffCues.Add(addition.cue);
                }
                foreach (var ability in library.abilities)
                {
                    ability.onActivateEffects.Clear(); ability.onHitEffects.Clear();
                }
                foreach (var asset in affected) EditorUtility.SetDirty(asset);
                Undo.CollapseUndoOperations(groupId);
                result.Changed = true; result.AddedCues = additions.Count; result.AffectedAssets.AddRange(affected);
            }
            catch (Exception error)
            {
                Undo.RevertAllDownToGroup(groupId);
                result.Errors.Add("Buff 时间轴迁移失败，已恢复旧配置：" + error.Message);
            }
            return result;
        }

        static void Plan(CombatAction action, CombatAbilityDefinition ability, CombatEffectApplication application,
            int index, bool hit, CombatAbilityLibrary library, Dictionary<CombatAction, CombatActionSet> owners,
            List<Addition> additions, Dictionary<CombatAction, HashSet<string>> plannedIds, CombatBuffTimelineMigrationResult result)
        {
            if (!owners.TryGetValue(action, out var owner))
            { result.Errors.Add(action.displayName + "：找不到动作来源资产，旧配置已保留。"); return; }
            if (!CombatValidation.Finite(action.duration) || action.duration <= 0)
            { result.Errors.Add(action.displayName + "：动作时长无效，无法建立 Buff 范围。"); return; }
            string libraryKey = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(library));
            if (string.IsNullOrEmpty(libraryKey)) libraryKey = library.GetInstanceID().ToString();
            string id = StableId(libraryKey + ":" + ability.id + ":" + (hit ? "hit" : "start") + ":" + index);
            if (!plannedIds.TryGetValue(action, out var ids)) plannedIds.Add(action, ids = new HashSet<string>());
            if (!ids.Add(id)) return;
            var effect = library.FindEffect(application.effectId);
            var cue = new CombatBuffCue
            {
                id = id, displayName = (hit ? "命中施加：" : "动作启动：") + (effect?.displayName ?? "旧 Buff"),
                effectId = application.effectId, target = application.target, duration = application.durationOverride,
                mode = hit ? CombatBuffCueMode.HitRange : CombatBuffCueMode.ActionStart,
                start = 0, end = hit ? action.duration : 0,
                hitFrequency = CombatBuffHitFrequency.EveryHit, requiredAbilityId = ability.id
            };
            var existing = action.buffCues?.Where(value => value != null && value.id == id).ToList();
            if (existing != null && existing.Count > 0)
            {
                if (existing.Count != 1 || !Equivalent(existing[0], cue))
                    result.Errors.Add(action.displayName + "：已有同标识迁移条目的内容与旧技能 Buff 不一致，未清除旧配置；请先检查该时间轴 Buff。");
                return;
            }
            additions.Add(new Addition
            {
                owner = owner, action = action, cue = cue
            });
        }

        static bool Equivalent(CombatBuffCue existing, CombatBuffCue expected)
            => existing.effectId == expected.effectId && existing.target == expected.target &&
                existing.duration == expected.duration && existing.mode == expected.mode &&
                existing.start == expected.start && existing.end == expected.end &&
                existing.hitFrequency == expected.hitFrequency && existing.requiredAbilityId == expected.requiredAbilityId &&
                existing.conditions != null && existing.conditions.Count == 0;

        static IEnumerable<string> Successors(CombatAction action, CombatComboGroup group)
        {
            foreach (var edge in CombatComboRules.EffectiveTransitions(action, group))
                if (edge != null) yield return edge.targetId;
            var sustain = action.sustain;
            if (sustain == null || !sustain.enabled) yield break;
            yield return sustain.releaseActionId; yield return sustain.exhaustedActionId; yield return sustain.maximumActionId;
            foreach (var level in sustain.chargeLevels ?? new List<CombatChargeLevel>())
                if (level != null) yield return level.actionId;
        }

        static string StableId(string key)
        {
            using (var digest = SHA256.Create())
                return BitConverter.ToString(digest.ComputeHash(Encoding.UTF8.GetBytes(key)), 0, 16).Replace("-", "").ToLowerInvariant();
        }

        static string Backup(IReadOnlyList<Object> affected)
        {
            string folder = Path.Combine("Temp", "CombatEditorValidation", "BuffMigration-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(folder);
            var manifest = new List<string>();
            foreach (var asset in affected)
            {
                string path = AssetDatabase.GetAssetPath(asset);
                string stem = asset.GetType().Name + "-" + asset.GetInstanceID();
                File.WriteAllText(Path.Combine(folder, stem + ".json"), EditorJsonUtility.ToJson(asset, true), Encoding.UTF8);
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Copy(path, Path.Combine(folder, stem + Path.GetExtension(path)), false);
                    if (File.Exists(path + ".meta")) File.Copy(path + ".meta", Path.Combine(folder, stem + ".meta"), false);
                }
                manifest.Add(stem + "\t" + path);
            }
            File.WriteAllLines(Path.Combine(folder, "manifest.txt"), manifest, Encoding.UTF8);
            return Path.GetFullPath(folder);
        }
    }
}
