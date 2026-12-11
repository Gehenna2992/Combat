using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [Serializable]
    public sealed class CombatTeamMemberDefinition
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新队员";
        public string aliases = "member character";
        public CombatActionSet actionSet;
        public string entryActionId = "";
        public CombatTeamMemberDefinition Copy() => (CombatTeamMemberDefinition)MemberwiseClone();
    }

    [CreateAssetMenu(menuName = "战斗编辑器/敌人与队伍/队伍配置", fileName = "新队伍配置")]
    public sealed class CombatTeamDefinition : ScriptableObject
    {
        public string displayName = "新队伍";
        public string aliases = "team squad party";
        public List<CombatTeamMemberDefinition> members = new List<CombatTeamMemberDefinition>();
        public string initialMemberId = "";
        public float switchCooldown = .2f;
        public bool inheritTarget = true;
        public bool inheritPose = true;

        public CombatTeamMemberDefinition FindMember(string id)
            => members?.Find(member => member != null && member.id == id);

        public List<string> Validate()
        {
            var errors = new List<string>();
            if (!CombatValidation.Finite(switchCooldown) || switchCooldown < 0) errors.Add("换人间隔必须是大于等于零的有限数值。");
            if (members == null || members.Count == 0) { errors.Add("队伍至少需要一名队员。"); return errors; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < members.Count; i++)
            {
                var member = members[i];
                if (member == null) { errors.Add("第 " + (i + 1) + " 个队员配置为空。"); continue; }
                string name = string.IsNullOrWhiteSpace(member.displayName) ? "第 " + (i + 1) + " 个队员" : member.displayName;
                if (string.IsNullOrWhiteSpace(member.id) || !ids.Add(member.id)) errors.Add(name + "的队员标识为空或重复。");
                if (string.IsNullOrWhiteSpace(member.displayName)) errors.Add(name + "需要名称。");
                if (!member.actionSet) errors.Add(name + "没有指定动作集。");
                else if (!string.IsNullOrEmpty(member.entryActionId) &&
                    !CombatConfigurationValidation.CollectActions(member.actionSet, new List<string>())
                        .Exists(action => action != null && action.id == member.entryActionId))
                    errors.Add(name + "的入场动作不在其动作集中。");
            }
            if (!string.IsNullOrEmpty(initialMemberId) && !ids.Contains(initialMemberId)) errors.Add("初始队员不在队伍中。");
            return errors;
        }
    }
}
