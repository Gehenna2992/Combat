using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/战斗配置/战斗模组", fileName = "新战斗模组")]
    public sealed class CombatModule : ScriptableObject
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新战斗模组";
        public string aliases = "combat module";
        public CombatActionSet actionSet;
        public List<string> actionIds = new List<string>();
        public string entryActionId;
        public string exitActionId;
        public List<ActionTransition> entryTransitions = new List<ActionTransition>();
        public List<CombatCondition> entryConditions = new List<CombatCondition>();
        public List<CombatCondition> exitConditions = new List<CombatCondition>();

        public CombatModuleSnapshot Compile(CombatActionSet baseSet) => new CombatModuleSnapshot(this, baseSet);
    }

    public sealed class CombatModuleSnapshot
    {
        public readonly string id;
        public readonly string displayName;
        public readonly string aliases;
        public readonly CombatActionSet actionSet;
        public readonly List<string> actionIds;
        public readonly string entryActionId;
        public readonly string exitActionId;
        public readonly List<ActionTransition> entryTransitions;
        public readonly List<CombatCondition> entryConditions;
        public readonly List<CombatCondition> exitConditions;

        public CombatModuleSnapshot(CombatModule source, CombatActionSet baseSet)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            id = source.id; displayName = source.displayName; aliases = source.aliases;
            actionSet = source.actionSet ? source.actionSet : baseSet;
            actionIds = new List<string>(source.actionIds);
            entryActionId = source.entryActionId; exitActionId = source.exitActionId;
            entryTransitions = source.entryTransitions.ConvertAll(item => item.Copy());
            entryConditions = source.entryConditions.ConvertAll(item => item.Copy());
            exitConditions = source.exitConditions.ConvertAll(item => item.Copy());
        }
    }
}
