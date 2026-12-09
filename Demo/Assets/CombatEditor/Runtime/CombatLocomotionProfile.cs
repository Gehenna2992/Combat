using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatLocomotionMotionSource { ManualSpeed = 0, BakedRootMotion = 1 }

    [Serializable]
    public sealed class CombatLocomotionStateValidation
    {
        public RuntimeAnimatorController controller;
        public string stateFullPath;
        public int layer;
        public AnimationClip clip;
        public string speedParameter;
        public float baselineSpeed;
        public bool dedicatedSpeedParameter;
    }

    [Serializable]
    public sealed class CombatLocomotionStateBinding
    {
        public string id = Guid.NewGuid().ToString("N");
        public string displayName = "移动状态";
        public string aliases = "locomotion";
        public string stateFullPath = "基础移动.走路";
        public int layer;
        public CombatFootstepProfile footstepProfile;
        public CombatLocomotionStateRole role;
        public CombatLocomotionMotionSource motionSource;
        [HideInInspector] public CombatLocomotionGait gait; // Serialized compatibility only.
        public bool overrideMovementSpeed;
        public float movementSpeed = 2;
        public bool adaptAnimationRate;
        public float animationReferenceSpeed = 2;
        public float minimumAnimationRate = .5f;
        public float maximumAnimationRate = 2;
        // The fixed state speed, excluding its optional speed multiplier parameter.
        public float baselineSpeed = 1;
        public string speedParameter;
        [HideInInspector] public CombatLocomotionStateValidation validation;
        public int StateHash => Animator.StringToHash(stateFullPath ?? "");
        public bool IsValidated(CombatLocomotionProfile profile) => profile && validation != null &&
            validation.controller == profile.controller && validation.stateFullPath == stateFullPath &&
            validation.layer == layer && footstepProfile && validation.clip == footstepProfile.clip &&
            validation.speedParameter == speedParameter && Mathf.Abs(validation.baselineSpeed - baselineSpeed) < .0001f;
    }

    public sealed class CombatLocomotionProfile : ScriptableObject
    {
#if UNITY_EDITOR
        public static Func<CombatLocomotionProfile, List<string>> EditorValidate;
        public static Action<CombatLocomotionProfile, Animator> EditorPrepareMotion;
#endif
        public string displayName = "移动状态绑定";
        public string aliases = "locomotion controller";
        public RuntimeAnimatorController controller;
        public CombatActionSet actionSet;
        public CombatLocomotionControlSettings control = new CombatLocomotionControlSettings();
        public List<CombatLocomotionStateBinding> states = new List<CombatLocomotionStateBinding>();
        public List<CombatLocomotionTransitionRule> transitions = new List<CombatLocomotionTransitionRule>();
        public float minimumRateScale = .5f;
        public float maximumRateScale = 2;
        public CombatLocomotionStateBinding Find(string id) => states?.Find(binding => binding != null && binding.id == id);
        public CombatLocomotionTransitionRule FindTransition(string id) => transitions?.Find(rule => rule != null && rule.id == id);
    }

    [Serializable]
    public sealed class CombatLocomotionControlSettings
    {
        public bool enabled;
        public CombatLocomotionSpeedSource speedSource;
        public float targetSpeed = 2;
        // Zero explicitly preserves instantaneous acceleration for older configurations.
        public float acceleration = 8;
        [HideInInspector] public float walkSpeed = 2;
        [HideInInspector] public float runSpeed = 5;
        public float turnSpeed = 540;
        public float deceleration = 12;
        public float quickTurnSeconds = .2f;
        public float quickTurnMinAngle = 150;
        [HideInInspector] public bool resetModeWhenIdle = true;
    }

    // Keep zero for assets serialized before speed ownership was separated from gait.
    public enum CombatLocomotionSpeedSource { LegacyGait = 0, StateTarget = 1, GlobalTarget = 2 }

    public sealed class CombatLocomotionTransitionPlan
    {
        public CombatLocomotionStateBinding Source { get; internal set; }
        public CombatLocomotionStateBinding Target { get; internal set; }
        public CombatFootstepMatch Match { get; internal set; }
        public float TargetTime { get; internal set; }
        // Absolute value assigned to the target state's dedicated float speed multiplier parameter.
        public float TargetSpeedMultiplier { get; internal set; }
        public bool SynchronizesRate { get; internal set; }
        public float BlendSeconds { get; internal set; }
        public CombatLocomotionTransitionRule Rule { get; internal set; }
        public CombatLocomotionTransitionMode Mode { get; internal set; }
    }
}
