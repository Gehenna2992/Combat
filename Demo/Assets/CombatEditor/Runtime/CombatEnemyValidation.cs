using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public static partial class CombatEnemyValidation
    {
        public const int MaximumNodes = 256, MaximumDepth = 64, MaximumBlackboardEntries = 64, MaximumConditions = 32;
        public const string EmptyTreeMessage = "行为树为空，请添加根节点";
        public static List<string> Validate(CombatEnemyDefinition enemy)
            => Validate(enemy, true);

        /// <summary>训练目标可省略行为树；已指定的行为树始终完整校验。</summary>
        public static List<string> Validate(CombatEnemyDefinition enemy, bool requireBehaviorTree)
            => Validate(enemy, requireBehaviorTree, true);

        internal static List<string> Validate(CombatEnemyDefinition enemy, bool requireBehaviorTree, bool useBehavior)
        {
            var errors = ValidateSettings(enemy, useBehavior);
            if (!enemy) return errors;
            errors.AddRange(CombatValidation.Validate(enemy.actionSet));
            if (useBehavior && (requireBehaviorTree || enemy.behaviorTree)) errors.AddRange(Validate(enemy.behaviorTree, enemy.actionSet));
            return errors;
        }

        public static List<string> ValidateSettings(CombatEnemyDefinition enemy) => ValidateSettings(enemy, true);

        static List<string> ValidateSettings(CombatEnemyDefinition enemy, bool useBehavior)
        {
            var errors = new List<string>();
            if (!enemy) { errors.Add("未选择敌人配置"); return errors; }
            if (!CombatValidation.Finite(enemy.initialHealth) || enemy.initialHealth <= 0) errors.Add("敌人初始生命必须是有限正数");
            if (!CombatValidation.Finite(enemy.initialResource) || enemy.initialResource < 0) errors.Add("敌人初始资源必须是有限非负数");
            if (useBehavior && enemy.autoFollowPlayer)
            {
                if (!Nonnegative(enemy.autoFollowStopDistance)) errors.Add("战斗自动追踪的停止距离必须为有限非负数");
                if (!CombatValidation.Finite(enemy.autoFollowFallbackSpeed) || enemy.autoFollowFallbackSpeed <= 0)
                    errors.Add("战斗自动追踪的备用速度必须为有限正数");
            }
            return errors;
        }

        public static List<string> Validate(CombatBehaviorTree tree, CombatActionSet set)
            => Validate(tree, set, null);

        public static List<string> Validate(CombatBehaviorTree tree, CombatActionSet set, Action<int, CombatBehaviorNode, string> onNodeError)
        {
            int total = 0;
            return ValidateTree(tree, set, onNodeError, new HashSet<CombatBehaviorTree>(), ref total);
        }

        static List<string> ValidateTree(CombatBehaviorTree tree, CombatActionSet set, Action<int, CombatBehaviorNode, string> onNodeError,
            HashSet<CombatBehaviorTree> path, ref int total)
        {
            var errors = new List<string>();
            if (!tree) { errors.Add("未配置敌人行为树"); return errors; }
            if (tree.nodes == null || tree.blackboard == null) { errors.Add("行为节点和黑板列表不能为空"); return errors; }
            if (tree.nodes.Count == 0) { errors.Add(EmptyTreeMessage); return errors; }
            if (tree.nodes.Count > MaximumNodes) { errors.Add("行为树节点数应在 1～" + MaximumNodes + " 之间"); return errors; }
            if (path.Contains(tree) || path.Count >= MaximumDepth) { errors.Add("子树循环引用或嵌套过深"); return errors; }
            total += tree.nodes.Count;
            if (total > MaximumNodes) { errors.Add("展开子树后节点数超过 " + MaximumNodes); return errors; }
            path.Add(tree);
            if (tree.blackboard.Count > MaximumBlackboardEntries) errors.Add("黑板变量最多为 " + MaximumBlackboardEntries + " 个");
            var blackboard = new Dictionary<string, CombatBlackboardEntry>(StringComparer.Ordinal);
            foreach (var entry in tree.blackboard)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.key) || blackboard.ContainsKey(entry.key)) { errors.Add("黑板变量标识缺失或重复"); continue; }
                blackboard.Add(entry.key, entry);
                if (!Enum.IsDefined(typeof(CombatBlackboardValueKind), entry.kind) || !CombatValidation.Finite(entry.initialValue) ||
                    entry.kind == CombatBlackboardValueKind.Integer && entry.initialValue != Math.Truncate(entry.initialValue) ||
                    entry.kind == CombatBlackboardValueKind.Boolean && entry.initialValue != 0 && entry.initialValue != 1)
                    errors.Add(entry.displayName + "：黑板初始值无效；布尔值应为 0 或 1");
            }
            var actions = set ? CombatConfigurationValidation.CollectActions(set, new List<string>()) : new List<CombatAction>();
            var actionIds = new HashSet<string>(actions.Where(action => action != null).Select(action => action.id));
            var moduleIds = new HashSet<string>(set?.modules?.Where(module => module != null).Select(module => module.id) ?? Enumerable.Empty<string>());
            var nodes = new Dictionary<string, CombatBehaviorNode>(StringComparer.Ordinal);
            foreach (var node in tree.nodes)
            {
                if (node == null || string.IsNullOrWhiteSpace(node.id) || nodes.ContainsKey(node.id)) { errors.Add("行为节点标识缺失或重复"); continue; }
                nodes.Add(node.id, node);
                string label = node.displayName + "：";
                void NodeError(string message, string field)
                {
                    onNodeError?.Invoke(errors.Count, node, field);
                    errors.Add(label + message);
                }
                if (!Enum.IsDefined(typeof(CombatBehaviorNodeKind), node.kind)) NodeError("节点类型无效", nameof(node.kind));
                if (!CombatValidation.Finite(node.position.x) || !CombatValidation.Finite(node.position.y)) NodeError("图中位置必须为有限数值", null);
                if (node.children == null || node.conditions == null) { NodeError("子节点或条件列表不能为空", null); continue; }
                bool composite = node.IsComposite;
                // A new tree can run the enemy's default movement before any actions are added.
                bool rootOnly = tree.nodes.Count == 1 && node.id == tree.rootId && node.kind == CombatBehaviorNodeKind.Selector;
                if (composite && node.children.Count == 0 && !rootOnly) NodeError("选择或顺序节点必须包含子节点", nameof(node.children));
                if (!composite && node.children.Count > 0) NodeError("叶子节点不能包含子节点", nameof(node.children));
                if (node.kind == CombatBehaviorNodeKind.Condition && node.conditions.Count == 0) NodeError("条件节点至少需要一个条件", nameof(node.conditions));
                if (node.conditions.Count > MaximumConditions) NodeError("条件最多为 " + MaximumConditions + " 项", nameof(node.conditions));
                if (node.kind == CombatBehaviorNodeKind.Action)
                {
                    if (!actionIds.Contains(node.actionId ?? "")) NodeError("执行动作不存在", nameof(node.actionId));
                    if (!string.IsNullOrEmpty(node.targetModuleId) && !moduleIds.Contains(node.targetModuleId)) NodeError("目标模组不存在", nameof(node.targetModuleId));
                    if (!Nonnegative(node.blendSeconds)) NodeError("混合时间必须为有限非负数", nameof(node.blendSeconds));
                }
                if (node.kind == CombatBehaviorNodeKind.Wait && !Nonnegative(node.waitSeconds)) NodeError("等待时间必须为有限非负数", nameof(node.waitSeconds));
                if (node.kind == CombatBehaviorNodeKind.Buff)
                {
                    var effect = set && set.abilityLibrary ? set.abilityLibrary.FindEffect(node.effectId) : null;
                    if (effect == null || string.IsNullOrWhiteSpace(node.effectId)) NodeError("请从敌人动作集的技能与 Buff 库选择有效的 Buff", nameof(node.effectId));
                    if (!Nonnegative(node.buffDuration)) NodeError("Buff 持续时间必须为有限非负数", nameof(node.buffDuration));
                    bool instant = effect?.durationMode == CombatEffectDurationMode.Instant;
                    if (instant && node.buffDuration != 0) NodeError("瞬时 Buff 不能覆盖持续时间", nameof(node.buffDuration));
                    if (node.buffStacks < 1 || effect != null && node.buffStacks > (instant ? 1 : effect.maxStacks))
                        NodeError("给予层数应为正整数，且不能超过 Buff 的层数上限", nameof(node.buffStacks));
                }
                if (node.kind == CombatBehaviorNodeKind.Follow)
                {
                    if (!Enum.IsDefined(typeof(CombatFollowTarget), node.followTarget)) NodeError("追踪目标类型无效", nameof(node.followTarget));
                    if (!Nonnegative(node.stopDistance)) NodeError("停止距离必须为有限非负数", nameof(node.stopDistance));
                    if (!Nonnegative(node.fallbackSpeed) || node.fallbackSpeed == 0) NodeError("备用移动速度必须为有限正数", nameof(node.fallbackSpeed));
                    if (!Nonnegative(node.followTimeout)) NodeError("追踪超时必须为有限非负数", nameof(node.followTimeout));
                }
                if (node.kind == CombatBehaviorNodeKind.SetBlackboard)
                {
                    if (!blackboard.TryGetValue(node.blackboardKey ?? "", out var entry)) NodeError("要设置的黑板变量不存在", nameof(node.blackboardKey));
                    else if (!CombatValidation.Finite(node.blackboardValue) || entry.kind == CombatBlackboardValueKind.Boolean && node.blackboardValue != 0 && node.blackboardValue != 1)
                        NodeError("黑板写入值无效；布尔值应为 0 或 1", nameof(node.blackboardValue));
                }
                ValidateTask(node, tree, set, blackboard, NodeError);
                if (node.kind == CombatBehaviorNodeKind.RunSubtree && node.subtree)
                {
                    var issues = ValidateTree(node.subtree, set, null, path, ref total);
                    foreach (var issue in issues) NodeError("子树 · " + issue, nameof(node.subtree));
                    if (issues.Count == 0 && node.subtree.blackboard.Any(key => !blackboard.TryGetValue(key.key, out var b) || b.kind != key.kind))
                        NodeError("调用方黑板必须包含子树使用的同名同类型变量", nameof(node.subtree));
                }
                for (int index = 0; index < node.conditions.Count; index++)
                {
                    var c = node.conditions[index];
                    if (c?.disabled == true) continue;
                    void Issue(string field, string message) => NodeError("附加项 " + (index + 1) + " · " + message,
                        "conditions." + index + (field == null ? "" : "." + field));
                    ValidateAttachment(c, set, blackboard, Issue);
                    if (c != null && c.kind == CombatEnemyConditionKind.RepeatUntil) { c = c.Copy(); c.kind = c.untilKind; }
                    if (c == null || c.IsPredicate) ValidateCondition(c, actionIds, moduleIds, blackboard, Issue);
                }
            }
            if (!nodes.ContainsKey(tree.rootId ?? "")) errors.Add("行为树根节点不存在");
            var parents = nodes.Keys.ToDictionary(id => id, id => 0);
            foreach (var node in nodes.Values)
            {
                if (node.children == null) continue;
                foreach (string child in node.children)
                {
                    if (child == null || !parents.ContainsKey(child)) { onNodeError?.Invoke(errors.Count, node, nameof(node.children)); errors.Add(node.displayName + "：子节点引用失效"); continue; }
                    if (++parents[child] > 1) errors.Add(nodes[child].displayName + "：节点被重复连接或拥有多个父节点");
                }
            }
            if (parents.TryGetValue(tree.rootId ?? "", out int count) && count != 0) errors.Add("根节点不能具有父节点");
            var visiting = new HashSet<string>(); var visited = new HashSet<string>();
            if (nodes.ContainsKey(tree.rootId ?? "")) Visit(tree.rootId, 1, nodes, visiting, visited, errors);
            foreach (string id in nodes.Keys) Visit(id, 1, nodes, visiting, visited, errors);
            var reachable = new HashSet<string>();
            if (nodes.ContainsKey(tree.rootId ?? "")) Collect(tree.rootId, nodes, reachable);
            path.Remove(tree);
            if (errors.Count == 0) ValidateBranches(tree, nodes, errors, onNodeError);
            if (reachable.Count != nodes.Count) errors.Add("行为树存在未连接到根节点的节点");
            return errors;
        }

        static void ValidateCondition(CombatEnemyCondition condition, HashSet<string> actions, HashSet<string> modules,
            Dictionary<string, CombatBlackboardEntry> blackboard, Action<string, string> issue)
        {
            if (condition == null) { issue(null, "条件为空"); return; }
            if (!Enum.IsDefined(typeof(CombatConditionSubject), condition.subject)) issue("subject", "判断对象无效");
            if (!Enum.IsDefined(typeof(CombatAttributeComparison), condition.comparison)) issue("comparison", "比较方式无效");
            if (!CombatValidation.Finite(condition.value)) issue("value", "条件数值无效");
            if ((condition.kind == CombatEnemyConditionKind.Distance || condition.kind == CombatEnemyConditionKind.Angle || condition.kind == CombatEnemyConditionKind.Resource) && condition.value < 0 ||
                condition.kind == CombatEnemyConditionKind.Angle && condition.value > 180 || condition.kind == CombatEnemyConditionKind.HealthRatio && (condition.value < 0 || condition.value > 1))
                issue("value", "条件阈值超出有效范围");
            if (condition.kind == CombatEnemyConditionKind.ActionAvailable && !actions.Contains(condition.actionId ?? "")) issue("actionId", "条件动作不存在");
            if (condition.kind == CombatEnemyConditionKind.ActionAvailable && !string.IsNullOrEmpty(condition.targetModuleId) && !modules.Contains(condition.targetModuleId)) issue("targetModuleId", "条件目标模组不存在");
            if (condition.kind == CombatEnemyConditionKind.Tag && string.IsNullOrWhiteSpace(condition.key)) issue("key", "条件标签不能为空");
            if (condition.kind == CombatEnemyConditionKind.Blackboard && !blackboard.ContainsKey(condition.key ?? "")) issue("key", "条件黑板变量不存在");
            if (condition.kind == CombatEnemyConditionKind.LastOutcome)
            {
                if (!Enum.IsDefined(typeof(HitOutcome), condition.outcome)) issue("outcome", "最近攻防结果无效");
                if (!Nonnegative(condition.maxAge)) issue("maxAge", "结果有效时间无效");
            }
        }
        static bool Nonnegative(float value) => CombatValidation.Finite(value) && value >= 0;
        static void Visit(string id, int depth, Dictionary<string, CombatBehaviorNode> nodes, HashSet<string> visiting, HashSet<string> visited, List<string> errors)
        {
            if (!nodes.ContainsKey(id) || visited.Contains(id)) return;
            if (visiting.Contains(id)) { errors.Add(nodes[id].displayName + "：行为树存在循环"); return; }
            if (depth > MaximumDepth) { errors.Add("行为树深度不能超过 " + MaximumDepth); return; }
            visiting.Add(id);
            if (nodes[id].children != null) foreach (string child in nodes[id].children) if (child != null) Visit(child, depth + 1, nodes, visiting, visited, errors);
            visiting.Remove(id); visited.Add(id);
        }
        static void Collect(string root, Dictionary<string, CombatBehaviorNode> nodes, HashSet<string> reachable)
        {
            var pending = new Stack<string>(); pending.Push(root);
            while (pending.Count > 0)
            {
                string id = pending.Pop(); if (!nodes.TryGetValue(id, out var node) || !reachable.Add(id)) continue;
                if (node.children != null) foreach (string child in node.children) if (child != null) pending.Push(child);
            }
        }
    }
}
