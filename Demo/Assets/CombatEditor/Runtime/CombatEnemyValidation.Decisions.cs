using System;
using System.Collections.Generic;
using System.Linq;
using K = CombatEditor.CombatEnemyConditionKind;
using N = CombatEditor.CombatBehaviorNodeKind;

namespace CombatEditor
{
    public static partial class CombatEnemyValidation
    {
        static bool Unit(float value) => Nonnegative(value) && value <= 1;
        static bool Positive(float value) => Nonnegative(value) && value > 0;
        static bool Accepts(CombatBlackboardValueKind kind, float value) => CombatValidation.Finite(value) &&
            (kind == CombatBlackboardValueKind.Number || (kind == CombatBlackboardValueKind.Boolean ? value == 0 || value == 1 : value == Math.Truncate(value)));

        static void ValidateAttachment(CombatEnemyCondition c, CombatActionSet set, Dictionary<string, CombatBlackboardEntry> keys,
            Action<string, string> Issue)
        {
            if (c == null) return;
            if (!Enum.IsDefined(typeof(K), c.kind)) Issue(null, "修饰节点类型无效");
            if (c.kind == K.Interval || c.kind == K.TimeLimit || c.IsService && c.kind != K.MaintainFacing)
            {
                if (!Positive(c.seconds)) Issue("seconds", "间隔或时限必须为有限正数");
                if (c.kind != K.TimeLimit && (!Nonnegative(c.deviation) || c.deviation >= c.seconds && Positive(c.seconds)))
                    Issue("deviation", "随机偏差应非负且小于间隔");
            }
            if (c.kind == K.Probability)
            {
                if (!Unit(c.probability)) Issue("probability", "成功概率应在 0～1 之间");
                if (!Nonnegative(c.retrySeconds) || c.probabilityMode == CombatProbabilityMode.Periodic && c.retrySeconds == 0)
                    Issue("retrySeconds", "重试间隔应非负，固定间隔应大于零");
            }
            if (c.kind == K.Loop && c.count < 0) Issue("count", "循环次数不能小于零");
            if (c.kind == K.RepeatUntil && (uint)c.untilKind > (uint)K.CombatTime) Issue("untilKind", "请选择结束条件");
            var kind = c.kind == K.RepeatUntil ? c.untilKind : c.kind;
            if (kind == K.HasBuff)
            {
                if (set?.abilityLibrary?.FindEffect(c.key) == null) Issue("key", "请选择有效 Buff");
                if (!Nonnegative(c.value) || c.value != Math.Truncate(c.value)) Issue("value", "Buff 层数应为非负整数");
            }
            if ((kind == K.Attribute || kind == K.UpdateAttribute) && set?.abilityLibrary?.FindAttribute(c.attributeId) == null)
                Issue("attributeId", "请选择有效属性");
            if (kind == K.CurrentAction && string.IsNullOrEmpty(c.actionId)) Issue("actionId", "未指定当前动作");
            if (kind == K.CombatTime && !Nonnegative(c.value)) Issue("value", "战斗时间不能为负");
            if (kind == K.UpdatePhase && !Unit(c.value)) Issue("value", "阶段切换生命比例应在 0～1 之间");
            if (kind == K.Once && c.onceReset == CombatOnceReset.Phase || kind >= K.UpdateDistance && kind <= K.UpdateBlackboard)
            {
                if (!keys.TryGetValue(c.key ?? "", out var entry)) Issue("key", "请选择有效黑板变量");
                else if (kind == K.UpdateBlackboard && !Accepts(entry.kind, c.value)) Issue("value", "写入值与黑板类型不匹配");
                else if (kind == K.UpdatePhase && entry.kind == CombatBlackboardValueKind.Boolean ||
                    kind >= K.UpdateDistance && kind <= K.UpdateAttribute && entry.kind != CombatBlackboardValueKind.Number)
                    Issue("key", "输出类型与黑板变量不匹配");
            }
        }

