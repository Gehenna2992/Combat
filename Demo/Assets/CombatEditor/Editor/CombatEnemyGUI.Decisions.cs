using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using K = CombatEditor.CombatEnemyConditionKind;
using N = CombatEditor.CombatBehaviorNodeKind;

namespace CombatEditor.Authoring
{
    internal static partial class CombatEnemyGUI
    {
        static readonly string[] AttachmentNames =
        {
            "始终成立","距离","朝向角度","生命比例","动作资源","动作可用","持有标签","黑板判断","最近命中结果",
            "属性判断","Buff 持有层数","当前动作","目标有效","战斗时长","间隔 Interval","概率 Probability","单次 Once",
            "时限 Time Limit","循环 Loop","循环直到 Repeat Until","强制成功","强制失败","反转结果",
            "更新目标","更新距离","更新角度","更新属性","更新阶段","写入黑板","保持朝向"
        };

        internal static string AttachmentName(K kind) => (uint)kind < AttachmentNames.Length ? AttachmentNames[(int)kind] : "未知修饰节点";
        internal static string AttachmentSummary(CombatEnemyCondition c, CombatActionSet set)
        {
            if (c == null) return "缺少修饰节点";
            string op = new[]{" = "," ≠ "," > "," ≥ "," < "," ≤ "}.ElementAtOrDefault((int)c.comparison);
            string name = AttachmentName(c.kind);
            string Detail() => c.kind switch
            {
                K.Interval => "Interval  " + c.seconds + "s" + (c.deviation > 0 ? " ±" + c.deviation : "") + " " + c.group,
                K.Probability => "概率  " + c.probability.ToString("0.#%"),
                K.Loop => c.count == 0 ? "无限循环" : "循环 ×" + c.count,
                K.Once => "单次执行",
                K.TimeLimit => "时限 " + c.seconds + "s",
                K.Distance => name + op + c.value + "m",
                K.Angle => name + op + c.value + "°",
                K.HealthRatio => name + op + c.value.ToString("0.#%"),
                K.Resource or K.CombatTime => name + op + c.value,
                K.Blackboard => c.key + op + c.value,
                K.Tag => name + " " + c.key,
                K.HasBuff => (set?.abilityLibrary?.FindEffect(c.key)?.displayName ?? "Buff") + op + c.value + " 层",
                K.Attribute => (set?.abilityLibrary?.FindAttribute(c.attributeId)?.displayName ?? "属性") + op + c.value,
                K.RepeatUntil => "循环直到 · " + AttachmentName(c.untilKind),
                K.CurrentAction or K.ActionAvailable => name + " " + (set?.actions?.Find(a => a?.id == c.actionId)?.displayName ?? "未指定"),
                _ => c.IsService && c.kind != K.MaintainFacing ? name + " · " + c.seconds + "s" : name
            };
            return (c.disabled ? "已禁用  " : c.IsService ? "↻  " : "◆  ") + (c.IsPredicate && !c.expected ? "非 " : "") + Detail();
        }

        static string CompositeHint(N kind) => kind switch
        {
            N.Selector => "优先执行靠前的可用分支。需要抢占时，在高优先级分支添加带观察中断的条件。",
            N.Sequence => "依次执行，任一子节点失败即停止。",
            N.RandomSequence => "激活时打乱顺序，运行期间保持顺序。",
            N.RandomSelector => "从满足条件的分支中等概率选择。",
            N.WeightedSelector => "在可用分支中按权重抽取，点击连线或子节点修改权重。",
            N.ProbabilitySelector => "绝对概率。分支不可用或总和不足 100% 时可能本轮落空。",
            N.RoundRobin => "从上次成功分支的下一个开始，跳过不可用分支。",
            N.SimpleParallel => "第一项为主任务，第二项为后台分支。结果由主任务决定。",
            N.Parallel => "同时推进各分支。成功与失败同时达标时失败优先，全部结束仍未达标则失败。",
            _ => "该节点不支持子节点，请断开遗留连接。"
        };

