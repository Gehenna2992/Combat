using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public static class CombatComboValidation
    {
        public static List<CombatComboGroup> CollectGroups(CombatActionSet set, IReadOnlyList<CombatAction> definitions, List<string> errors)
        {
            var result = new List<CombatComboGroup>();
            if (!set) return result;
            var byId = new Dictionary<string, CombatComboGroup>(StringComparer.Ordinal);
            var selectedActionIds = new HashSet<string>(definitions.Where(action => action != null).Select(action => action.id), StringComparer.Ordinal);
            void Add(CombatComboGroup group, string source)
            {
                if (group == null) { errors.Add(source + "：连招组配置为空"); return; }
                if (string.IsNullOrWhiteSpace(group.id)) { errors.Add(source + "：连招组稳定标识不能为空"); return; }
                if (byId.TryGetValue(group.id, out var previous))
                {
                    if (!ReferenceEquals(previous, group)) errors.Add(source + "：连招组标识重复或导入冲突：" + group.id);
                    return;
                }
                byId.Add(group.id, group); result.Add(group);
            }
            void AddSourceGroups(CombatActionSet source, string name, HashSet<string> selectedGroups = null)
            {
                if (source.comboGroups == null) { errors.Add(name + "：连招组列表不能为空"); return; }
                var localIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var group in source.comboGroups)
                {
                    if (selectedGroups != null && (group == null || !selectedGroups.Contains(group.id))) continue;
                    if (group != null && !string.IsNullOrWhiteSpace(group.id) && !localIds.Add(group.id))
                    { errors.Add(name + "：连招组标识重复：" + group.id); continue; }
                    Add(group, name);
                }
            }
            if (set.comboGroups != null) AddSourceGroups(set, set.displayName);
            else errors.Add(set.displayName + "：连招组列表不能为空");
            // A source may be mounted by several modules with different action filters.
            // Only import the groups used by those selected source actions.
            var sourceGroups = new Dictionary<CombatActionSet, HashSet<string>>();
            foreach (var module in set.modules ?? new List<CombatModule>())
            {
                if (!module || !module.actionSet || module.actionSet == set) continue;
                if (!sourceGroups.TryGetValue(module.actionSet, out var selectedGroups))
                    sourceGroups.Add(module.actionSet, selectedGroups = new HashSet<string>(StringComparer.Ordinal));
                foreach (var action in module.actionSet.actions ?? new List<CombatAction>())
                    if (action != null && selectedActionIds.Contains(action.id) &&
                        (module.actionIds == null || module.actionIds.Count == 0 || module.actionIds.Contains(action.id)) &&
                        !string.IsNullOrEmpty(action.comboGroupId)) selectedGroups.Add(action.comboGroupId);
            }
            foreach (var source in sourceGroups) AddSourceGroups(source.Key, source.Key.displayName, source.Value);
            return result;
        }

        public static void Validate(CombatActionSet set, List<CombatAction> definitions, List<string> errors)
        {
            var groups = CollectGroups(set, definitions, errors);
            var ids = new HashSet<string>(groups.Select(group => group.id), StringComparer.Ordinal);
            foreach (var group in groups)
            {
                string name = "连招组“" + group.displayName + "”：";
                if (!CombatValidation.Finite(group.memorySeconds) || group.memorySeconds <= 0)
                    errors.Add(name + "记忆时限必须为有限正数");
                if (!CombatValidation.Finite(group.bufferSeconds) || group.bufferSeconds < 0 ||
                    !CombatValidation.Finite(group.blendSeconds) || group.blendSeconds < 0)
                    errors.Add(name + "恢复缓存和姿态混合秒数必须为有限非负数");
                var token = group.resumeInput;
                if (token?.gesture == InputGesture.Automatic)
                    errors.Add(name + "恢复输入不能使用" + CombatText.AutomaticTransitionName + "，请选择按键输入");
                else if (token == null || string.IsNullOrWhiteSpace(token.key) || !Enum.IsDefined(typeof(InputGesture), token.gesture) ||
                    !Enum.IsDefined(typeof(CombatInputDirection), token.direction) ||
                    token.modifiers == null || token.modifiers.Any(string.IsNullOrWhiteSpace) || token.modifiers.Distinct().Count() != token.modifiers.Count)
                    errors.Add(name + "恢复输入无效。请为连招恢复配置有效的按键输入");
                var actions = definitions.Where(action => action != null && action.comboGroupId == group.id).OrderBy(action => action.comboStage).ToList();
                if (!Enum.IsDefined(typeof(CombatComboMemoryPolicy), group.defaultMemoryPolicy) || group.defaultMemoryPolicy == CombatComboMemoryPolicy.Inherit)
                    errors.Add(name + "组默认记忆处理必须为保留记忆或清空记忆");
                ValidateSharedTransitions(group, actions, definitions, set, errors, name);
                if (actions.Count < 2) errors.Add(name + "至少需要两个连招段数动作");
                if (actions.Select(action => action.comboStage).Distinct().Count() != actions.Count)
                    errors.Add(name + "同一段数不能对应多个动作");
                for (int i = 0; i < actions.Count; i++)
                    if (actions[i].comboStage != i + 1) { errors.Add(name + "段数需要从第一段连续排列；请检查遗漏或未装配的动作"); break; }
            }
            foreach (var action in definitions)
            {
                if (action == null) continue;
                string name = action.displayName + "：";
                if (!Enum.IsDefined(typeof(CombatComboMemoryPolicy), action.comboMemoryPolicy)) errors.Add(name + "连招记忆处理方式无效");
                if (!Enum.IsDefined(typeof(CombatComboResumePolicy), action.comboResumePolicy)) errors.Add(name + "连招恢复覆盖方式无效");
                if (action.disabledSharedTransitionIds == null || action.disabledSharedTransitionIds.Any(string.IsNullOrWhiteSpace) ||
                    action.disabledSharedTransitionIds.Distinct(StringComparer.Ordinal).Count() != action.disabledSharedTransitionIds.Count)
                    errors.Add(name + "停用公共取消规则的标识列表为空、缺失或重复");
                if (!string.IsNullOrEmpty(action.comboGroupId))
                {
                    if (!ids.Contains(action.comboGroupId)) errors.Add(name + "所属连招组不存在或未装配");
                    if (action.comboStage < 1) errors.Add(name + "连招段数应从第一段开始");
                    if (!Enum.IsDefined(typeof(CombatComboRecordMode), action.comboRecordMode)) errors.Add(name + "连招进度记录时点无效");
                    if (action.comboRecordMode == CombatComboRecordMode.TimelinePoint && (!CombatValidation.Finite(action.comboRecordTime) ||
                        action.comboRecordTime < 0 || action.comboRecordTime > action.duration)) errors.Add(name + "连招记录时间点超出动作范围");
                }
                if (action.comboResumePolicy == CombatComboResumePolicy.Window &&
                    (!CombatValidation.Finite(action.comboResumeStart) || !CombatValidation.Finite(action.comboResumeEnd) ||
                    action.comboResumeStart < 0 || action.comboResumeEnd <= action.comboResumeStart || action.comboResumeEnd > action.duration))
                    errors.Add(name + "连招恢复窗口需要位于动作范围内，且结束晚于开始");
            }
        }

        static void ValidateSharedTransitions(CombatComboGroup group, List<CombatAction> members,
            List<CombatAction> definitions, CombatActionSet set, List<string> errors, string prefix)
        {
            if (group.sharedTransitions == null) { errors.Add(prefix + "公共取消规则列表不能为空"); return; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in group.sharedTransitions)
            {
                if (edge == null) { errors.Add(prefix + "存在空公共取消规则"); continue; }
                string name = prefix + "公共取消“" + edge.displayName + "”：";
                if (string.IsNullOrWhiteSpace(edge.id) || !ids.Add(edge.id)) errors.Add(name + "规则标识缺失或重复");
                if (edge.IsAutomatic)
                {
                    if (!CombatValidation.Finite(edge.start) || edge.start < 0 || edge.start > 1)
                        errors.Add(name + "自动跳转时间点应为零到一的动作进度");
                }
                else if (!CombatValidation.Finite(edge.start) || !CombatValidation.Finite(edge.end) || edge.start < 0 || edge.end > 1 || edge.end <= edge.start)
                    errors.Add(name + "窗口应为零到一的动作进度，且结束晚于开始");
                var target = definitions.Find(action => action != null && action.id == edge.targetId);
                if (target == null) errors.Add(name + "目标动作不存在或未装配");
                if (!CombatValidation.Finite(edge.sequenceGap) || edge.sequenceGap <= 0 ||
                    !CombatValidation.Finite(edge.minimumHold) || edge.minimumHold < 0 ||
                    !CombatValidation.Finite(edge.blendSeconds) || edge.blendSeconds < 0)
                    errors.Add(name + "搓招间隔、长按或混合参数无效");
                if (edge.syncMode == CombatTransitionSyncMode.None && (!CombatValidation.Finite(edge.targetStart) ||
                    edge.targetStart < 0 || target != null && edge.targetStart >= target.duration)) errors.Add(name + "目标起播时间越界");
                if (edge.sequence == null || edge.sequence.Count == 0 || edge.sequence.Any(token => token == null ||
                    string.IsNullOrWhiteSpace(token.key) || !Enum.IsDefined(typeof(InputGesture), token.gesture)))
                    errors.Add(name + "缺少有效输入条件");
                // Validate even an intentionally disabled rule, so enabling it later cannot expose corrupt configuration.
                CombatConfigurationValidation.ValidateTransitionExtras(edge, set, errors, name, members.FirstOrDefault());
            }
        }
    }
}
