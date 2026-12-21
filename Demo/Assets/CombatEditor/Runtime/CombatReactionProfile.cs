using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/战斗配置/受击响应配置", fileName = "新受击响应配置")]
    public sealed class CombatReactionProfile : ScriptableObject
    {
        public string displayName = "角色受击响应";
        public string aliases = "reaction response defense poise super armor";
        public float initialPoise;
        public float poiseRecoveryDelay = 2f;
        public string poiseBreakActionId;
        [Min(0)] public float poiseBreakBlendSeconds = .12f;
        public string superArmorTag = "state.superArmor";
        public AnimationClip deathClip;
        [Min(0)] public float deathBlendSeconds = .12f;
        public List<CombatReactionRule> rules = new List<CombatReactionRule>();
    }
}