        static void DrawExtra(SerializedProperty node, CombatBehaviorTree tree, CombatActionSet actions, N kind,
            Action<string, string> field, Action<string> onField)
        {
            SerializedProperty P(string key) => node.FindPropertyRelative(key);
            field("disabled", "禁用此节点");
            string id = P("id").stringValue;
            var parent = tree.nodes.Find(n => n?.children?.Contains(id) == true);
            if (parent?.kind == N.WeightedSelector) field("weight", "分支权重");
            if (parent?.kind == N.ProbabilitySelector) field("chance", "分支概率（0～1）");
            switch (kind)
            {
                case N.WeightedSelector:
                    field("avoidRecent", "避免重复最近 N 次");
                    goto case N.RandomSelector;
                case N.RoundRobin:
                case N.RandomSelector: field("retryOther", "失败后尝试其他分支"); break;
                case N.SimpleParallel: field("waitForBackground", "主任务结束后等后台"); break;
                case N.Parallel:
                    string[] policies = { "全部", "任意一个", "指定数量" };
                    Enum(P("successPolicy"), "成功条件", policies);
                    if (P("successPolicy").intValue == 2) field("successCount", "成功数量");
                    Enum(P("failurePolicy"), "失败条件", policies);
                    if (P("failurePolicy").intValue == 2) field("failureCount", "失败数量");
                    break;
                case N.RandomWait: field("waitSeconds", "最短等待（秒）"); field("maximumWait", "最长等待（秒）"); break;
                case N.SelectTarget: Enum(P("followTarget"), "目标选择", FollowTargets); break;
                case N.ModifyBlackboard:
                    DrawBlackboardReference(P("blackboardKey"), "黑板变量", tree); onField?.Invoke("blackboardKey");
                    Enum(P("operation"), "运算", new[]{"加","减","乘","除"}); field("blackboardValue", "运算数"); break;
                case N.RemoveBuff: CombatAbilityGUI.DrawEffectReference(P("effectId"), actions?.abilityLibrary); onField?.Invoke("effectId"); break;
                case N.RunSubtree:
                    field("subtree", "行为树资产");
                    EditorGUILayout.HelpBox("子树共享调用方的黑板。请在调用方声明同名同类型变量。", MessageType.Info); break;
                case N.MoveAway:
                case N.MaintainDistance:
                    field("stopDistance", kind == N.MoveAway ? "离开至（米）" : "最小距离（米）");
                    if (kind == N.MaintainDistance) field("maxDistance", "最大距离（米）");
                    field("followTimeout", "移动超时（0 不限）");
                    field("fallbackSpeed", "备用速度（米/秒）"); break;
                case N.Strafe:
                    field("strafeLeft", "向左横移（关闭向右）"); field("waitSeconds", "持续时间（秒）");
                    field("fallbackSpeed", "备用速度（米/秒）"); break;
            }
        }

