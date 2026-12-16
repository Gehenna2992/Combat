using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public static class CombatConfigurationValidation
    {
        // Compose only explicitly mounted module actions; do not recursively import their assemblies.
        public static List<CombatAction> CollectActions(CombatActionSet set, List<string> errors)
        {
            if(!set)return new List<CombatAction>();
            var result = set.actions==null?new List<CombatAction>():new List<CombatAction>(set.actions);
            var byId = new Dictionary<string, CombatAction>(StringComparer.Ordinal);
            foreach (var action in result)
                if (action != null && !string.IsNullOrWhiteSpace(action.id) && !byId.ContainsKey(action.id)) byId.Add(action.id, action);
            foreach (var module in set.modules??new List<CombatModule>())
            {
                if (!module) continue;
                var source = module.actionSet ? module.actionSet : set;
                if(source.schemaVersion!=1)errors.Add(module.displayName+"：来源动作集版本不受支持");
                if (source.actions == null || module.actionIds == null) { errors.Add(module.displayName + "：缺少动作列表"); continue; }
                var chosen = module.actionIds.Count == 0 ? source.actions : source.actions.Where(action => action != null && module.actionIds.Contains(action.id));
                foreach (var action in chosen)
                {
                    if (action == null) { errors.Add(module.displayName + "：存在空动作"); continue; }
                    if (string.IsNullOrWhiteSpace(action.id)) { errors.Add(module.displayName + "：动作标识缺失"); continue; }
                    if (byId.TryGetValue(action.id, out var previous))
                    { if (!ReferenceEquals(previous, action)) errors.Add(module.displayName + "：导入动作标识冲突：" + action.id); }
                    else { byId.Add(action.id, action); result.Add(action); }
                }
            }
            return result;
        }

        public static void ValidateConditions(List<CombatCondition> conditions, List<string> errors, string name, bool allowInputPress = false)
        {
            if (conditions == null) { errors.Add(name + "条件列表不能为空"); return; }
            foreach (var condition in conditions)
                ValidateCondition(condition, errors, name, allowInputPress);
        }

        internal static void ValidateCondition(CombatCondition condition, List<string> errors, string name, bool allowInputPress = false)
        {
            if (condition == null || !Enum.IsDefined(typeof(CombatConditionKind), condition.kind) ||
                !Enum.IsDefined(typeof(CombatConditionSubject), condition.subject) ||
                condition.kind == CombatConditionKind.Attribute &&
                    (!Enum.IsDefined(typeof(CombatAttributeComparison), condition.comparison) || !CombatValidation.Finite(condition.value)))
            { errors.Add(name + "条件类型或数值无效"); return; }
            if (condition.kind == CombatConditionKind.Probability && !CombatConditions.ValidProbability(condition.value))
            { errors.Add(name + "成功概率必须在 0～1 之间"); return; }
            if (condition.kind == CombatConditionKind.EffectStacks && !CombatConditions.ValidStackComparison(condition))
            { errors.Add(name + "Buff 层数需要有效的比较方式与非负整数，范围上限须大于或等于下限"); return; }
            if (condition.kind == CombatConditionKind.InputPress)
            {
                if (!allowInputPress) errors.Add(name + "按键输入只能作为 Buff 区间窗口的施加条件");
                else if (condition.subject != CombatConditionSubject.Self || !condition.expected ||
                    string.IsNullOrWhiteSpace(condition.key)) errors.Add(name + "按键输入需要指定有效的按键");
                return;
            }
            if ((condition.kind == CombatConditionKind.Attribute || condition.kind == CombatConditionKind.Tag ||
                condition.kind == CombatConditionKind.Registered || CombatConditions.IsBuffCondition(condition)) &&
                string.IsNullOrWhiteSpace(condition.key)) errors.Add(name + "条件标识不能为空");
        }

        public static void ValidateTransitionExtras(ActionTransition edge, CombatActionSet set, List<string> errors, string name,CombatAction sourceAction=null)
        {
            if (edge == null) return;
            CombatPreInput.Validate(edge.preInput, errors, name + edge.displayName + "：");
            var definitions=CollectActions(set,new List<string>());
            CombatAnimationValidation.ValidateTransition(edge,sourceAction,definitions.Find(a=>a!=null&&a.id==edge.targetId),errors,name+edge.displayName+"：");
            ValidateConditions(edge.conditions, errors, name + edge.displayName + "：");
            if (!string.IsNullOrEmpty(edge.targetModuleId) && !set.modules.Exists(module => module && module.id == edge.targetModuleId))
                errors.Add(name + edge.displayName + "：目标模组未装配");
            if(!string.IsNullOrEmpty(edge.targetModuleId))
            {
                var module=set.modules.Find(item=>item&&item.id==edge.targetModuleId);
                if(module)
                {
                    var source=module.actionSet?module.actionSet:set;
                    if(source.actions==null||module.actionIds==null||!source.actions.Exists(item=>item!=null&&item.id==edge.targetId&&
                        (module.actionIds.Count==0||module.actionIds.Contains(item.id))))errors.Add(name+edge.displayName+"：派生目标不属于目标模组");
                }
            }
            if (edge.sequence == null) return;
            bool automatic = edge.sequence.Exists(token => token != null && token.gesture == InputGesture.Automatic);
            if (automatic && edge.sequence.Count != 1) errors.Add(name + CombatText.AutomaticTransitionName + "必须是输入序列中的唯一一项");
            foreach (var token in edge.sequence)
            {
                if (token == null) continue;
                if (!Enum.IsDefined(typeof(CombatInputDirection), token.direction) || token.modifiers == null ||
                    token.modifiers.Exists(string.IsNullOrWhiteSpace) || token.modifiers != null && token.modifiers.Distinct().Count() != token.modifiers.Count)
                    errors.Add(name + "方向或组合键配置无效");
                if (automatic && (token.direction != CombatInputDirection.Any || token.modifiers != null && token.modifiers.Count > 0))
                    errors.Add(name + CombatText.AutomaticTransitionName + "不使用方向或组合键");
            }
        }

        public static void ValidateAssembly(CombatActionSet set, List<CombatAction> definitions, List<string> errors)
        {
            if (set.inputProfile) errors.AddRange(set.inputProfile.Validate());
            var ids = new HashSet<string>();
            foreach (var module in set.modules)
            {
                if (!module) { errors.Add("装配列表存在空模组"); continue; }
                string name = module.displayName + "：";
                if (string.IsNullOrWhiteSpace(module.id) || !ids.Add(module.id)) errors.Add(name + "模组标识缺失或重复");
                var source = module.actionSet ? module.actionSet : set;
                if (source.actions == null || module.actionIds == null || module.entryTransitions == null) { errors.Add(name + "模组列表不能为空"); continue; }
                var members = new HashSet<string>(source.actions.Where(action => action != null && (module.actionIds.Count == 0 || module.actionIds.Contains(action.id))).Select(action => action.id));
                if (members.Count == 0) errors.Add(name + "模组没有动作");
                if (module.actionIds.Count != module.actionIds.Distinct().Count() || module.actionIds.Exists(id => !members.Contains(id ?? ""))) errors.Add(name + "成员动作缺失或重复");
                if (!members.Contains(module.entryActionId ?? "")) errors.Add(name + "模组入口不是成员动作");
                if (!string.IsNullOrEmpty(module.exitActionId) && !members.Contains(module.exitActionId)) errors.Add(name + "退出动作不是成员动作");
                ValidateConditions(module.entryConditions, errors, name + "入口："); ValidateConditions(module.exitConditions, errors, name + "退出：");
                var edgeIds = new HashSet<string>();
                foreach (var edge in module.entryTransitions)
                {
                    if (edge == null) { errors.Add(name + "存在空入口绑定"); continue; }
                    var target = definitions.Find(action => action != null && action.id == edge.targetId);
                    if (string.IsNullOrWhiteSpace(edge.id) || !edgeIds.Add(edge.id) || target == null ||
                        string.IsNullOrEmpty(edge.targetModuleId) && !members.Contains(edge.targetId ?? "")) errors.Add(name + "入口绑定目标或标识无效");
                    if (edge.sequence == null || edge.sequence.Count == 0 || edge.sequence.Exists(token => token == null || string.IsNullOrWhiteSpace(token.key) ||
                        !Enum.IsDefined(typeof(InputGesture), token.gesture))) errors.Add(name + "入口绑定输入无效");
                    if (!CombatValidation.Finite(edge.bufferSeconds) || edge.bufferSeconds < 0 || !CombatValidation.Finite(edge.sequenceGap) || edge.sequenceGap <= 0 ||
                        !CombatValidation.Finite(edge.minimumHold) || edge.minimumHold < 0 || !CombatValidation.Finite(edge.blendSeconds) || edge.blendSeconds < 0 ||
                        !CombatValidation.Finite(edge.targetStart) || edge.targetStart < 0 || target != null && edge.targetStart >= target.duration) errors.Add(name + "入口绑定输入或混合参数无效");
                    ValidateTransitionExtras(edge, set, errors, name);
                }
            }
            if (set.modules.Count > 0 && !ids.Contains(set.initialModuleId ?? "")) errors.Add("装配了模组时必须指定有效的初始模组");
            if (set.modules.Count == 0 && !string.IsNullOrEmpty(set.initialModuleId)) errors.Add("初始模组未装配");
        }
    }
}
