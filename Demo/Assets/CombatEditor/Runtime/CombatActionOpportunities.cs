using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace CombatEditor
{
    public enum CombatOpportunityRecipient { Self, Instigator }
    [Serializable]
    public sealed class CombatOpportunityChoice
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "可执行动作";
        public string memberId = "";
        public string actionId = "";
        public string inputKey = "";
        public InputGesture inputGesture = InputGesture.Press;
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public CombatOpportunityChoice Copy()
        {
            var copy = (CombatOpportunityChoice)MemberwiseClone();
            copy.conditions = conditions?.ConvertAll(item => item?.Copy());
            return copy;
        }
    }

    // A short-lived permission to request an action, independent of any particular combat mechanic.
    [Serializable]
    public sealed class CombatActionOpportunity
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新动作机会";
        public string aliases = "opportunity followup";
        public CombatOpportunityRecipient recipient;
        public CombatActionSet recipientActionSet;
        public float duration = 1.5f;
        public int executions = 1;
        public bool eachChoiceOnce = true;
        public bool forceReleaseControl;
        public bool requireLivingTarget;
        public List<CombatOpportunityChoice> choices = new List<CombatOpportunityChoice>();
        public CombatActionOpportunity Copy()
        {
            var copy = (CombatActionOpportunity)MemberwiseClone();
            copy.choices = choices?.ConvertAll(item => item?.Copy());
            return copy;
        }
    }

    public sealed class CombatOpportunitySnapshot
    {
        public long Token { get; }
        public string DefinitionId { get; }
        public string DisplayName { get; }
        public float RemainingSeconds { get; }
        public int RemainingExecutions { get; }
        public IReadOnlyList<CombatOpportunityChoice> Choices { get; }
        internal CombatOpportunitySnapshot(long token, CombatActionOpportunity definition, float remaining, int executions,
            HashSet<string> used)
        {
            Token = token; DefinitionId = definition.id; DisplayName = definition.displayName;
            RemainingSeconds = remaining; RemainingExecutions = executions;
            Choices = new ReadOnlyCollection<CombatOpportunityChoice>(definition.choices
                .FindAll(choice => !definition.eachChoiceOnce || !used.Contains(choice.id)).ConvertAll(choice => choice.Copy()));
        }
    }
}