        static void ValidateTask(CombatBehaviorNode n, CombatBehaviorTree tree, CombatActionSet set,
            Dictionary<string, CombatBlackboardEntry> keys, Action<string, string> error)
        {
            if (n.kind == N.SimpleParallel && n.children.Count != 2) error("简单并行需要一个主任务和一个后台分支", "children");
            if (n.kind == N.Parallel)
            {
                if (n.successPolicy == CombatParallelPolicy.Count && (n.successCount < 1 || n.successCount > n.children.Count)) error("成功数超出子节点数量范围", "successCount");
                if (n.failurePolicy == CombatParallelPolicy.Count && (n.failureCount < 1 || n.failureCount > n.children.Count)) error("失败数超出子节点数量范围", "failureCount");
            }
            if (n.kind == N.WeightedSelector && n.avoidRecent < 0) error("避免重复次数不能为负", "avoidRecent");
            if (n.kind == N.RandomWait && !Nonnegative(n.waitSeconds)) error("最短等待必须非负", "waitSeconds");
            if (n.kind == N.RandomWait && (!Nonnegative(n.maximumWait) || n.maximumWait < n.waitSeconds)) error("最长等待不得小于最短等待", "maximumWait");
            if (n.kind == N.RemoveBuff && set?.abilityLibrary?.FindEffect(n.effectId) == null) error("请选择要移除的 Buff", "effectId");
            if (n.kind == N.RunSubtree && !n.subtree) error("请选择子树资产", "subtree");
            if (n.kind == N.Strafe && !Positive(n.waitSeconds)) error("横移时间必须为正数", "waitSeconds");
            if (n.kind == N.MoveAway || n.kind == N.MaintainDistance || n.kind == N.Strafe)
            {
                if (!Positive(n.fallbackSpeed)) error("备用移动速度必须为正数", "fallbackSpeed");
                if (n.kind != N.Strafe && !Nonnegative(n.stopDistance)) error("目标距离必须非负", "stopDistance");
                if (n.kind != N.Strafe && !Nonnegative(n.followTimeout)) error("移动超时必须非负", "followTimeout");
                if (n.kind == N.MaintainDistance && (!Nonnegative(n.maxDistance) || n.maxDistance < n.stopDistance)) error("最大距离不得小于最小距离", "maxDistance");
            }
            if (n.kind == N.ModifyBlackboard)
            {
                if (!keys.TryGetValue(n.blackboardKey ?? "", out var b) || b.kind == CombatBlackboardValueKind.Boolean) error("请选择数值或整数变量", "blackboardKey");
                if (!CombatValidation.Finite(n.blackboardValue) || n.operation == CombatBlackboardOperation.Divide && n.blackboardValue == 0) error("运算值无效或除数为零", "blackboardValue");
            }
            if (n.kind == N.SetBlackboard && keys.TryGetValue(n.blackboardKey ?? "", out var key) &&
                key.kind == CombatBlackboardValueKind.Integer && !Accepts(key.kind, n.blackboardValue)) error("整数黑板变量不能写入小数", "blackboardValue");
        }

        static void ValidateBranches(CombatBehaviorTree tree, Dictionary<string, CombatBehaviorNode> nodes, List<string> errors,
            Action<int, CombatBehaviorNode, string> locate)
        {
            void Report(CombatBehaviorNode node, string field, string message)
            {
                locate?.Invoke(errors.Count, node, field);
                errors.Add(node.displayName + "：" + message);
            }
            int Owners(CombatBehaviorNode node)
            {
                if (node.disabled) return 0;
                int mask = node.kind == N.Action ? 1 : node.OwnsMovement ? 2 : 0;
                foreach (string id in node.children) mask |= Owners(nodes[id]);
                if (node.kind == N.RunSubtree)
                    foreach (var task in node.subtree.nodes)
                        if (!task.disabled) mask |= task.kind == N.Action ? 1 : task.OwnsMovement ? 2 : task.kind == N.RunSubtree ? 3 : 0;
                return mask;
            }
            foreach (var node in tree.nodes)
            {
                if (node.kind == N.WeightedSelector)
                {
                    foreach (var id in node.children)
                        if (!Nonnegative(nodes[id].weight)) Report(nodes[id], "weight", "权重必须为有限非负数");
                    if (node.children.All(id => nodes[id].weight <= 0)) Report(node, "children", "至少一个子节点的权重必须大于零");
                }
                if (node.kind == N.ProbabilitySelector)
                {
                    foreach (var id in node.children)
                        if (!Unit(nodes[id].chance)) Report(nodes[id], "chance", "分支概率应在 0～1 之间");
                    if (node.children.Sum(id => (double)nodes[id].chance) > 1.000001) Report(node, "children", "分支概率之和不能超过 100%");
                }
                if (node.kind != N.SimpleParallel && node.kind != N.Parallel) continue;
                int occupied = 0;
                foreach (string id in node.children)
                {
                    int mask = Owners(nodes[id]);
                    if (occupied != 0 && mask != 0) { Report(node, "children", "并行分支不能同时控制动作或移动，请合并到同一分支"); break; }
                    occupied |= mask;
                }
            }
        }
    }
}
