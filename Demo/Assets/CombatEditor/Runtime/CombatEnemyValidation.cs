using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public static class CombatEnemyValidation
    {
        public const int MaximumNodes = 256, MaximumDepth = 64, MaximumBlackboardEntries = 64, MaximumConditions = 32;
        public const string EmptyTreeMessage = "行为树为空，请添加根节点";
        public static List<string> Validate(CombatEnemyDefinition enemy)
            => Validate(enemy, true);

        /// <summary>训练目标可省略行为树；已指定的行为树始终完整校验。</summary>
        public static List<string> Validate(CombatEnemyDefinition enemy, bool requireBehaviorTree)
        {
            var errors = new List<string>();
            if (!enemy) { errors.Add("未选择敌人配置"); return errors; }
            if (!CombatValidation.Finite(enemy.initialHealth) || enemy.initialHealth <= 0) errors.Add("敌人初始生命必须是有限正数");
            if (!CombatValidation.Finite(enemy.initialResource) || enemy.initialResource < 0) errors.Add("敌人初始资源必须是有限非负数");
            errors.AddRange(CombatValidation.Validate(enemy.actionSet));
            if (requireBehaviorTree || enemy.behaviorTree) errors.AddRange(Validate(enemy.behaviorTree, enemy.actionSet));
            return errors;
        }

        public static List<string> Validate(CombatBehaviorTree tree, CombatActionSet set)
        {
            var errors = new List<string>();
            if (!tree) { errors.Add("未配置敌人行为树"); return errors; }
            if (tree.nodes == null || tree.blackboard == null) { errors.Add("行为节点和黑板列表不能为空"); return errors; }
            if (tree.nodes.Count == 0) { errors.Add(EmptyTreeMessage); return errors; }
            if (tree.nodes.Count > MaximumNodes) { errors.Add("行为树节点数应在 1～" + MaximumNodes + " 之间"); return errors; }
            if (tree.blackboard.Count > MaximumBlackboardEntries) errors.Add("黑板变量最多为 " + MaximumBlackboardEntries + " 个");
            var blackboard = new Dictionary<string, CombatBlackboardEntry>(StringComparer.Ordinal);
            foreach (var entry in tree.blackboard)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.key) || blackboard.ContainsKey(entry.key)) { errors.Add("黑板变量标识缺失或重复"); continue; }
                blackboard.Add(entry.key, entry);
                if (!Enum.IsDefined(typeof(CombatBlackboardValueKind), entry.kind) || !CombatValidation.Finite(entry.initialValue) ||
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
                if (!Enum.IsDefined(typeof(CombatBehaviorNodeKind), node.kind)) errors.Add(label + "节点类型无效");
                if (!CombatValidation.Finite(node.position.x) || !CombatValidation.Finite(node.position.y)) errors.Add(label + "图中位置必须为有限数值");
                if (node.children == null || node.conditions == null) { errors.Add(label + "子节点或条件列表不能为空"); continue; }
                bool composite = node.kind == CombatBehaviorNodeKind.Selector || node.kind == CombatBehaviorNodeKind.Sequence;
                if (composite && node.children.Count == 0) errors.Add(label + "选择或顺序节点必须包含子节点");
                if (!composite && node.children.Count > 0) errors.Add(label + "叶子节点不能包含子节点");
                if (node.kind == CombatBehaviorNodeKind.Condition && node.conditions.Count == 0) errors.Add(label + "条件节点至少需要一个条件");
                if (node.conditions.Count > MaximumConditions) errors.Add(label + "条件最多为 " + MaximumConditions + " 项");
                if (node.kind == CombatBehaviorNodeKind.Action)
                {
                    if (!actionIds.Contains(node.actionId ?? "")) errors.Add(label + "执行动作不存在");
                    if (!string.IsNullOrEmpty(node.targetModuleId) && !moduleIds.Contains(node.targetModuleId)) errors.Add(label + "目标模组不存在");
                    if (!Nonnegative(node.blendSeconds)) errors.Add(label + "混合时间必须为有限非负数");
                }
                if (node.kind == CombatBehaviorNodeKind.Wait && !Nonnegative(node.waitSeconds)) errors.Add(label + "等待时间必须为有限非负数");
                if (node.kind == CombatBehaviorNodeKind.SetBlackboard)
                {
                    if (!blackboard.TryGetValue(node.blackboardKey ?? "", out var entry)) errors.Add(label + "要设置的黑板变量不存在");
                    else if (!CombatValidation.Finite(node.blackboardValue) || entry.kind == CombatBlackboardValueKind.Boolean && node.blackboardValue != 0 && node.blackboardValue != 1)
                        errors.Add(label + "黑板写入值无效；布尔值应为 0 或 1");
                }
                foreach (var condition in node.conditions) ValidateCondition(condition, label, actionIds, moduleIds, blackboard, errors);
            }
            if (!nodes.ContainsKey(tree.rootId ?? "")) errors.Add("行为树根节点不存在");
            var parents = nodes.Keys.ToDictionary(id => id, id => 0);
            foreach (var node in nodes.Values)
            {
                if (node.children == null) continue;
                foreach (string child in node.children)
                {
                    if (child == null || !parents.ContainsKey(child)) { errors.Add(node.displayName + "：子节点引用失效"); continue; }
                    if (++parents[child] > 1) errors.Add(nodes[child].displayName + "：节点被重复连接或拥有多个父节点");
                }
            }
            if (parents.TryGetValue(tree.rootId ?? "", out int count) && count != 0) errors.Add("根节点不能具有父节点");
            var visiting = new HashSet<string>(); var visited = new HashSet<string>();
            if (nodes.ContainsKey(tree.rootId ?? "")) Visit(tree.rootId, 1, nodes, visiting, visited, errors);
            foreach (string id in nodes.Keys) Visit(id, 1, nodes, visiting, visited, errors);
            var reachable = new HashSet<string>();
            if (nodes.ContainsKey(tree.rootId ?? "")) Collect(tree.rootId, nodes, reachable);
            if (reachable.Count != nodes.Count) errors.Add("行为树存在未连接到根节点的节点");
            return errors;
        }

        static void ValidateCondition(CombatEnemyCondition condition, string label, HashSet<string> actions, HashSet<string> modules,
            Dictionary<string, CombatBlackboardEntry> blackboard, List<string> errors)
        {
            if (condition == null) { errors.Add(label + "条件为空"); return; }
            if (!Enum.IsDefined(typeof(CombatEnemyConditionKind), condition.kind) || !Enum.IsDefined(typeof(CombatConditionSubject), condition.subject) ||
                !Enum.IsDefined(typeof(CombatAttributeComparison), condition.comparison) || !CombatValidation.Finite(condition.value))
                errors.Add(label + "条件类型、对象、比较方式或数值无效");
            if ((condition.kind == CombatEnemyConditionKind.Distance || condition.kind == CombatEnemyConditionKind.Angle || condition.kind == CombatEnemyConditionKind.Resource) && condition.value < 0 ||
                condition.kind == CombatEnemyConditionKind.Angle && condition.value > 180 || condition.kind == CombatEnemyConditionKind.HealthRatio && (condition.value < 0 || condition.value > 1))
                errors.Add(label + "条件阈值超出有效范围");
            if (condition.kind == CombatEnemyConditionKind.ActionAvailable && !actions.Contains(condition.actionId ?? "")) errors.Add(label + "条件动作不存在");
            if (condition.kind == CombatEnemyConditionKind.ActionAvailable && !string.IsNullOrEmpty(condition.targetModuleId) && !modules.Contains(condition.targetModuleId)) errors.Add(label + "条件目标模组不存在");
            if (condition.kind == CombatEnemyConditionKind.Tag && string.IsNullOrWhiteSpace(condition.key)) errors.Add(label + "条件标签不能为空");
            if (condition.kind == CombatEnemyConditionKind.Blackboard && !blackboard.ContainsKey(condition.key ?? "")) errors.Add(label + "条件黑板变量不存在");
            if (condition.kind == CombatEnemyConditionKind.LastOutcome && (!Enum.IsDefined(typeof(HitOutcome), condition.outcome) || !Nonnegative(condition.maxAge))) errors.Add(label + "最近攻防结果或有效时间无效");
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
