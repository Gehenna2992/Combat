using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public enum CombatEffectDurationMode { Instant, Duration, Infinite }
    public enum CombatEffectStackPolicy { Stack, Refresh, Replace, Ignore }
    public enum CombatAttributeOperation { Add, Multiply, Override }
    public enum CombatEffectTarget { Self, Target }
    public enum CombatBuffCueMode { PointTimed = 0, HeldRange = 1, HitRange = 2, ActionStart = 3 }
    public enum CombatBuffHitFrequency { OncePerTarget, EveryHit }
    public enum CombatHitEffectTrigger { Hit, Miss, Blocked, Parried, Dodged, PerfectDodged, GuardBroken }
    public enum CombatHitEffectFrequency { OncePerAction, OncePerTarget, EveryHit }

    public static class CombatAttributeKeys
    {
        public const string Health = "health";
        public const string Resource = "resource";
        public const string DamageMultiplier = "damageMultiplier";
        public const string DamageTakenMultiplier = "damageTakenMultiplier";
        public static bool IsPool(string id) => id == Health || id == Resource;
        public static List<CombatAttributeDefinition> Defaults() => new List<CombatAttributeDefinition>
        {
            new CombatAttributeDefinition { id = Health, displayName = "生命值", aliases = "health hp", defaultValue = 100, maximum = float.MaxValue },
            new CombatAttributeDefinition { id = Resource, displayName = "战斗资源", aliases = "resource stamina energy", defaultValue = 100, maximum = float.MaxValue },
            new CombatAttributeDefinition { id = DamageMultiplier, displayName = "造成伤害倍率", aliases = "damage multiplier attack bonus", defaultValue = 1, maximum = 100 },
            new CombatAttributeDefinition { id = DamageTakenMultiplier, displayName = "承受伤害倍率", aliases = "damage taken vulnerability", defaultValue = 1, maximum = 100 }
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
        public CombatEffectStackPolicy stackPolicy = CombatEffectStackPolicy.Refresh;
        public List<CombatAttributeModifier> modifiers = new List<CombatAttributeModifier>();
        public List<CombatAttributeModifier> periodicModifiers = new List<CombatAttributeModifier>();
        public float period = 1;
        public List<string> grantedTags = new List<string>();
        public List<CombatCondition> removalConditions = new List<CombatCondition>();
        public CombatEffectDefinition Copy()
        {
            var result = (CombatEffectDefinition)MemberwiseClone();
            result.modifiers = modifiers?.ConvertAll(item => item?.Copy());
            result.periodicModifiers = periodicModifiers?.ConvertAll(item => item?.Copy());
            result.grantedTags = grantedTags == null ? null : new List<string>(grantedTags);
            result.removalConditions = removalConditions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [Serializable]
    public sealed class CombatEffectApplication
    {
        public string effectId;
        public CombatEffectTarget target;
        public float durationOverride;
        public CombatEffectApplication Copy() => (CombatEffectApplication)MemberwiseClone();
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
        // Compatibility scope preserves action-wide deduplication for rules migrated into several windows.
        public string requiredAbilityId = "";
        public string sharedScopeId = "";
        public bool useTriggerRange;
        public float triggerStart;
        public float triggerEnd;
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
        public float cooldown;
        public List<CombatAbilityCost> costs = new List<CombatAbilityCost>();
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public List<CombatEffectApplication> onActivateEffects = new List<CombatEffectApplication>();
        public List<CombatEffectApplication> onHitEffects = new List<CombatEffectApplication>();
        public List<CombatAbilityDamageRule> damageRules = new List<CombatAbilityDamageRule>();
        public CombatAbilityDefinition Copy()
        {
            var result = (CombatAbilityDefinition)MemberwiseClone();
            result.costs = costs?.ConvertAll(item => item?.Copy());
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            result.onActivateEffects = onActivateEffects?.ConvertAll(item => item?.Copy());
            result.onHitEffects = onHitEffects?.ConvertAll(item => item?.Copy());
            result.damageRules = damageRules?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [Serializable]
    public sealed class CombatBuffCue
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "状态效果";
        public string effectId;
        public CombatEffectTarget target;
        public CombatBuffCueMode mode;
        public float start = .2f;
        public float end = .5f;
        public float duration;
        public CombatBuffHitFrequency hitFrequency = CombatBuffHitFrequency.OncePerTarget;
        public string requiredAbilityId = "";
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public CombatBuffCue Copy()
        {
            var result = (CombatBuffCue)MemberwiseClone();
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

}