        static void DrawAttachments(SerializedProperty node, CombatActionSet actions, CombatBehaviorTree tree,
            CombatBehaviorTreeView graph, Action<string> onField)
        {
            var list = node.FindPropertyRelative("conditions");
            var owner = tree.nodes.Find(n => n != null && n.id == node.FindPropertyRelative("id").stringValue);
            if (owner == null) return;
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("修饰节点与服务", EditorStyles.boldLabel);
            onField?.Invoke("conditions");
            int current = graph?.AttachmentIndex(owner.id) ?? -1;
            for (int i = 0; i < list.arraySize; i++)
            {
                var item = list.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        string title = AttachmentName((K)item.FindPropertyRelative("kind").intValue);
                        if (GUILayout.Button((current == i ? "▼ " : "▶ ") + title, EditorStyles.miniButton))
                            graph?.InspectAttachment(owner.id, current == i ? -1 : i);
                        using (new EditorGUI.DisabledScope(i == 0))
                            if (GUILayout.Button("↑", GUILayout.Width(22))) { list.MoveArrayElement(i, i-1); graph?.InspectAttachment(owner.id,i-1); break; }
                        using (new EditorGUI.DisabledScope(i == list.arraySize - 1))
                            if (GUILayout.Button("↓", GUILayout.Width(22))) { list.MoveArrayElement(i, i+1); graph?.InspectAttachment(owner.id,i+1); break; }
                        if (GUILayout.Button("×", GUILayout.Width(22))) { list.DeleteArrayElementAtIndex(i); graph?.InspectAttachment(owner.id,-1); break; }
                    }
                    onField?.Invoke("conditions." + i);
                    if (current == i || graph == null) DrawAttachment(item, actions, tree, name => onField?.Invoke("conditions." + i + "." + name));
                }
            }
            if (GUILayout.Button("添加修饰节点或服务 ▾")) graph?.ShowAttachments(owner);
        }

        static void DrawAttachment(SerializedProperty item, CombatActionSet actions, CombatBehaviorTree tree, Action<string> highlight)
        {
            SerializedProperty P(string name) => item.FindPropertyRelative(name);
            void FieldValue(string name, string label) { Field(item, name, label); highlight(name); }
            void Key() { DrawBlackboardReference(P("key"), "黑板变量", tree); highlight("key"); }
            void Subject() { Enum(P("subject"), "判断对象", new[]{"敌人自身","当前目标"}); highlight("subject"); }
            void Attribute() { CombatAbilityGUI.DrawAttributeReference(P("attributeId"), actions?.abilityLibrary); highlight("attributeId"); }
            FieldValue("disabled","禁用");
            var kind = (K)P("kind").intValue;
            if (kind == K.MaintainFacing) return;
            if (kind >= K.UpdateTarget)
            {
                FieldValue("seconds","执行间隔（秒）"); FieldValue("deviation","随机偏差（秒）");
                FieldValue("immediate","激活时立即执行"); FieldValue("restartTimer","再次激活重置计时");
                if (kind == K.UpdateTarget) Enum(P("target"), "目标选择", FollowTargets);
                else Key();
                if (kind == K.UpdateAttribute) { Subject(); Attribute(); }
                if (kind == K.UpdatePhase) FieldValue("value", "二阶段生命比例 ≤");
                if (kind == K.UpdateBlackboard) FieldValue("value", "写入数值");
                return;
            }
            switch (kind)
            {
                case K.Interval:
                    FieldValue("seconds", "间隔时间（秒）"); FieldValue("deviation", "随机偏差（秒）");
                    Enum(P("cooldownStart"), "开始计时", new[]{"成功启动时","执行成功后","执行结束后"});
                    FieldValue("initialCooldown","首次进入时冷却"); FieldValue("group","共享组（留空独立）"); return;
                case K.Probability:
                    FieldValue("probability","成功概率（0～1）");
                    Enum(P("probabilityMode"), "判定方式", new[]{"每轮决策","每次尝试进入","固定间隔"});
                    FieldValue("retrySeconds", P("probabilityMode").intValue == 2 ? "抽取间隔（秒）" : "失败重试间隔（秒）"); return;
                case K.Once:
                    Enum(P("onceReset"),"重置时机",new[]{"进入战斗","黑板阶段变化","父节点重新激活"});
                    if (P("onceReset").intValue == 1) Key();
                    return;
                case K.Loop: FieldValue("count","次数（0 无限）"); return;
                case K.TimeLimit: FieldValue("seconds","时限（秒）"); return;
                case K.RepeatUntil:
                    Enum(P("untilKind"), "结束条件", AttachmentNames.Take((int)K.CombatTime+1).ToArray());
                    highlight("untilKind");
                    kind = (K)P("untilKind").intValue;
                    break;
                case K.ForceFailure: case K.ForceSuccess: case K.Inverter: return;
                default:
                    Enum(P("observer"),"观察中断",new[]{"无","自身","低优先级","两者"});
                    if (P("observer").intValue != 0)
                        Enum(P("abortPolicy"),"动作处理",new[]{"保留当前动作","等待动作结束","按打断窗口尝试"});
                    break;
            }
            if (kind is K.Angle or K.HealthRatio or K.Resource or K.Tag or K.Attribute or K.HasBuff or K.CurrentAction) Subject();
            if (kind == K.ActionAvailable || kind == K.CurrentAction)
            {
                DrawAction(P("actionId"),"检查动作",actions); highlight("actionId");
                if (kind == K.ActionAvailable) { ChineseInspector.Draw(P("targetModuleId"),actions); highlight("targetModuleId"); }
            }
            if (kind == K.Tag) { DrawTag(P("key"),actions); highlight("key"); }
            if (kind == K.Blackboard) Key();
            if (kind == K.HasBuff) { CombatAbilityGUI.DrawEffectReference(P("key"), actions?.abilityLibrary); highlight("key"); }
            if (kind == K.Attribute) Attribute();
            if (kind == K.LastOutcome)
            {
                Enum(P("outcome"),"命中结果",new[]{"普通命中","被格挡","被弹反","闪避","完美闪避","破防"});
                highlight("outcome");
                FieldValue("maxAge","结果有效期（秒）");
            }
            if (kind is K.Distance or K.Angle or K.HealthRatio or K.Resource or K.Blackboard or K.Attribute or K.HasBuff or K.CombatTime)
            {
                Enum(P("comparison"),"比较方式",Comparisons); highlight("comparison");
                FieldValue("value", kind switch { K.Distance => "距离（米）", K.Angle => "角度（度）", K.HealthRatio => "比例（0～1）",
                    K.HasBuff => "持有层数", K.CombatTime => "战斗时间（秒）", _ => "比较数值" });
            }
            FieldValue("expected","期望满足（关闭取反）");
        }
    }
}
