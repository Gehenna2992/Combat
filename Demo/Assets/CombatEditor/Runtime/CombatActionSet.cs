using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Serialization;

namespace CombatEditor
{
    public enum CombatWindowKind { Hit = 0, Block = 2, Parry = 3, PerfectDodge = 4, SuperArmor = 5 }
    public enum InputGesture { Tap, Hold, Release, Automatic, Press }
    public enum HitOutcome { Hit, Blocked, Parried, Dodged, PerfectDodged, GuardBroken }

    [Serializable]
    public abstract class CombatBuffBranch
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "Buff 分支";
        public bool enabled = true;
        public int priority;
        public CombatCondition condition = new CombatCondition { kind = CombatConditionKind.Effect };
        public List<CombatCondition> additionalConditions = new List<CombatCondition>();

        protected T CopyBranch<T>() where T : CombatBuffBranch
        {
            var copy = (T)MemberwiseClone();
            copy.condition = condition?.Copy();
            copy.additionalConditions = additionalConditions?.ConvertAll(item => item?.Copy()) ?? new List<CombatCondition>();
            return copy;
        }
    }

    [Flags]
    public enum CombatHitSettingsPage { Attack = 1, Effects = 2, Feedback = 4 }

    [Serializable]
    public sealed class CombatHitBuffBranch : CombatBuffBranch
    {
        public bool overrideRadius;
        public float radius = .6f;
        public float height = 1.2f;
        public Vector3 size = Vector3.one;
        public bool overrideDamage;
        public float damage = 10;
        public bool overrideFeedback;
        public HitFeedbackProfile feedback;
        public CombatHitSettingsPage overridePages;
        [HideInInspector] public CombatHitSettingsPage initializedPages;
        public CombatHitSettings settings = new CombatHitSettings();

        public bool Overrides(CombatHitSettingsPage page) => settings != null && (overridePages & page) != 0;

        public CombatHitBuffBranch Copy()
        {
            var copy = CopyBranch<CombatHitBuffBranch>();
            copy.settings = settings?.CopySettings();
            return copy;
        }
    }

    [Serializable]
    public class CombatHitSettings
    {
        public Vector3 center = new Vector3(0, 1, 1);
        public float radius = .6f;
        public CombatHitDetection detection = new CombatHitDetection();
        public float damage = 10;
        public bool blockable = true;
        public bool parryable = true;
        public CombatAttackParameters attack = new CombatAttackParameters();
        public CombatImpactDirection impactDirection;
        [Range(-90, 90)] public float impactAngle;
        public List<CombatOutcomeFeedback> outcomeFeedbacks = new List<CombatOutcomeFeedback>();
        public List<CombatAbilityDamageRule> damageRules = new List<CombatAbilityDamageRule>();
        public List<CombatHitEffectRule> effectRules = new List<CombatHitEffectRule>();
        public HitFeedbackProfile feedback;
        public AudioClip hitSoundOverride;
        [NonSerialized] internal HitFeedbackSnapshot compiledFeedback;

        public void CopyPageFrom(CombatHitSettings source, CombatHitSettingsPage page) => SetPagesFrom(source, page, true);

        protected void SetPagesFrom(CombatHitSettings source, CombatHitSettingsPage pages, bool copy)
        {
            if ((pages & CombatHitSettingsPage.Attack) != 0)
            {
                center = source.center;
                radius = source.radius;
                detection = copy ? source.detection?.Copy() : source.detection;
                damage = source.damage;
                blockable = source.blockable;
                parryable = source.parryable;
                attack = copy ? source.attack?.Copy() : source.attack;
                damageRules = copy ? source.damageRules?.ConvertAll(rule => rule?.Copy()) : source.damageRules;
            }
            if ((pages & CombatHitSettingsPage.Effects) != 0)
                effectRules = copy ? source.effectRules?.ConvertAll(rule => rule?.Copy()) : source.effectRules;
            if ((pages & CombatHitSettingsPage.Feedback) != 0)
            {
                impactDirection = source.impactDirection;
                impactAngle = source.impactAngle;
                outcomeFeedbacks = copy ? source.outcomeFeedbacks?.ConvertAll(item => item?.Copy()) : source.outcomeFeedbacks;
                feedback = source.feedback;
                hitSoundOverride = source.hitSoundOverride;
                compiledFeedback = copy ? (feedback ? new HitFeedbackSnapshot(feedback) : null) : source.compiledFeedback;
            }
        }

        internal CombatHitSettings CopySettings()
        {
            var copy = (CombatHitSettings)MemberwiseClone();
            copy.SetPagesFrom(this, CombatHitSettingsPage.Attack | CombatHitSettingsPage.Effects | CombatHitSettingsPage.Feedback, true);
            return copy;
        }
    }

    [Serializable]
    public sealed class CombatWindow : CombatHitSettings
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "命中窗口";
        public CombatWindowKind kind;
        public float start = .2f;
        public float end = .35f;
        public CombatDefenseParameters defense = new CombatDefenseParameters();
        public List<CombatHitBuffBranch> buffBranches = new List<CombatHitBuffBranch>();
        public bool requireBuffBranch;
        [NonSerialized] internal string resolvedBuffBranchId;

        internal bool HasHitEffects => effectRules?.Count > 0 || buffBranches?.Exists(branch => branch?.enabled == true &&
            branch.Overrides(CombatHitSettingsPage.Effects) && branch.settings.effectRules?.Count > 0) == true;
        internal bool HasDamageRules => damageRules?.Count > 0 || buffBranches?.Exists(branch => branch?.enabled == true &&
            branch.Overrides(CombatHitSettingsPage.Attack) && branch.settings.damageRules?.Count > 0) == true;
        internal bool RequiresHitPoseSamples => kind == CombatWindowKind.Hit && (NeedsPoseSamples(detection) ||
            buffBranches?.Exists(branch => branch?.enabled == true && branch.Overrides(CombatHitSettingsPage.Attack) &&
                NeedsPoseSamples(branch.settings.detection)) == true);

        static bool NeedsPoseSamples(CombatHitDetection value) => value != null &&
            (value.sweep || value.attachment != CombatEffectAttachment.ActorRoot || value.repeatInterval > 0);

        public CombatWindow ApplyBranch(CombatHitBuffBranch branch)
        {
            var result = (CombatWindow)MemberwiseClone();
            result.resolvedBuffBranchId = branch.id;
            if (branch.settings != null) result.SetPagesFrom(branch.settings, branch.overridePages, false);
            if (!branch.Overrides(CombatHitSettingsPage.Attack))
            {
                if (branch.overrideRadius)
                {
                    if (detection?.shape != CombatHitShape.Box) result.radius = branch.radius;
                    if (detection?.shape == CombatHitShape.Capsule || detection?.shape == CombatHitShape.Box)
                    {
                        result.detection = detection.Copy();
                        if (detection.shape == CombatHitShape.Capsule) result.detection.height = branch.height;
                        else result.detection.size = branch.size;
                    }
                }
                if (branch.overrideDamage) result.damage = branch.damage;
            }
            if (!branch.Overrides(CombatHitSettingsPage.Feedback) && branch.overrideFeedback)
            {
                result.feedback = branch.feedback;
                result.compiledFeedback = branch.feedback ? new HitFeedbackSnapshot(branch.feedback) : null;
            }
            return result;
        }
        public CombatWindow Copy()
        {
            var result = (CombatWindow)CopySettings();
            result.buffBranches = buffBranches?.ConvertAll(item => item?.Copy()) ?? new List<CombatHitBuffBranch>();
            result.defense = defense?.Copy();
            return result;
        }
    }

    [Serializable]
    public sealed class InputToken
    {
        public string key = "attack";
        public InputGesture gesture;
        public CombatInputDirection direction;
        public List<string> modifiers = new List<string>();
        public InputToken Copy()
        {
            var result = (InputToken)MemberwiseClone();
            result.modifiers = modifiers == null ? new List<string>() : new List<string>(modifiers);
            return result;
        }
    }

    [Serializable]
    public sealed class ActionTransition
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "轻击派生";
        public string targetId;
        public string targetModuleId;
        public float start = .3f;
        public float end = .8f;
        public int priority;
        public float bufferSeconds = .2f;
        public CombatPreInput preInput = new CombatPreInput();
        public float sequenceGap = .8f;
        public float minimumHold = .35f;
        public float blendSeconds = .12f;
        public AnimationCurve blendCurve;
        public CombatTransitionSyncMode syncMode;
        public string syncMarker;
        public float targetStart;
        public bool requiresHit;
        public List<CombatCondition> conditions = new List<CombatCondition>();
        public List<InputToken> sequence = new List<InputToken> { new InputToken() };
        // Set on resolved copies only; source authoring data never contains a compiled ownership marker.
        [NonSerialized] public string inheritedComboGroupId;

        public bool IsAutomatic => sequence?.Count == 1 && sequence[0]?.gesture == InputGesture.Automatic;
        public float ExecutionEnd => IsAutomatic ? start : end;

        public ActionTransition Copy()
        {
            var result = (ActionTransition)MemberwiseClone();
            result.blendCurve = CombatBlend.Copy(blendCurve);
            result.preInput = preInput?.Copy();
            result.sequence = sequence?.ConvertAll(item => item?.Copy());
            result.conditions = conditions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    public enum CombatInterruptDefenseRequirement { None, Blocked, Parried }
    public enum CombatInterruptHitRequirement { None, ConfirmedHit, Whiff, Blocked, Parried, Dodged, PerfectDodged, GuardBroken }

    [Serializable]
    public sealed class CombatInterruptWindow
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "允许打断";
        public float start = .3f;
        public float end = .8f;
        public CombatInterruptDefenseRequirement defenseRequirement;
        public CombatInterruptHitRequirement hitRequirement;
        public bool allowMovement;
        public CombatMovementInterruptExit movementExit = new CombatMovementInterruptExit();
        public bool allowRoleSwitch;
        public CombatPreInput preInput = new CombatPreInput();
        public List<string> actionIds = new List<string>();
        public int priority;
        public float blendSeconds = .12f;
        public CombatInterruptWindow Copy()
        {
            var result = (CombatInterruptWindow)MemberwiseClone();
            result.actionIds = actionIds == null ? null : new List<string>(actionIds);
            result.preInput = preInput?.Copy();
            result.movementExit = movementExit?.Copy();
            return result;
        }
    }

    public enum CombatMovementInterruptStartMode { FixedTime, Footstep }
    public enum CombatMovementInterruptSpeedMode { Inherit, Specified }

    [Serializable]
    public sealed class CombatMovementInterruptExit
    {
        public string targetStateId;
        public CombatMovementInterruptStartMode startMode;
        public float targetStartTime;
        public string targetFootstepId;
        public CombatMovementInterruptSpeedMode speedMode;
        public float entrySpeed;

        public bool HasTarget => !string.IsNullOrWhiteSpace(targetStateId);
        public CombatMovementInterruptExit Copy() => (CombatMovementInterruptExit)MemberwiseClone();

        public bool TryResolveTarget(CombatLocomotionProfile profile, out CombatLocomotionStateBinding target,
            out float targetTime, out string reason)
        {
            target = profile ? profile.Find(targetStateId) : null;
            targetTime = 0;
            reason = "";
            if (!profile) { reason = "当前动作集没有绑定移动衔接资产"; return false; }
            if (!HasTarget || target == null) { reason = "目标移动状态不存在"; return false; }
            var material = target.footstepProfile;
            if (!material || !material.clip || !CombatValidation.Finite(material.Duration) || material.Duration <= 0)
            { reason = "目标移动状态缺少有效的动画素材"; return false; }

            switch (startMode)
            {
                case CombatMovementInterruptStartMode.FixedTime:
                    targetTime = targetStartTime;
                    break;
                case CombatMovementInterruptStartMode.Footstep:
                    var marker = string.IsNullOrWhiteSpace(targetFootstepId) ? null :
                        material.markers?.Find(item => item != null && item.id == targetFootstepId);
                    if (marker == null || marker.kind != CombatFootstepEvent.LeftDown && marker.kind != CombatFootstepEvent.RightDown)
                    { reason = "请从目标移动状态选择一个仍有效的落地标记"; return false; }
                    if (material.markers.FindIndex(item => item != null && item.id == marker.id) !=
                        material.markers.FindLastIndex(item => item != null && item.id == marker.id))
                    { reason = "目标移动状态有重复的落地标记标识"; return false; }
                    targetTime = marker.time;
                    break;
                default:
                    reason = "目标起播方式无效";
                    return false;
            }

            if (!CombatValidation.Finite(targetTime) || targetTime < 0 || targetTime > material.Duration ||
                material.looping && targetTime == material.Duration && startMode == CombatMovementInterruptStartMode.Footstep)
            { reason = "目标起播时间超出移动动画素材范围"; return false; }
            if (material.looping && targetTime == material.Duration) targetTime = 0;
            return true;
        }

        public bool TryResolveEntrySpeed(float beforeAction, out float speed, out string reason)
        {
            speed = 0;
            reason = "";
            if (speedMode == CombatMovementInterruptSpeedMode.Inherit) { speed = beforeAction; return true; }
            if (speedMode != CombatMovementInterruptSpeedMode.Specified)
            { reason = "起步控制速度方式无效"; return false; }
            if (!CombatValidation.Finite(entrySpeed) || entrySpeed < 0)
            { reason = "指定的起步控制速度应为有限非负数（米／秒）"; return false; }
            speed = entrySpeed;
            return true;
        }
    }

    [Serializable]
    public sealed class CombatAction : ISerializationCallbackReceiver
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "新动作";
        public string aliases = "action";
        public string module = "基础动作";
        public AnimationClip clip;
        public AvatarMask mask;
        public float clipStart;
        public float duration = .8f;
        public float playbackSpeed = 1;
        public CombatActionSkill skill = new CombatActionSkill();
        public string comboGroupId;
        public int comboStage = 1;
        public CombatComboRecordMode comboRecordMode;
        public float comboRecordTime;
        public CombatComboMemoryPolicy comboMemoryPolicy = CombatComboMemoryPolicy.Inherit;
        public CombatComboResumePolicy comboResumePolicy;
        public float comboResumeStart;
        public float comboResumeEnd = .8f;
        public bool inheritSharedTransitions = true;
        public List<string> disabledSharedTransitionIds = new List<string>();
        public CombatSustainDefinition sustain = new CombatSustainDefinition();
        public Vector3 displacement;
        public float turnDegrees;
        public AnimationCurve movementCurve = AnimationCurve.Linear(0, 0, 1, 1);
        public CombatMotionSource motionSource;
        public CombatRootMotionData rootMotion;
        [SerializeField, HideInInspector, FormerlySerializedAs("tracking")]
        CombatAttackTracking legacyTracking;
        public List<CombatAttackTracking> trackingWindows = new List<CombatAttackTracking>();
        public List<CombatSyncMarker> syncMarkers = new List<CombatSyncMarker>();
        public List<CombatWindow> windows = new List<CombatWindow>();
        public List<CombatInterruptWindow> interruptWindows = new List<CombatInterruptWindow>();
        public List<CombatBuffCue> buffCues = new List<CombatBuffCue>();
        public List<CombatAudioCue> audioCues = new List<CombatAudioCue>();
        public List<CombatEffectCue> effectCues = new List<CombatEffectCue>();
        public List<CombatCameraShot> cameraShots = new List<CombatCameraShot>();
        public List<ActionTransition> transitions = new List<ActionTransition>();

        public bool HasAttackTracking => trackingWindows?.Exists(window => window?.enabled == true) == true;

        public CombatAttackTracking ActiveTrackingWindow(float time)
        {
            CombatAttackTracking active = null;
            if (trackingWindows == null) return active;
            foreach (var window in trackingWindows)
            {
                if (window?.enabled == true && window.start <= time && time < window.end &&
                    (active == null || window.start > active.start)) active = window;
            }
            return active;
        }

        void ISerializationCallbackReceiver.OnBeforeSerialize() { }

        void ISerializationCallbackReceiver.OnAfterDeserialize()
        {
            if (legacyTracking?.enabled != true) return;
            legacyTracking.id = "tracking";
            (trackingWindows ??= new List<CombatAttackTracking>()).Insert(0, legacyTracking);
            legacyTracking = null;
        }

        public CombatAction Copy()
        {
            var result = (CombatAction)MemberwiseClone();
            result.skill = skill?.Copy();
            result.sustain = sustain?.Copy();
            result.disabledSharedTransitionIds = disabledSharedTransitionIds == null ? null : new List<string>(disabledSharedTransitionIds);
            result.movementCurve = CombatBlend.Copy(movementCurve);
            result.rootMotion = rootMotion?.Copy();
            result.trackingWindows = trackingWindows?.ConvertAll(window => window?.Copy()) ?? new List<CombatAttackTracking>();
            result.syncMarkers = syncMarkers == null ? new List<CombatSyncMarker>() : syncMarkers.ConvertAll(item => item?.Copy());
            // An unfinished authoring asset can contain empty entries. Preserve them for validation instead of crashing copy.
            result.windows = windows?.ConvertAll(item => item?.Copy());
            result.interruptWindows = interruptWindows?.ConvertAll(item => item?.Copy());
            result.buffCues = buffCues?.ConvertAll(item => item?.Copy());
            result.audioCues = audioCues == null ? new List<CombatAudioCue>() : audioCues.ConvertAll(item => item?.Copy());
            result.effectCues = effectCues == null ? new List<CombatEffectCue>() : effectCues.ConvertAll(item => item?.Copy());
            result.cameraShots = cameraShots == null ? new List<CombatCameraShot>() : cameraShots.ConvertAll(item => item?.Copy());
            result.transitions = transitions?.ConvertAll(item => item?.Copy());
            return result;
        }
    }

    [CreateAssetMenu(menuName = "战斗编辑器/战斗配置/动作集", fileName = "新动作集")]
    public sealed class CombatActionSet : ScriptableObject
    {
        public int schemaVersion = 1;
        public string displayName = "新动作集";
        public string aliases = "combat moveset";
        public int authoringFps = 60;
        public CombatReactionProfile reactionProfile;
        public CombatInputProfile inputProfile;
        public CombatCameraProfile cameraProfile;
        public CombatLocomotionProfile locomotionProfile;
        public CombatAbilityLibrary abilityLibrary;
        public CombatTeamDefinition teamDefinition;
        public CombatTargetSelectionSettings targetSelection = new CombatTargetSelectionSettings();
        public CombatSimulationBodySettings simulationBody = new CombatSimulationBodySettings();
        public string initialModuleId;
        public List<CombatModule> modules = new List<CombatModule>();
        public List<ActionTransition> idleTransitions = new List<ActionTransition>();
        public List<CombatAction> actions = new List<CombatAction>();
        public List<CombatComboGroup> comboGroups = new List<CombatComboGroup>();
        public CombatAction Find(string id) => actions.Find(action => action != null && action.id == id);
    }

}
