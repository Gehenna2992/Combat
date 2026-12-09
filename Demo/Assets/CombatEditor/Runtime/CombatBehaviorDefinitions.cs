using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public enum CombatComboRecordMode { Started, TimelinePoint, HitConfirmed, Completed }
    // Keep existing serialized values: old actions use Clear=0 / Preserve=1.
    public enum CombatComboMemoryPolicy { Clear, Preserve, Inherit }
    public enum CombatComboResumePolicy { Inherit, Disabled, Window }
    public enum CombatSustainMode { WhileHeld, RepeatPress }
    public enum CombatSustainPlayback { Loop, HoldPose }
    public enum CombatActionPhase { Enter, Sustain, Exit }

    [Serializable]
    public sealed class CombatComboGroup
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "普通攻击连招";
        public string aliases = "normal attack combo";
        public float memorySeconds = 1;
        public bool resetOnModuleChange = true;
        public InputToken resumeInput = new InputToken { gesture = InputGesture.Press };
        public float bufferSeconds = .2f;
        public int priority = 10;
        public float blendSeconds = .12f;
        // Old groups opt in explicitly, so loading existing assets does not alter interruption behavior.
        public bool useSharedSettings;
        public CombatComboMemoryPolicy defaultMemoryPolicy = CombatComboMemoryPolicy.Preserve;
        public bool defaultAllowResume = true;
        // Public cancel windows use normalized action progress rather than seconds.
        public List<ActionTransition> sharedTransitions = new List<ActionTransition>();
        public CombatComboGroup Copy()
        {
            var copy = (CombatComboGroup)MemberwiseClone();
            copy.resumeInput = resumeInput?.Copy();
            copy.sharedTransitions = sharedTransitions?.ConvertAll(edge => edge?.Copy());
            return copy;
        }
    }

    [Serializable]
    public sealed class CombatChargeLevel
    {
        public string displayName = "蓄力一级";
        public float minimumSeconds;
        public string actionId;
        public CombatChargeLevel Copy() => (CombatChargeLevel)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatSustainDefinition
    {
        public bool enabled;
        public string inputKey = "guard";
        public CombatSustainMode mode;
        public CombatSustainPlayback playback;
        public float start = .2f;
        public float end = .6f;
        public float initialSeconds = .3f;
        public float extensionSeconds = .15f;
        public float maximumSeconds;
        public float resourcePerSecond;
        public string releaseActionId;
        public string exhaustedActionId;
        public string maximumActionId;
        public float exitBlendSeconds = .12f;
        public List<CombatChargeLevel> chargeLevels = new List<CombatChargeLevel>();
        public CombatSustainDefinition Copy()
        {
            var copy = (CombatSustainDefinition)MemberwiseClone();
            copy.chargeLevels = chargeLevels?.ConvertAll(level => level?.Copy());
            return copy;
        }
    }
}
