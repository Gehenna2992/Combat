using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    /// <summary>A physical authoring reference, with the assembly used to resolve its stable IDs.</summary>
    internal sealed class CombatReferenceLocation
    {
        internal UnityEngine.Object Asset;
        internal CombatActionSet Assembly;
        internal string PropertyPath, Label, ActionId, ItemId, NodeId, DefinitionId, ComboGroupId;
        internal string BuffBranchId;
        internal int HitPage = -1;
        internal CombatTimelineItem ItemKind = CombatTimelineItem.Action;
        internal CombatAbilityCategory DefinitionCategory;
        internal bool IsDefinition;
        internal void Locate()
        {
            if (!Asset) return;
            if (IsDefinition && Asset is CombatAbilityLibrary library)
            {
                CombatAbilityEditor.OpenLibrary(library);
                EditorWindow.GetWindow<CombatAbilityEditor>().SelectItem(DefinitionCategory, DefinitionId);
            }
            else if (Asset is CombatBehaviorTree tree)
                CombatGraphWindow.OpenBehaviorTree(tree, Assembly, NodeId);
            else if (Asset is CombatReactionProfile && Assembly)
                CombatWorkbench.LocateReactionReference(Assembly);
            else if (Asset is CombatActionSet comboOwner && !string.IsNullOrEmpty(ComboGroupId))
                CombatComboGroupWindow.Open(comboOwner, ComboGroupId, ItemId,
                    PropertyPath.EndsWith(".targetId", StringComparison.Ordinal) ? nameof(ActionTransition.targetId) : null);
            else if (Asset is CombatActionSet actions && !string.IsNullOrEmpty(ActionId))
                CombatWorkbench.LocateTimelineReference(actions, ActionId, ItemKind, ItemId, BuffBranchId, HitPage);
            else if (Asset is CombatActionSet actionsOverview)
                CombatWorkbench.Open(actionsOverview);
            else if (Asset is CombatEnemyDefinition enemy)
                CombatWorkbench.OpenEnemy(enemy);
            else if (Asset is CombatTeamDefinition team)
            {
                CombatTeamEditor.Open(team);
                EditorWindow.GetWindow<CombatTeamEditor>().SelectMember(ItemId);
            }
            Selection.activeObject = Asset;
            EditorGUIUtility.PingObject(Asset);
        }
    }

    /// <summary>Runs only on request. It checks typed serialized fields rather than matching arbitrary strings.</summary>
    internal static class CombatReferenceImpact
    {
        static readonly Regex ArrayIndex = new Regex(@"(?:^|\.)(\w+)\.Array\.data\[(\d+)\]", RegexOptions.Compiled);
        static readonly HashSet<string> ActionFields = new HashSet<string>(StringComparer.Ordinal)
        { "targetId", "entryActionId", "exitActionId", "releaseActionId", "exhaustedActionId", "maximumActionId", "actionId", "armorBreakActionId" };

        sealed class Inventory
        {
            internal readonly List<CombatActionSet> Sets = Assets<CombatActionSet>();
            internal readonly List<CombatModule> Modules = Assets<CombatModule>();
            internal readonly List<CombatEnemyDefinition> Enemies = Assets<CombatEnemyDefinition>();
            internal readonly List<CombatTeamDefinition> Teams = Assets<CombatTeamDefinition>();
            internal static List<T> Assets<T>() where T : UnityEngine.Object
            {
                var result = new HashSet<T>(Resources.FindObjectsOfTypeAll<T>().Where(item => item));
                foreach (string guid in AssetDatabase.FindAssets("t:" + typeof(T).Name, new[] { "Assets" }))
                    foreach (var item in AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GUIDToAssetPath(guid)).OfType<T>())
                        if (item) result.Add(item);
                return result.ToList();
            }
        }

        internal static List<CombatReferenceLocation> FindActionReferences(CombatActionSet owner, string id)
        {
            var result = new List<CombatReferenceLocation>();
            var target = owner && owner.actions != null ? owner.actions.Find(item => item != null && item.id == id) : null;
            if (target == null || string.IsNullOrEmpty(id)) return result;
            var inventory = new Inventory(); if (!inventory.Sets.Contains(owner)) inventory.Sets.Add(owner);
            foreach (var root in inventory.Sets)
            {
                var actions = CombatConfigurationValidation.CollectActions(root, new List<string>());
                if (!actions.Any(item => ReferenceEquals(item, target))) continue;
                ScanAssembly(root, actions, (asset, property) =>
                {
                    if (asset == owner && InAction(property.propertyPath, owner, target)) return false;
                    return IsActionReference(property) && property.stringValue == id && OpportunityActionBelongsTo(property,root,target);
                }, result);
                if (root.abilityLibrary) Scan(root.abilityLibrary, root, p => p.name == "actionId" && p.propertyType == SerializedPropertyType.String && p.stringValue == id && OpportunityActionBelongsTo(p,root,target), result);
                if (root.reactionProfile) Scan(root.reactionProfile, root, p =>
                    (p.name == "actionId" || p.name == "poiseBreakActionId") && p.propertyType == SerializedPropertyType.String && p.stringValue == id, result);
                foreach (var enemy in inventory.Enemies.Where(item => item.actionSet == root && item.behaviorTree))
                    foreach (var tree in Trees(enemy.behaviorTree))
                        Scan(tree, root, p => IsTreeActionReference(p) && p.stringValue == id, result);
            }
            // Unmounted modules still hold real references to their source actions.
            foreach (var module in inventory.Modules.Where(item => item.actionSet == owner))
                Scan(module, owner, p => IsActionReference(p) && p.stringValue == id && OpportunityActionBelongsTo(p,owner,target), result);
            // A teammate candidate can reference an action outside the triggering actor's assembly.
            foreach (var root in inventory.Sets)
            {
                var actions = CombatConfigurationValidation.CollectActions(root,new List<string>());
                ScanAssembly(root,actions,(asset,p)=>!(asset==owner&&InAction(p.propertyPath,owner,target))&&IsForeignOpportunityAction(p,root,target,id),result);
                if(root.abilityLibrary)Scan(root.abilityLibrary,root,p=>IsForeignOpportunityAction(p,root,target,id),result);
            }
            foreach(var team in inventory.Teams)
                Scan(team,null,p=>
                {
                    if(p.name!="entryActionId"||p.propertyType!=SerializedPropertyType.String||p.stringValue!=id)return false;
                    int index=IndexOf(p.propertyPath,"members");
                    var source=index>=0&&index<(team.members?.Count??0)?team.members[index]?.actionSet:null;
                    return source&&CombatConfigurationValidation.CollectActions(source,new List<string>()).Any(action=>ReferenceEquals(action,target));
                },result);
            foreach(var library in Inventory.Assets<CombatAbilityLibrary>())
                Scan(library,null,p=>IsForeignOpportunityAction(p,null,target,id),result);
            return Unique(result);
        }

        internal static List<CombatReferenceLocation> FindDefinitionReferences(CombatAbilityLibrary library, CombatAbilityCategory category, string id, CombatActionSet context = null)
        {
            var result = new List<CombatReferenceLocation>();
            if (!library || string.IsNullOrEmpty(id)) return result;
            var inventory = new Inventory(); if (context && !inventory.Sets.Contains(context)) inventory.Sets.Add(context);
            Scan(library, context, p => !InDefinition(p.propertyPath, library, category, id) && IsDefinitionReference(p, category, id) && DefinitionLibrary(p,context,library)==library, result);
            foreach (var root in inventory.Sets)
            {
                var actions = CombatConfigurationValidation.CollectActions(root, new List<string>());
                ScanAssembly(root, actions, (asset, p) => IsDefinitionReference(p, category, id) && DefinitionLibrary(p,root,root.abilityLibrary)==library, result);
                if(root.abilityLibrary)Scan(root.abilityLibrary,root,p=>!(root.abilityLibrary==library&&InDefinition(p.propertyPath,library,category,id))&&IsDefinitionReference(p,category,id)&&DefinitionLibrary(p,root,root.abilityLibrary)==library,result);
            }
            if (category == CombatAbilityCategory.Effect || category == CombatAbilityCategory.Attribute)
                foreach (var enemy in inventory.Enemies)
                    if (enemy.behaviorTree && enemy.actionSet && enemy.actionSet.abilityLibrary == library)
                        foreach (var tree in Trees(enemy.behaviorTree))
                            Scan(tree, enemy.actionSet, p => IsTreeDefinitionReference(p, category, id), result);
            foreach(var other in Inventory.Assets<CombatAbilityLibrary>().Where(item=>item!=library))
                Scan(other,null,p=>IsDefinitionReference(p,category,id)&&DefinitionLibrary(p,null,other)==library,result);
            return Unique(result);
        }

        internal static List<CombatReferenceLocation> FindAssetReferences(UnityEngine.Object asset)
        {
            var result = new List<CombatReferenceLocation>(); if (!asset) return result;
            var inventory = new Inventory();
            var candidates = new HashSet<UnityEngine.Object>(inventory.Sets.Cast<UnityEngine.Object>());
            candidates.UnionWith(inventory.Modules); candidates.UnionWith(inventory.Enemies); candidates.UnionWith(inventory.Teams);
            candidates.UnionWith(Inventory.Assets<CombatAbilityLibrary>());
            candidates.UnionWith(Inventory.Assets<CombatBehaviorTree>());
            foreach (var candidate in candidates.Where(item => item && item != asset))
                Scan(candidate, candidate as CombatActionSet, p => p.propertyType == SerializedPropertyType.ObjectReference && p.objectReferenceValue == asset, result);
            string targetPath = AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrEmpty(targetPath))
                foreach (string guid in AssetDatabase.FindAssets("t:Prefab t:Scene", new[] { "Assets" }))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (path == targetPath || !AssetDatabase.GetDependencies(path, false).Contains(targetPath)) continue;
                    var consumer = AssetDatabase.LoadMainAssetAtPath(path);
                    if (consumer) result.Add(new CombatReferenceLocation { Asset = consumer, PropertyPath = "", Label = consumer.name + (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) ? " · 场景引用" : " · 预制体引用") });
                }
            return Unique(result);
        }

        internal static string EnemyCopySummary(CombatActionSet actions)
        {
            var shared = new List<string>();
            if (actions)
            {
                if (actions.abilityLibrary) shared.Add("技能与 Buff 库");
                if (actions.reactionProfile) shared.Add("受击响应");
                if (actions.inputProfile) shared.Add("输入配置");
                if (actions.modules?.Any(item => item) == true) shared.Add("战斗模组及其来源动作集");
                if (actions.actions?.Any(action => action?.windows?.Any(window => HitFeedbackAssets(window).Any()) == true) == true) shared.Add("打击反馈");
                if (actions.actions?.Any(action => action != null && (action.clip || action.mask || action.effectCues?.Any(item => item != null && item.prefab) == true || action.audioCues?.Any(item => item != null && item.clip) == true)) == true) shared.Add("动画、音效或特效资源");
            }
            return "已独立复制：敌人、动作集和行为树。" + (shared.Count == 0 ? "当前没有其他共享配置。" : "仍共享：" + string.Join("、", shared) + "。修改这些共享资产会影响其他引用方；需要单独调整时先创建独立副本。");
        }

        internal static IEnumerable<HitFeedbackProfile> HitFeedbackAssets(CombatWindow window)
        {
            if (window == null) yield break;
            foreach (var profile in Profiles(window)) yield return profile;
            if (window.buffBranches == null) yield break;
            foreach (var branch in window.buffBranches)
            {
                if (branch == null) continue;
                if (branch.feedback) yield return branch.feedback;
                foreach (var profile in Profiles(branch.settings)) yield return profile;
            }

            static IEnumerable<HitFeedbackProfile> Profiles(CombatHitSettings settings)
            {
                if (settings == null) yield break;
                if (settings.feedback) yield return settings.feedback;
                if (settings.outcomeFeedbacks == null) yield break;
                foreach (var item in settings.outcomeFeedbacks)
                    if (item != null && item.feedback) yield return item.feedback;
            }
        }

        static void ScanAssembly(CombatActionSet root, List<CombatAction> actions, Func<UnityEngine.Object, SerializedProperty, bool> matches, List<CombatReferenceLocation> result)
        {
            Scan(root, root, p => matches(root, p), result);
            var groups = CombatComboValidation.CollectGroups(root, actions, new List<string>());
            foreach (var module in root.modules ?? new List<CombatModule>())
            {
                if (!module) continue;
                Scan(module, root, p =>
                {
                    // Entry transitions can target the whole assembly; membership/entry/exit belong to the module's source.
                    if (IsActionReference(p) && !p.propertyPath.StartsWith("entryTransitions.", StringComparison.Ordinal))
                    {
                        var source = module.actionSet ? module.actionSet : root;
                        var member = source.actions?.Find(item => item != null && item.id == p.stringValue);
                        if (member == null || !actions.Any(item => ReferenceEquals(item, member))) return false;
                    }
                    return matches(module, p);
                }, result);
                if (!module.actionSet || module.actionSet == root) continue;
                var imported = module.actionSet;
                Scan(imported, root, p =>
                {
                    int index = IndexOf(p.propertyPath, "actions");
                    if (index >= 0) return index < (imported.actions?.Count ?? 0) && actions.Any(item => ReferenceEquals(item, imported.actions[index])) && matches(imported, p);
                    index = IndexOf(p.propertyPath, "comboGroups");
                    return index >= 0 && index < (imported.comboGroups?.Count ?? 0) && groups.Any(item => ReferenceEquals(item, imported.comboGroups[index])) && matches(imported, p);
                }, result);
            }
        }

        static bool IsActionReference(SerializedProperty property) => property.propertyType == SerializedPropertyType.String &&
            (ActionFields.Contains(property.name) || property.name == "requestedActionId" || property.propertyPath.Contains("actionIds.Array.data["));

        static IEnumerable<CombatBehaviorTree> Trees(CombatBehaviorTree root)
        {
            var seen = new HashSet<CombatBehaviorTree>();
            var pending = new Stack<CombatBehaviorTree>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var tree = pending.Pop();
                if (!tree || !seen.Add(tree)) continue;
                yield return tree;
                if (tree.nodes == null) continue;
                foreach (var node in tree.nodes)
                    if (node?.kind == CombatBehaviorNodeKind.RunSubtree && node.subtree) pending.Push(node.subtree);
            }
        }

        static CombatEnemyConditionKind TreeCondition(SerializedProperty parent)
        {
            var kind = (CombatEnemyConditionKind)parent.FindPropertyRelative("kind").intValue;
            return kind == CombatEnemyConditionKind.RepeatUntil
                ? (CombatEnemyConditionKind)parent.FindPropertyRelative("untilKind").intValue : kind;
        }

        static bool IsTreeActionReference(SerializedProperty property)
        {
            if (property.name != "actionId" || property.propertyType != SerializedPropertyType.String) return false;
            var parent = property.serializedObject.FindProperty(ParentPath(property.propertyPath));
            if (property.propertyPath.Contains(".conditions.Array."))
                return TreeCondition(parent) is CombatEnemyConditionKind.ActionAvailable or CombatEnemyConditionKind.CurrentAction;
            return parent.FindPropertyRelative("kind").intValue == (int)CombatBehaviorNodeKind.Action;
        }

        static bool IsTreeDefinitionReference(SerializedProperty property, CombatAbilityCategory category, string id)
        {
            if (property.propertyType != SerializedPropertyType.String || property.stringValue != id) return false;
            var parent = property.serializedObject.FindProperty(ParentPath(property.propertyPath));
            if (property.propertyPath.Contains(".conditions.Array."))
            {
                var kind = TreeCondition(parent);
                if (category == CombatAbilityCategory.Attribute)
                    return property.name == "attributeId" && (kind is CombatEnemyConditionKind.Attribute or CombatEnemyConditionKind.UpdateAttribute);
                return property.name == "key" && kind == CombatEnemyConditionKind.HasBuff;
            }
            return category == CombatAbilityCategory.Effect && property.name == "effectId" &&
                (CombatBehaviorNodeKind)parent.FindPropertyRelative("kind").intValue is CombatBehaviorNodeKind.Buff or CombatBehaviorNodeKind.RemoveBuff;
        }

        static bool IsDefinitionReference(SerializedProperty property, CombatAbilityCategory category, string id)
        {
            if(category==CombatAbilityCategory.StateRule)return false;
            if (property.propertyType != SerializedPropertyType.String || property.stringValue != id) return false;
            if (category == CombatAbilityCategory.Ability) return property.name == "requiredAbilityId" || property.name == "abilityId";
            if (category == CombatAbilityCategory.Attribute && property.name == "attributeId" ||
                category == CombatAbilityCategory.Effect && (property.name == "effectId" || property.name == "parrySuccessEffectId")) return true;
            if (property.name != "key") return false;
            var kind = property.serializedObject.FindProperty(ParentPath(property.propertyPath) + ".kind");
            if (kind == null || kind.propertyType != SerializedPropertyType.Enum || !kind.enumNames.Contains("Attribute") || !kind.enumNames.Contains("Effect")) return false;
            return category == CombatAbilityCategory.Attribute
                ? kind.intValue == (int)CombatConditionKind.Attribute
                : kind.intValue == (int)CombatConditionKind.Effect || kind.intValue == (int)CombatConditionKind.EffectStacks;
        }

        static void Scan(UnityEngine.Object asset, CombatActionSet assembly, Func<SerializedProperty, bool> predicate, List<CombatReferenceLocation> result)
        {
            if (!asset) return;
            var serialized = new SerializedObject(asset); var property = serialized.GetIterator();
            while (property.Next(true)) if (predicate(property)) result.Add(Location(asset, assembly, property));
        }

        static CombatReferenceLocation Location(UnityEngine.Object asset, CombatActionSet assembly, SerializedProperty property)
        {
            var result = new CombatReferenceLocation { Asset = asset, Assembly = assembly, PropertyPath = property.propertyPath };
            var names = new List<string>();
            var identity = new SerializedObject(asset).FindProperty("displayName"); names.Add(identity?.stringValue ?? asset.name);
            foreach (Match match in ArrayIndex.Matches(property.propertyPath))
            {
                string collection = match.Groups[1].Value;
                var element = property.serializedObject.FindProperty(property.propertyPath.Substring(0, match.Index + match.Length).TrimStart('.'));
                if (element == null) continue;
                string displayName = element.propertyType == SerializedPropertyType.Generic ? element.FindPropertyRelative("displayName")?.stringValue : null;
                string collectionLabel = collection == "modifiers" && asset is CombatAbilityLibrary ? "属性变化" :
                    collection == "conditions" || collection == "removalConditions" || collection == "entryConditions" || collection == "exitConditions" ? "条件" : ChineseInspector.Label(collection);
                names.Add(string.IsNullOrEmpty(displayName) ? collectionLabel + " " + (int.Parse(match.Groups[2].Value) + 1) : displayName);
                string stableId = element.propertyType == SerializedPropertyType.Generic ? element.FindPropertyRelative("id")?.stringValue : null;
                if (collection == "actions") result.ActionId = stableId;
                else if (collection == "nodes") result.NodeId = stableId;
                else if (asset is CombatTeamDefinition && collection == "members") result.ItemId = stableId;
                else if (asset is CombatAbilityLibrary && (collection == "attributes" || collection == "effects" || collection == "abilities" || collection == "stateRules"))
                {
                    result.IsDefinition = true; result.DefinitionId = stableId;
                    result.DefinitionCategory = collection == "attributes" ? CombatAbilityCategory.Attribute : collection == "effects" ? CombatAbilityCategory.Effect : collection == "abilities" ? CombatAbilityCategory.Ability : CombatAbilityCategory.StateRule;
                }
                else if (collection == "windows") { result.ItemKind = CombatTimelineItem.Window; result.ItemId = stableId; }
                else if (collection == "buffBranches" && result.ItemKind == CombatTimelineItem.Window)
                {
                    result.BuffBranchId = stableId;
                    result.HitPage = property.propertyPath.Contains(".effectRules.") ? 1 :
                        property.name == "feedback" || property.name == "hitSoundOverride" ? 2 : 0;
                }
                else if (collection == "transitions") { result.ItemKind = CombatTimelineItem.Transition; result.ItemId = stableId; }
                else if (collection == "interruptWindows") { result.ItemKind = CombatTimelineItem.InterruptWindow; result.ItemId = stableId; }
                else if (collection == "buffCues") { result.ItemKind = CombatTimelineItem.Buff; result.ItemId = stableId; }
                else if (collection == "comboGroups" && asset is CombatActionSet) result.ComboGroupId = stableId;
                else if (collection == "sharedTransitions" && asset is CombatActionSet) result.ItemId = stableId;
            }
            if (property.propertyPath.Contains(".sustain.")) result.ItemKind = CombatTimelineItem.Sustain;
            else if (property.propertyPath.Contains(".skill.")) result.ItemKind = CombatTimelineItem.Activation;
            string field = property.name == "key" ? "条件引用" : property.name.StartsWith("data[", StringComparison.Ordinal) ? "成员动作" :
                property.name == "actionId" ? property.propertyPath.Contains(".choices.") ? "机会执行动作" : asset is CombatAbilityLibrary ? "技能入口动作" : asset is CombatBehaviorTree ? "动作引用" : asset is CombatReactionProfile ? "响应动作" : "目标动作" : asset is CombatTeamDefinition && property.name=="entryActionId" ? "入场动作" : ChineseInspector.Label(property.name);
            names.Add(field); result.Label = string.Join(" → ", names); return result;
        }

        static int IndexOf(string path, string collection)
        {
            foreach (Match match in ArrayIndex.Matches(path)) if (match.Groups[1].Value == collection) return int.Parse(match.Groups[2].Value);
            return -1;
        }
        static bool InAction(string path, CombatActionSet set, CombatAction action)
        { int index = IndexOf(path, "actions"); return index >= 0 && index < set.actions.Count && ReferenceEquals(set.actions[index], action); }
        static bool InDefinition(string path, CombatAbilityLibrary library, CombatAbilityCategory category, string id)
        {
            string collection = category == CombatAbilityCategory.Attribute ? "attributes" : category == CombatAbilityCategory.Effect ? "effects" : category == CombatAbilityCategory.Ability ? "abilities" : "stateRules";
            int index = IndexOf(path, collection); if (index < 0) return false;
            var array = new SerializedObject(library).FindProperty(collection);
            return index < array.arraySize && array.GetArrayElementAtIndex(index).FindPropertyRelative("id").stringValue == id;
        }
        static string ParentPath(string path) { int dot = path.LastIndexOf('.'); return dot < 0 ? "" : path.Substring(0, dot); }
        static bool OpportunityActionBelongsTo(SerializedProperty property,CombatActionSet context,CombatAction target)
        {
            if(property.name!="actionId")return true;
            var parent=property.serializedObject.FindProperty(ParentPath(property.propertyPath));
            var member=parent?.FindPropertyRelative("memberId");
            if(member==null)return true;
            var source=OpportunityContext(property,context);
            if(!string.IsNullOrEmpty(member.stringValue))source=source&&source.teamDefinition?source.teamDefinition.FindMember(member.stringValue)?.actionSet:null;
            return source&&CombatConfigurationValidation.CollectActions(source,new List<string>()).Any(action=>ReferenceEquals(action,target));
        }
        static bool IsForeignOpportunityAction(SerializedProperty property,CombatActionSet context,CombatAction target,string id)
        {
            if(property.name!="actionId"||property.propertyType!=SerializedPropertyType.String||property.stringValue!=id)return false;
            var member=property.serializedObject.FindProperty(ParentPath(property.propertyPath))?.FindPropertyRelative("memberId");
            return member!=null&&(!string.IsNullOrEmpty(member.stringValue)||OpportunityContext(property,context)!=context)&&OpportunityActionBelongsTo(property,context,target);
        }
        static CombatActionSet OpportunityContext(SerializedProperty property,CombatActionSet fallback)
        {
            int index=property.propertyPath.LastIndexOf(".choices.",StringComparison.Ordinal);
            if(index<0)return fallback;
            var opportunity=property.serializedObject.FindProperty(property.propertyPath.Substring(0,index));
            return opportunity?.FindPropertyRelative("recipient")?.intValue==(int)CombatOpportunityRecipient.Instigator?
                opportunity.FindPropertyRelative("recipientActionSet")?.objectReferenceValue as CombatActionSet:fallback;
        }
        static CombatAbilityLibrary DefinitionLibrary(SerializedProperty property,CombatActionSet context,CombatAbilityLibrary fallback)
        {
            int index=property.propertyPath.LastIndexOf(".choices.",StringComparison.Ordinal);
            if(index<0)return fallback;
            var parent=property.serializedObject.FindProperty(ParentPath(property.propertyPath));
            var subject=parent?.FindPropertyRelative("subject");
            if(subject==null||subject.intValue!=(int)CombatConditionSubject.Self)return fallback;
            var source=OpportunityContext(property,context);
            int conditionIndex=property.propertyPath.IndexOf(".conditions.",index,StringComparison.Ordinal);
            if(conditionIndex<0)return fallback;
            string choicesPath=property.propertyPath.Substring(0,conditionIndex);
            var member=property.serializedObject.FindProperty(choicesPath)?.FindPropertyRelative("memberId");
            if(member!=null&&!string.IsNullOrEmpty(member.stringValue))source=source&&source.teamDefinition?source.teamDefinition.FindMember(member.stringValue)?.actionSet:null;
            if(source)return source.abilityLibrary;
            var opportunity=property.serializedObject.FindProperty(property.propertyPath.Substring(0,index));
            bool foreign=opportunity?.FindPropertyRelative("recipient")?.intValue==(int)CombatOpportunityRecipient.Instigator||!string.IsNullOrEmpty(member?.stringValue);
            return context||foreign?null:fallback;
        }
        static List<CombatReferenceLocation> Unique(List<CombatReferenceLocation> values) => values.GroupBy(item => item.Asset.GetInstanceID() + ":" + item.PropertyPath).Select(group => group.First()).OrderBy(item => item.Label, StringComparer.Ordinal).ToList();
    }
}
