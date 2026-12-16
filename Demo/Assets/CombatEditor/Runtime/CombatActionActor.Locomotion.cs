using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionActor
    {
        [SerializeField, Tooltip("Buff 生效时可把这件武器挂到配置的角色节点。")]
        Transform formWeapon;
        Transform mountedWeapon, originalWeaponParent;
        Vector3 originalWeaponPosition;
        Quaternion originalWeaponRotation;
        CombatLocomotionController locomotionController;
        CombatLocomotionProfile preparedLocomotion;
        public CombatLocomotionController LocomotionController => locomotionController;
        public bool UsesConfiguredLocomotion => actionSet && actionSet.locomotionProfile &&
            actionSet.locomotionProfile.control != null && actionSet.locomotionProfile.control.enabled;

        // Run before constructing the graph, which takes ownership of the Animator controller.
        void PrepareLocomotion()
        {
            preparedLocomotion = null;
            if (!UsesConfiguredLocomotion) return;
            var profile = actionSet.locomotionProfile;
            var errors = new List<string>();
#if UNITY_EDITOR
            if (CombatLocomotionProfile.EditorValidate != null) errors.AddRange(CombatLocomotionProfile.EditorValidate(profile));
#endif
            CombatLocomotionRules.Validate(profile, errors);
            if (!animator) animator = GetComponentInChildren<Animator>();
            if (!animator) errors.Add("角色缺少 Animator。");
            if (!profile.controller) errors.Add("移动状态绑定缺少基础 Controller。");
            int idleCount = 0;
            foreach (var state in profile.states ?? new List<CombatLocomotionStateBinding>())
            {
                if (state == null || !state.IsValidated(profile)) errors.Add("移动状态尚未通过 Controller 校验，请在移动衔接中检查并修复。");
                if (state != null && state.role == CombatLocomotionStateRole.Idle) idleCount++;
            }
            if (idleCount != 1) errors.Add("自动移动需要指定唯一的 Idle 状态。");
            if (errors.Count > 0)
            {
                CombatRuntimeConsole.Report(this, CombatRuntimeDiagnosticSeverity.Error,
                    "自动移动未启动：" + string.Join("；", new HashSet<string>(errors)));
                return;
            }
            animator.runtimeAnimatorController = profile.controller;
            preparedLocomotion = profile;
        }

        void InitializeLocomotion()
        {
            if (!preparedLocomotion || animationDriver == null) return;
            var idle = preparedLocomotion.states.Find(state => state.role == CombatLocomotionStateRole.Idle);
            if (!animationDriver.TryPlayLocomotionState(preparedLocomotion, idle.id, 0, out string reason))
            {
                CombatRuntimeConsole.Report(this, CombatRuntimeDiagnosticSeverity.Error, "自动移动未启动：" + reason);
                return;
            }
            locomotionController = new CombatLocomotionController(preparedLocomotion, animationDriver, RequestLocomotionAction);
            locomotionController.Changed += ReportLocomotion;
        }

        string ApplyFormPresentation(CombatFormChange change)
        {
            Transform mount = null;
            if (!string.IsNullOrWhiteSpace(change.weaponMountPath))
            {
                mount = transform.Find(change.weaponMountPath);
                if (!formWeapon || !mount || formWeapon == transform || mount == formWeapon || mount.IsChildOf(formWeapon))
                    return "武器或目标挂点无效，请检查角色的形态武器和挂点路径";
            }

            var profile = change.locomotion;
            if (profile && locomotionController?.Profile != profile)
            {
                if (animationDriver == null || profile.control?.enabled != true)
                    return "目标移动配置需要启用自动移动，且角色已经初始化动画";
                var errors = new List<string>();
                if (!CombatLocomotionRules.Validate(profile, errors)) return string.Join("；", errors);
                var idle = profile.states.Find(state => state?.role == CombatLocomotionStateRole.Idle);
                if (!animationDriver.TryPlayLocomotionState(profile, idle.id, 0, out string reason)) return reason;

                if (locomotionController != null) locomotionController.Changed -= ReportLocomotion;
                locomotionController = new CombatLocomotionController(profile, animationDriver, RequestLocomotionAction);
                locomotionController.Changed += ReportLocomotion;
                if (Runner?.Current != null) locomotionController.ActionStarted();
            }

            if (mount)
            {
                if (mountedWeapon != formWeapon)
                {
                    RestoreFormWeapon();
                    mountedWeapon = formWeapon;
                    originalWeaponParent = formWeapon.parent;
                    originalWeaponPosition = formWeapon.localPosition;
                    originalWeaponRotation = formWeapon.localRotation;
                }
                formWeapon.SetParent(mount, false);
                formWeapon.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            }
            return null;
        }

        void RestoreFormWeapon()
        {
            if (mountedWeapon)
            {
                mountedWeapon.SetParent(originalWeaponParent, false);
                mountedWeapon.SetLocalPositionAndRotation(originalWeaponPosition, originalWeaponRotation);
            }
            mountedWeapon = null;
        }

        CombatActionRequestResult RequestLocomotionAction(CombatLocomotionTransitionRule rule)
            => Runner.Request(new CombatActionRequest
            {
                actionId = rule.requestedActionId,
                policy = CombatActionRequestPolicy.IdleOnly,
                blendSeconds = rule.actionBlendSeconds
            });

        void ReportLocomotion(string reason, bool warning)
            => CombatRuntimeConsole.Report(this, warning ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information, reason);

        void TickLocomotion(float delta, bool actionAtStepStart)
        {
            if (Runner == null) return;
            var brain = !playerInput && enemyTargetDriver && !enemyTargetDriver.IsIdle ? enemyTargetDriver.Brain : null;
            if (locomotionController == null && brain?.UsesFollowMovement != true) return;
            var characterController = GetComponent<CharacterController>();
            // Without a CharacterController, this driver assumes a flat grounded character.
            bool grounded = !characterController || !characterController.enabled || characterController.isGrounded;
            Vector3 world;
            float yaw;
            if (brain?.UsesFollowMovement == true)
            {
                brain.TickFollowMovement(locomotionController, transform.position, transform.eulerAngles.y,
                    delta, grounded, actionAtStepStart, out world, out yaw);
                if (world == Vector3.zero && yaw == 0) return;
            }
            else
            {
                bool controllable = playerInput && IsDeployed && !IsGameplayInputSuspended && health > 0 && Runner.ResponseLockRemaining <= 0;
                float movementDelta = actionAtStepStart || Runner.Current != null ? 0 : delta;
                Vector3 input = ResolveWorldMovementInput();
                locomotionController.Tick(new Vector2(input.x, input.z), movementDelta, transform.eulerAngles.y, grounded,
                    controllable, Runner.Current != null, Runner.Context, Runner.LocomotionPredicates, out world, out yaw);
                if (!controllable) return;
            }
            if (actionAtStepStart || Runner.Current != null) return;
            if (characterController && characterController.enabled) characterController.Move(world);
            else transform.position += world;
            transform.Rotate(0, yaw, 0, Space.World);
        }
    }
}
