using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatAttackStrength { Light, Heavy, Launch }
    public enum CombatArmorMode { Unlimited, HitCount, Poise }
    public enum CombatHitDirection { Any, Front, Back, Left, Right }
    public enum CombatReactionRole { Defender, Attacker }

    [Serializable]
    public sealed class CombatAttackParameters
    {
        public CombatAttackStrength strength;
        public float poiseDamage;
        public float guardDamage;
        public bool forceGuardBreak;
        public bool bypassSuperArmor;
        public bool skipHitReaction;
        public CombatAttackParameters Copy() => (CombatAttackParameters)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatDefenseParameters
    {
        public float angle = 120;
        public float blockedDamageMultiplier;
        public float resourceMultiplier = 1;
        public CombatAttackStrength maximumStrength = CombatAttackStrength.Launch;
        public CombatArmorMode armorMode;
        public int armorHitLimit = 3;
        public float armorPoise = 100;
        public string armorBreakActionId;
        public float parryAttackerStun = .2f;
        public string parrySuccessEffectId;
        public float perfectDodgeThreatRadius;
        public CombatDefenseParameters Copy() => (CombatDefenseParameters)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatOutcomeFeedback
    {
        public HitOutcome outcome;
        public HitFeedbackProfile feedback;
        [NonSerialized] internal HitFeedbackSnapshot compiledFeedback;
        public CombatOutcomeFeedback Copy()
        {
            var result = (CombatOutcomeFeedback)MemberwiseClone();
            result.compiledFeedback = feedback ? new HitFeedbackSnapshot(feedback) : null;
            return result;
        }
    }

    [Serializable]
    public sealed class CombatReactionRule
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "受击响应";
        public CombatReactionRole role;
        public HitOutcome outcome;
        public CombatHitDirection direction;
        public CombatAttackStrength minimumStrength;
        public CombatAttackStrength maximumStrength = CombatAttackStrength.Launch;
        public string actionId;
        public int priority;
        public float blendSeconds = .12f;
        public CombatReactionRule Copy() => (CombatReactionRule)MemberwiseClone();
    }

    // The asset is read once when an executor starts, just like its action definitions.
    public sealed class CombatReactionSnapshot
    {
        public readonly float initialPoise, poiseRecoveryDelay;
        public readonly string superArmorTag;
        internal readonly string poiseBreakActionId;
        internal readonly float poiseBreakBlendSeconds;
        public readonly IReadOnlyList<CombatReactionRule> rules;
        internal readonly CombatAction deathAnimation;
        internal readonly float deathBlendSeconds;
        internal CombatReactionSnapshot(CombatReactionProfile profile)
        {
            initialPoise = profile ? profile.initialPoise : 0;
            poiseRecoveryDelay = profile ? profile.poiseRecoveryDelay : 0;
            poiseBreakActionId = profile ? profile.poiseBreakActionId : null;
            poiseBreakBlendSeconds = profile ? profile.poiseBreakBlendSeconds : 0;
            superArmorTag = profile ? profile.superArmorTag : "state.superArmor";
            rules = profile ? profile.rules.ConvertAll(rule => rule.Copy()).AsReadOnly()
                : new List<CombatReactionRule>().AsReadOnly();
            if (profile && profile.deathClip)
            {
                var clip = profile.deathClip;
                deathAnimation = new CombatAction
                {
                    displayName = "死亡",
                    clip = clip,
                    // A looping clip can wrap at its exact length. Hold just before that point.
                    duration = clip.isLooping ? clip.length * .99999f : clip.length,
                    motionSource = CombatMotionSource.None
                };
                deathBlendSeconds = profile.deathBlendSeconds;
            }
        }
        public CombatReactionRule Select(CombatReactionRole role, CombatHitResult hit)
        {
            var direction = role == CombatReactionRole.Defender ? hit.direction : hit.attackerDirection;
            CombatReactionRule selected = null;
            foreach (var rule in rules)
            {
                if (rule.role != role || rule.outcome != hit.outcome ||
                    rule.direction != CombatHitDirection.Any && rule.direction != direction ||
                    hit.strength < rule.minimumStrength || hit.strength > rule.maximumStrength) continue;
                if (selected == null || rule.priority > selected.priority ||
                    rule.priority == selected.priority && selected.direction == CombatHitDirection.Any && rule.direction != CombatHitDirection.Any)
                    selected = rule;
            }
            return selected;
        }
    }

    public static class CombatDefenseValidation
    {
        public static void Validate(CombatActionSet set, HashSet<string> actionIds, List<string> errors)
        {
            var profile = set.reactionProfile;
            if (!profile) return;
            string name = profile.displayName + "：";
            if (!Nonnegative(profile.initialPoise) || !Nonnegative(profile.poiseRecoveryDelay))
                errors.Add(name + "初始韧性和破韧恢复时间必须是有限非负数");
            if (!string.IsNullOrEmpty(profile.poiseBreakActionId))
            {
                if (!actionIds.Contains(profile.poiseBreakActionId)) errors.Add(name + "破韧动作不存在");
                if (!Nonnegative(profile.poiseBreakBlendSeconds)) errors.Add(name + "破韧动画混合时间必须是有限非负数");
            }
            if (profile.deathClip)
            {
                if (profile.deathClip.legacy) errors.Add(name + "死亡动画需要使用 Animator 动画片段");
                if (!Nonnegative(profile.deathBlendSeconds)) errors.Add(name + "死亡动画混合时间必须是有限非负数");
            }
            if (profile.rules == null) { errors.Add(name + "响应规则列表不能为空"); return; }
            var ids = new HashSet<string>();
            foreach (var rule in profile.rules)
            {
                if (rule == null) { errors.Add(name + "存在空响应规则"); continue; }
                string label = name + rule.displayName + "：";
                if (string.IsNullOrEmpty(rule.id) || !ids.Add(rule.id)) errors.Add(label + "规则标识缺失或重复");
                if (!Enum.IsDefined(typeof(CombatReactionRole), rule.role) || !Enum.IsDefined(typeof(HitOutcome), rule.outcome) ||
                    !Enum.IsDefined(typeof(CombatHitDirection), rule.direction) ||
                    !Enum.IsDefined(typeof(CombatAttackStrength), rule.minimumStrength) || !Enum.IsDefined(typeof(CombatAttackStrength), rule.maximumStrength) ||
                    rule.minimumStrength > rule.maximumStrength) errors.Add(label + "结果、方向或强度范围无效");
                if (!actionIds.Contains(rule.actionId ?? "")) errors.Add(label + "响应动作不存在");
                if (!Nonnegative(rule.blendSeconds)) errors.Add(label + "混合时间必须是有限非负数");
            }
        }

        public static void ValidateWindow(CombatWindow window, List<string> errors, string name, HashSet<string> actionIds = null)
        {
            if (window.kind == CombatWindowKind.Hit)
            {
                ValidateAttack(window.attack, errors, name);
                ValidateOutcomeFeedback(window, errors, name);
            }
            else if (window.kind == CombatWindowKind.SuperArmor)
            {
                var armor = window.defense;
                if (armor == null) { errors.Add(name + "缺少霸体参数"); return; }
                if (!Enum.IsDefined(typeof(CombatAttackStrength), armor.maximumStrength) ||
                    !Enum.IsDefined(typeof(CombatArmorMode), armor.armorMode)) errors.Add(name + "霸体强度或类型无效");
                if (armor.armorMode == CombatArmorMode.HitCount && armor.armorHitLimit < 1)
                    errors.Add(name + "破霸所需命中次数必须至少为 1");
                if (armor.armorMode == CombatArmorMode.Poise && (!CombatValidation.Finite(armor.armorPoise) || armor.armorPoise <= 0))
                    errors.Add(name + "窗口独立韧性必须是大于零的有限数值");
                if (!string.IsNullOrEmpty(armor.armorBreakActionId) && actionIds != null && !actionIds.Contains(armor.armorBreakActionId))
                    errors.Add(name + "指定的破霸响应动作不存在");
            }
            else if (window.kind == CombatWindowKind.Block || window.kind == CombatWindowKind.Parry || window.kind == CombatWindowKind.PerfectDodge)
            {
                var defense = window.defense;
                if (defense == null) errors.Add(name + "防御参数不能为空");
                else if (!CombatValidation.Finite(defense.angle) || defense.angle < 0 || defense.angle > 360 ||
                    !CombatValidation.Finite(defense.blockedDamageMultiplier) || defense.blockedDamageMultiplier < 0 || defense.blockedDamageMultiplier > 1 ||
                    !Nonnegative(defense.resourceMultiplier) || !Nonnegative(defense.parryAttackerStun) ||
                    !Nonnegative(defense.perfectDodgeThreatRadius) || !Enum.IsDefined(typeof(CombatAttackStrength), defense.maximumStrength))
                    errors.Add(name + "防御角度、削血比例、资源倍率、硬直或威胁范围无效");
            }
        }

        internal static void ValidateAttack(CombatAttackParameters attack, List<string> errors, string name)
        {
            if (attack == null) errors.Add(name + "攻击参数不能为空");
            else if (!Enum.IsDefined(typeof(CombatAttackStrength), attack.strength) || !Nonnegative(attack.poiseDamage) ||
                !Nonnegative(attack.guardDamage)) errors.Add(name + "攻击强度、削韧或格挡冲击参数无效");
        }

        internal static void ValidateOutcomeFeedback(CombatHitSettings settings, List<string> errors, string name)
        {
            if (settings.outcomeFeedbacks == null) { errors.Add(name + "结果反馈列表不能为空"); return; }
            var outcomes = new HashSet<HitOutcome>();
            foreach (var entry in settings.outcomeFeedbacks)
            {
                if (entry == null || !Enum.IsDefined(typeof(HitOutcome), entry.outcome) || !outcomes.Add(entry.outcome))
                { errors.Add(name + "结果反馈类型无效或重复"); continue; }
                CombatValidation.ValidateFeedback(entry.feedback, errors, name);
            }
        }
        static bool Nonnegative(float value) => CombatValidation.Finite(value) && value >= 0;
    }
}
