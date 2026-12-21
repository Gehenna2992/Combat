using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatEffectDurationMode { Instant, Duration, Infinite }
    public enum CombatEffectStackPolicy { Stack, Refresh, Replace, Ignore }
    public enum CombatAttributeOperation { Add, Multiply, Override }
    public enum CombatEffectTarget { Self, Target }
    public enum CombatBuffCueMode { PointTimed = 0, ActionStart = 3, ConditionRange = 4 }
    public enum CombatBuffCueResult { Apply, Reduce, Clear }
    public enum CombatHitEffectTrigger { Hit, Miss, Blocked, Parried, Dodged, PerfectDodged, GuardBroken }
    public enum CombatHitEffectFrequency { OncePerAction, OncePerTarget, EveryHit }

    public static class CombatAttributeKeys
    {
        public const string Health = "health";
        public const string Resource = "resource";
        public const string DamageMultiplier = "damageMultiplier";
        public const string DamageTakenMultiplier = "damageTakenMultiplier";
        public const string MaximumPoise = "maximumPoise";
        public const string CurrentPoise = "currentPoise";
        public static bool IsPool(string id) => id == Health || id == Resource || id == CurrentPoise;
        internal static CombatAttributeDefinition MaximumPoiseDefinition() => new CombatAttributeDefinition
        { id = MaximumPoise, displayName = "韧性上限", aliases = "maximum poise toughness", maximum = float.MaxValue };
        internal static CombatAttributeDefinition CurrentPoiseDefinition() => new CombatAttributeDefinition
        { id = CurrentPoise, displayName = "当前韧性", aliases = "current poise toughness 削韧 破韧", maximum = float.MaxValue };
        public static List<CombatAttributeDefinition> Defaults() => new List<CombatAttributeDefinition>
        {
            new CombatAttributeDefinition { id = Health, displayName = "生命值", aliases = "health hp", defaultValue = 100, maximum = float.MaxValue },
            new CombatAttributeDefinition { id = Resource, displayName = "战斗资源", aliases = "resource stamina energy", defaultValue = 100, maximum = float.MaxValue },
            new CombatAttributeDefinition { id = DamageMultiplier, displayName = "攻击力（造成伤害倍率）", aliases = "damage multiplier attack bonus", defaultValue = 1, maximum = 100 },
            new CombatAttributeDefinition { id = DamageTakenMultiplier, displayName = "承受伤害倍率", aliases = "damage taken vulnerability", defaultValue = 1, maximum = 100 },
            MaximumPoiseDefinition()
        };
    }

    public static class CombatTags
    {
        public const string Invulnerable = "state.invulnerable";
        public const string SuperArmor = "state.superArmor";
    }

    public interface ICombatEffectTarget : ICombatConditionSource
    {
        CombatEffectSystem Effects { get; }
    }

    [Serializable]
    public sealed class CombatAttributeDefinition
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新属性";
        public string aliases = "attribute";
        public float defaultValue;
        public float minimum;
        public float maximum = 100;
        public CombatAttributeDefinition Copy() => (CombatAttributeDefinition)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatAttributeModifier
    {
        public string attributeId = CombatAttributeKeys.DamageTakenMultiplier;
        public CombatAttributeOperation operation = CombatAttributeOperation.Multiply;
        public float magnitude = 1;
        public CombatAttributeModifier Copy() => (CombatAttributeModifier)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatAttributeChange
    {
        public CombatEffectTarget target;
        public string attributeId = "";
        public CombatAttributeOperation operation;
        public float magnitude;
        public CombatAttributeChange Copy() => (CombatAttributeChange)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatStateRule
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新状态规则";
        public string aliases = "state rule threshold";
        public bool enabled = true;
        public bool fireOnInitialMatch;
        public float cooldown;
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public List<CombatEffectApplication> applications = new List<CombatEffectApplication>();
        public List<CombatAttributeChange> attributeChanges = new List<CombatAttributeChange>();
        public List<CombatActionOpportunity> opportunities = new List<CombatActionOpportunity>();
        public CombatStateRule Copy()
        {
            var result = (CombatStateRule)MemberwiseClone();
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            result.applications = applications?.ConvertAll(item => item?.Copy());
            result.attributeChanges = attributeChanges?.ConvertAll(item => item?.Copy());
            result.opportunities = opportunities?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [Serializable]
    public sealed class CombatEffectDefinition
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新状态效果";
        public string aliases = "buff effect";
        public CombatEffectDurationMode durationMode = CombatEffectDurationMode.Duration;
        public float duration = 1;
        public int maxStacks = 1;
        public bool clearOnConfirmedHit;
        public CombatEffectStackPolicy stackPolicy = CombatEffectStackPolicy.Refresh;
        public List<CombatAttributeModifier> modifiers = new List<CombatAttributeModifier>();
        public List<CombatAttributeModifier> periodicModifiers = new List<CombatAttributeModifier>();
        public float period = 1;
        public List<string> grantedTags = new List<string>();
        public List<CombatCondition> removalConditions = new List<CombatCondition>();
        public CombatFormChange formChange = new CombatFormChange();
        public CombatEffectDefinition Copy()
        {
            var result = (CombatEffectDefinition)MemberwiseClone();
            result.modifiers = modifiers?.ConvertAll(item => item?.Copy());
            result.periodicModifiers = periodicModifiers?.ConvertAll(item => item?.Copy());
            result.grantedTags = grantedTags == null ? null : new List<string>(grantedTags);
            result.removalConditions = removalConditions?.ConvertAll(item => item?.Copy());
            result.formChange = formChange?.Copy();
            return result;
        }
    }

    [Serializable]
    public sealed class CombatEffectApplication
    {
        public string effectId;
        public CombatEffectTarget target;
        public CombatBuffCueResult buffOperation = CombatBuffCueResult.Apply;
        [Min(1)] public int stackCount = 1;
        public float durationOverride;
        internal bool RemoveFrom(CombatEffectSystem recipient) => buffOperation switch
        {
            CombatBuffCueResult.Reduce => recipient.ReduceEffectStacks(effectId, Math.Max(1, stackCount)) > 0,
            CombatBuffCueResult.Clear => recipient.RemoveEffects(effectId) > 0,
            _ => false
        };

        public CombatEffectApplication Copy()
        {
            var result = (CombatEffectApplication)MemberwiseClone();
            result.stackCount = Math.Max(1, stackCount);
            return result;
        }
    }

    [Serializable]
    public sealed class CombatAbilityCost
    {
        public string attributeId = CombatAttributeKeys.Resource;
        public float amount;
        public CombatAbilityCost Copy() => (CombatAbilityCost)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatAbilityDamageRule
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "条件伤害强化";
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public float multiplier = 1;
        public string requiredAbilityId = "";
        public CombatAbilityDamageRule Copy()
        {
            var result = (CombatAbilityDamageRule)MemberwiseClone();
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [Serializable]
    public sealed class CombatActionSkill
    {
        public bool enabled;
        public string abilityId = "";
        public float cooldown;
        public List<CombatAbilityCost> costs = new List<CombatAbilityCost>();
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public CombatActionSkill Copy()
        {
            var result = (CombatActionSkill)MemberwiseClone();
            result.costs = costs?.ConvertAll(item => item?.Copy());
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [Serializable]
    public sealed class CombatHitEffectRule
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "命中效果规则";
        public CombatHitEffectTrigger trigger;
        public CombatHitEffectFrequency frequency = CombatHitEffectFrequency.OncePerAction;
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public List<CombatEffectApplication> applications = new List<CombatEffectApplication>();
        public string requiredAbilityId = "";
        public List<CombatAttributeChange> attributeChanges = new List<CombatAttributeChange>();
        public List<CombatActionOpportunity> opportunities = new List<CombatActionOpportunity>();
        public CombatHitEffectRule Copy()
        {
            var result = (CombatHitEffectRule)MemberwiseClone();
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            result.applications = applications?.ConvertAll(item => item?.Copy());
            result.attributeChanges = attributeChanges?.ConvertAll(item => item?.Copy());
            result.opportunities = opportunities?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [Serializable]
    public sealed class CombatAbilityDefinition
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新技能";
        public string aliases = "ability skill";
        public string actionId;
        public CombatAbilityDefinition Copy() => (CombatAbilityDefinition)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatBuffCue
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "状态效果";
        public string effectId;
        public CombatEffectTarget target;
        public CombatBuffCueResult triggerResult;
        [Min(1)] public int stackCount = 1;
        public CombatBuffCueMode mode;
        public float start = .2f;
        public float end = .5f;
        public float duration;
        // Older assets stored the clear result as a separate flag.
        [HideInInspector] public bool clearOnTrigger;
        public string requiredAbilityId = "";
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public CombatBuffCueResult TriggerResult => triggerResult == CombatBuffCueResult.Apply && clearOnTrigger
            ? CombatBuffCueResult.Clear : triggerResult;
        public string InputPressKey => conditions?.Find(item => item?.kind == CombatConditionKind.InputPress)?.key;
        public CombatBuffCue Copy()
        {
            var result = (CombatBuffCue)MemberwiseClone();
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

}
