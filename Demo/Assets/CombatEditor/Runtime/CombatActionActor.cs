using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace CombatEditor
{
    [AddComponentMenu("战斗编辑器/动作执行角色")]
    public sealed partial class CombatActionActor : MonoBehaviour, ICombatEffectTarget
    {
        public CombatActionSet actionSet;
        public Animator animator;
        public bool playerInput;
        [SerializeField] float initialHealth = 100;
        float? suspendedHealth;
        bool simulationHealthLocked;
        public CombatEffectSystem Effects => Runner?.Effects;
        public bool SimulationHealthLocked
        {
            get => simulationHealthLocked;
            internal set
            {
                simulationHealthLocked = value;
                if (Effects != null) Effects.SimulationHealthLocked = value;
            }
        }
        public float health
        {
            get => Effects?.GetBase(CombatAttributeKeys.Health) ?? suspendedHealth ?? initialHealth;
            set
            {
                if (Effects != null) Effects.SetBase(CombatAttributeKeys.Health, value);
                else if (suspendedHealth.HasValue) suspendedHealth = value;
                else initialHealth = value;
            }
        }
        public float resource = 100;
        public LayerMask hitLayers = ~0;
        public CombatCameraShake feedbackCamera;
        [Tooltip("移动与输入方向选敌使用的镜头。留空时沿用世界坐标移动。第三人称镜头组件会自动设置。")]
        public Transform movementReference;
        /// <summary>保留原始输入坐标，将当前方向转换为水平世界方向；同时供移动与选敌使用。</summary>
        public Vector3 ResolveWorldMovementInput()
        {
            Vector2 input = Runner?.Inputs.DirectionVector ?? Vector2.zero;
            if (!movementReference) return new Vector3(input.x, 0, input.y);
            Vector3 forward = Vector3.ProjectOnPlane(movementReference.forward, Vector3.up);
            if (forward.sqrMagnitude < .0001f) forward = Vector3.Cross(movementReference.right, Vector3.up);
            forward.Normalize();
            return forward * input.y + Vector3.Cross(Vector3.up, forward) * input.x;
        }
        public CombatActionRunner Runner { get; private set; }
        // 首次 Update 绑定后可用；禁用角色时释放。基础移动系统通过此入口驱动保留的 Animator 控制器。
        public CombatAnimationDriver AnimationDriver => animationDriver;
        public CombatHitResult? LastHit { get; private set; }
        public CombatConditionValues ConditionValues { get; } = new CombatConditionValues();
        public ICombatConditionSource ConditionTarget => ResolveConditionTarget();
        public CombatTeamController Team => teamOwner ? teamOwner : null;
        public bool IsDeployed { get; private set; } = true;
        internal ICombatConditionSource RawConditionTarget => conditionTarget;
        internal readonly struct ConditionTargetBinding
        {
            internal readonly ICombatConditionSource target;
            internal readonly bool exact;
            internal ConditionTargetBinding(ICombatConditionSource target, bool exact) { this.target = target; this.exact = exact; }
        }
        CombatTeamController teamOwner;
        readonly Dictionary<Renderer, bool> teamRendererStates = new Dictionary<Renderer, bool>();
        readonly Dictionary<Collider, bool> teamColliderStates = new Dictionary<Collider, bool>();
        ICombatConditionSource conditionTarget;
        bool exactConditionTarget;
        CombatEnemyActor enemyTargetDriver;
        CombatAnimationDriver animationDriver;
        CombatActionStart? pendingAnimation;
        float animationAdvancedDelta;
        CombatInputAdapter inputAdapter;
        CombatDigitalDirection fallbackDigitalDirection;
        readonly HashSet<ButtonControl> blockedFallbackButtons = new HashSet<ButtonControl>();
        readonly HashSet<InputControl<Vector2>> blockedFallbackVectors = new HashSet<InputControl<Vector2>>();
        bool consoleInputSuspended;
        bool externalInputSuspended;
        bool gameplayInputSuspended;
        bool gameplayClockPaused;
        /// <summary>控制台、工具窗口或外部控制器是否正在接管角色输入。</summary>
        public bool IsGameplayInputSuspended => gameplayInputSuspended;
        bool previousPlayerInput;
        int inputBoundaryFrame = -1;
        static readonly HashSet<CombatActionActor> activeActors = new HashSet<CombatActionActor>();
        readonly CombatKnockbackMotion knockback = new CombatKnockbackMotion();
        float accumulator;
        // Actors may spawn on different frames. Convert runner time to the shared gameplay clock.
        double? simulationTimeOffset;
        double SimulationTime => simulationTimeOffset.HasValue && Runner != null
            ? simulationTimeOffset.Value + Runner.InputTime : Time.timeAsDouble;
        public event Action<CombatHitResult> HitReceived;
        void OnEnable()
        {
            if (!actionSet) return;
            try
            {
                Runner = new CombatActionRunner(actionSet, initialHealth);
                using (Runner.Effects.DeferStateRules())
                {
                    Runner.Effects.SimulationHealthLocked = simulationHealthLocked;
                    Runner.Context.Self = this;
                    InitializeTargeting();
                    Runner.SetResource(resource);
                    if (suspendedHealth.HasValue) Runner.Effects.SetSimulationHealth(suspendedHealth.Value);
                    Runner.Context.Target = ResolveConditionTarget();
                    if (actionSet.inputProfile) inputAdapter = new CombatInputAdapter(actionSet.inputProfile, Runner.Inputs);
                    Runner.Started += PlayAnimation;
                    Runner.Ended += EndAnimation;
                    Runner.SampleHit += QueryHit;
                    Runner.ApplyFormPresentation = ApplyFormPresentation;
                    Runner.Motion += Move;
                    Runner.AudioCue += PlayCueAudio;
                    Runner.EffectCueStarted += QueueCueEffect;
                    Runner.EffectCueEnded += EndCueEffect;
                    activeActors.Add(this);
                    foreach (var actor in activeActors) if (actor && actor.Runner?.Current == null) actor.RefreshAutomaticTarget();
                    consoleInputSuspended = gameplayInputSuspended = false;
                    previousPlayerInput = playerInput; inputBoundaryFrame = -1;
                    RefreshGameplayInputSuspension();
                    CombatRuntimeConsole.Register(this);
                    Runner.Effects.PrimeStateRules();
                }
            }
            catch (ArgumentException exception)
            {
                string message = "战斗动作集配置错误：" + exception.Message;
                Debug.LogError(message, this);
                CombatRuntimeConsole.Report(this, CombatRuntimeDiagnosticSeverity.Error, message);
                enabled = false;
            }
        }
        void OnDisable()
        {
            knockback.Clear();
            simulationTimeOffset = null;
            activeActors.Remove(this);
            ClearTargeting();
            RestoreFormWeapon();
            if (Runner != null) Runner.ApplyFormPresentation = null;
            if (Runner != null) { Runner.Stop("角色禁用"); Runner.Inputs.Clear(); Runner.Started -= PlayAnimation; Runner.Ended -= EndAnimation; Runner.SampleHit -= QueryHit; Runner.Motion -= Move; Runner.AudioCue -= PlayCueAudio; Runner.EffectCueStarted -= QueueCueEffect; Runner.EffectCueEnded -= EndCueEffect; }
            ClearCueEffects();
            StopCueAudio();
            followingImpacts.Clear();
            impactBones = null;
            if (Runner != null) { suspendedHealth = health; Runner.Effects.Clear(); }
            animationDriver?.Dispose();
            if (locomotionController != null) locomotionController.Changed -= ReportLocomotion;
            locomotionController = null; preparedLocomotion = null;
            CombatRuntimeConsole.Unregister(this);
            animationDriver = null; pendingAnimation = null; Runner = null; accumulator = 0;
            inputAdapter?.Dispose(); inputAdapter = null;
            blockedFallbackButtons.Clear(); blockedFallbackVectors.Clear();
            fallbackDigitalDirection = default;
            consoleInputSuspended = gameplayInputSuspended = gameplayClockPaused = false; inputBoundaryFrame = -1;
        }
        void Update()
        {
            if (Runner == null) return;
            if (previousPlayerInput != playerInput)
            {
                previousPlayerInput = playerInput; inputBoundaryFrame = Time.frameCount;
                Runner.Inputs.Clear();
                RememberFallbackHeldControls();
            }
            SetConsoleInputSuspended(CombatRuntimeConsole.CapturesGameplayInput);
            RefreshGameplayInputSuspension();
            Runner.Context.Target = ResolveConditionTarget();
            // Child Animators finish their scene activation before the first Update.
            // Binding a graph from the parent OnEnable can be overwritten by that initialization.
            if (animationDriver == null)
            {
                PrepareLocomotion();
                animationDriver = new CombatAnimationDriver(animator);
                InitializeLocomotion();
                if (pendingAnimation.HasValue && Runner.Current == pendingAnimation.Value.instance) animationDriver.Play(pendingAnimation.Value);
            }
            float delta = Mathf.Min(Time.deltaTime, .25f);
            bool resumed = gameplayClockPaused;
            gameplayClockPaused = delta <= 0;
            inputAdapter?.SetNativeClockPaused(gameplayClockPaused);
            if (gameplayClockPaused) return;
            accumulator += delta;
            if (playerInput && IsDeployed)
            {
                if (inputAdapter != null) inputAdapter.CaptureNativeFrame(Runner.InputTime, Runner.InputTime + accumulator, Time.timeScale);
                else
                {
                    var keyboard = Keyboard.current;
                    var direction = fallbackDigitalDirection.Read(ReadFallbackButton(keyboard?.aKey), ReadFallbackButton(keyboard?.dKey),
                        ReadFallbackButton(keyboard?.sKey), ReadFallbackButton(keyboard?.wKey));
                    var stick = ReadFallbackVector(Gamepad.current?.leftStick);
                    if (stick.sqrMagnitude > direction.sqrMagnitude) direction = stick;
                    Runner.Inputs.SetDirection(gameplayInputSuspended ? Vector2.zero : direction);
                    Capture(Mouse.current?.leftButton, "attack", resumed);
                    Capture(Mouse.current?.rightButton, "guard", resumed);
                    Capture(keyboard?.spaceKey, "dodge", resumed);
                    Capture(keyboard?.leftShiftKey, "sprint", resumed);
                }
            }
            const float step = 1f / 60;
            while (accumulator >= step)
            {
                if (!IsDeployed)
                {
                    Runner.TickBackground(step);
                    accumulator -= step;
                    continue;
                }
                double stepStart = Time.timeAsDouble - accumulator;
                if (health <= 0) knockback.Clear();
                else
                {
                    Vector3 displacement = knockback.Advance(stepStart, stepStart + step, Runner.FreezeRemaining);
                    if (displacement.sqrMagnitude > 0) ApplyKnockback(displacement);
                    if (Runner == null) break;
                }
                if (playerInput) inputAdapter?.ReplayNativeThrough(Runner.InputTime + step);
                RefreshAutomaticTarget();
                animationAdvancedDelta = 0;
                bool actionAtStepStart = Runner.Current != null;
                simulationTimeOffset = stepStart - Runner.InputTime;
                try { Runner.Tick(step); }
                finally { simulationTimeOffset = null; }
                if (health <= 0)
                {
                    knockback.Clear();
                    Runner?.Stop("生命耗尽");
                }
                if (Runner == null || animationDriver == null) break;
                float animationRemainder = Mathf.Max(0, Runner.LastActionDelta - animationAdvancedDelta);
                if (!animationDriver.EvaluateDeath(Runner, animationRemainder))
                {
                    if (Runner.Current != null)
                    {
                        // Motion advances only time actually consumed by an action. A newly entered
                        // action must not inherit idle time or the unused remainder of its predecessor.
                        animationDriver.Evaluate(0, Runner.Current);
                        animationDriver.AdvanceControllerClock(animationRemainder);
                    }
                    else animationDriver.Evaluate(animationRemainder);
                }
                TickLocomotion(animationRemainder, actionAtStepStart);
                UpdateCueEffects(); accumulator -= step;
            }
            if (Runner != null) resource = Runner.Resource;
        }
        void PlayAnimation(CombatActionStart start) { locomotionController?.ActionStarted(); BeginTracking(start.instance); pendingAnimation = start; animationDriver?.Play(start); }
        void EndAnimation(CombatActionInstance instance, string reason)
        {
            bool movementTransitionStarted = false;
            if (Runner?.Current == null)
            {
                if (instance.InterruptedByMovement) movementTransitionStarted = locomotionController?.ActionMovementInterrupted(instance) == true;
                else locomotionController?.ActionEnded(instance.Definition.id, reason);
            }
            if (pendingAnimation?.instance == instance) pendingAnimation = null;
            if (!movementTransitionStarted) animationDriver?.End(instance, reason);
            ClearCueEffects(instance);
        }
        public bool TryGetAttribute(string key, out float value)
        {
            if (key == "health") { value = health; return true; }
            if (key == "resource") { value = Runner != null ? Runner.Resource : resource; return true; }
            return Effects != null && Effects.TryGetAttribute(key, out value) || ConditionValues.TryGetAttribute(key, out value);
        }
        public bool HasTag(string key) => Effects?.HasTag(key) == true || ConditionValues.HasTag(key);
        public void SetConditionTarget(ICombatConditionSource target)
        {
            conditionTarget = target;
            exactConditionTarget = target != null;
            if (Runner != null) Runner.Context.Target = ResolveConditionTarget();
        }
        internal void BindEnemyTargetDriver(CombatEnemyActor driver)
        {
            enemyTargetDriver = driver;
            if (Runner != null) Runner.Context.Target = ResolveConditionTarget();
        }
        internal void ReleaseEnemyTargetDriver(CombatEnemyActor driver)
        {
            if (enemyTargetDriver == driver) BindEnemyTargetDriver(null);
        }
        internal ConditionTargetBinding CaptureConditionTargetBinding() => new ConditionTargetBinding(conditionTarget, exactConditionTarget);
        internal void RestoreConditionTargetBinding(ConditionTargetBinding binding)
        {
            conditionTarget = binding.target; exactConditionTarget = binding.exact;
            if (Runner != null) Runner.Context.Target = ResolveConditionTarget();
        }
        internal void SetOpportunityTarget(ICombatConditionSource target)
        {
            // A captured null means this opportunity has no target; automatic selection must not substitute one.
            conditionTarget = target; exactConditionTarget = true;
            if (Runner != null) Runner.Context.Target = ResolveConditionTarget();
        }
        internal void SetTeamDeployment(CombatTeamController owner, bool deployed, bool controlled)
        {
            if (!owner || teamOwner && teamOwner != owner) return;
            teamOwner = owner;
            if (IsDeployed != deployed)
            {
                IsDeployed = deployed;
                if (!deployed)
                {
                    knockback.Clear();
                    teamRendererStates.Clear(); teamColliderStates.Clear();
                    foreach (var renderer in GetComponentsInChildren<Renderer>(true))
                        if (renderer.GetComponentInParent<CombatActionActor>() == this)
                        { teamRendererStates.Add(renderer, renderer.enabled); renderer.enabled = false; }
                    foreach (var collider in GetComponentsInChildren<Collider>(true))
                        if (collider.GetComponentInParent<CombatActionActor>() == this)
                        { teamColliderStates.Add(collider, collider.enabled); collider.enabled = false; }
                }
                else RestoreTeamVisibility();
            }
            SetTeamControl(controlled && deployed);
        }
        internal void ReleaseTeamDeployment(CombatTeamController owner, bool originalInput)
        {
            if (teamOwner != owner) return;
            teamOwner = null; IsDeployed = true; RestoreTeamVisibility(); SetTeamControl(originalInput);
        }
        void RestoreTeamVisibility()
        {
            foreach (var pair in teamRendererStates) if (pair.Key) pair.Key.enabled = pair.Value;
            foreach (var pair in teamColliderStates) if (pair.Key) pair.Key.enabled = pair.Value;
            teamRendererStates.Clear(); teamColliderStates.Clear();
        }
        void SetTeamControl(bool controlled)
        {
            // The boundary is immediate, even when a switch occurs inside another actor's Update.
            playerInput = previousPlayerInput = controlled;
            locomotionController?.Suspend();
            Runner?.Inputs.Clear(); inputAdapter?.SetSuspended(true, true);
            inputBoundaryFrame = Time.frameCount; RememberFallbackHeldControls(); RefreshGameplayInputSuspension();
        }
        bool CombatOpponent(CombatActionActor other) => !Team || other.Team != Team;
        ICombatConditionSource ResolveConditionTarget()
            => TryResolveBoundTarget(out var target) ? target :
                targetingAvailable && ValidCombatTarget(selectedCombatTarget) ? selectedCombatTarget : null;
        /// <summary>供控制台同步通知；输入隔离不暂停执行器、动画或敌人行为。</summary>
        public void SetConsoleInputSuspended(bool suspended)
        {
            if (consoleInputSuspended == suspended) return;
            consoleInputSuspended = suspended;
            // 关闭控制台的本帧仍归 UI，避免 Escape、回车或点击事件重新进入战斗。
            inputBoundaryFrame = Time.frameCount;
            RememberFallbackHeldControls();
            RefreshGameplayInputSuspension();
        }
        /// <summary>为试打窗口等输入宿主隔离原生输入；不暂停动作、动画、Buff 或 AI。</summary>
        public void SetExternalInputSuspended(bool suspended)
        {
            if (externalInputSuspended == suspended) return;
            externalInputSuspended = suspended;
            inputBoundaryFrame = Time.frameCount;
            Runner?.Inputs.Clear();
            RememberFallbackHeldControls();
            RefreshGameplayInputSuspension();
        }
        void RefreshGameplayInputSuspension()
        {
            bool nativeSuspended = consoleInputSuspended || externalInputSuspended || !playerInput || !IsDeployed;
            // 原生回调早于 Update；在关闭时立即恢复适配器，让下一帧新按下能够正常入队。
            inputAdapter?.SetSuspended(nativeSuspended, true);
            bool suspended = nativeSuspended || inputBoundaryFrame == Time.frameCount;
            if (gameplayInputSuspended == suspended) return;
            gameplayInputSuspended = suspended;
            if (inputAdapter == null) Runner?.Inputs.Clear();
            if (suspended) RememberFallbackHeldControls();
        }
        void RememberFallbackHeldControls()
        {
            fallbackDigitalDirection = default;
            var keyboard = Keyboard.current;
            RememberFallbackButton(Mouse.current?.leftButton); RememberFallbackButton(Mouse.current?.rightButton);
            RememberFallbackButton(keyboard?.spaceKey); RememberFallbackButton(keyboard?.wKey);
            RememberFallbackButton(keyboard?.aKey); RememberFallbackButton(keyboard?.sKey); RememberFallbackButton(keyboard?.dKey);
            RememberFallbackButton(keyboard?.leftShiftKey);
            var stick = Gamepad.current?.leftStick;
            if (stick != null)
            {
                if (stick.ReadValue().sqrMagnitude > .04f) blockedFallbackVectors.Add(stick);
                else blockedFallbackVectors.Remove(stick);
            }
        }
        void RememberFallbackButton(ButtonControl button)
        {
            if (button == null) return;
            if (button.isPressed) blockedFallbackButtons.Add(button);
            else blockedFallbackButtons.Remove(button);
        }
        bool ReadFallbackButton(ButtonControl button)
        {
            if (button == null) return false;
            if (!button.isPressed) { blockedFallbackButtons.Remove(button); return false; }
            if (gameplayInputSuspended) blockedFallbackButtons.Add(button);
            return !blockedFallbackButtons.Contains(button);
        }
        Vector2 ReadFallbackVector(InputControl<Vector2> control)
        {
            if (control == null) return Vector2.zero;
            var value = control.ReadValue();
            if (value.sqrMagnitude <= .04f) blockedFallbackVectors.Remove(control);
            else if (gameplayInputSuspended) blockedFallbackVectors.Add(control);
            return blockedFallbackVectors.Contains(control) ? Vector2.zero : value;
        }
        void Capture(ButtonControl button, string key, bool resumed)
        {
            if (button == null) return;
            if (gameplayInputSuspended) { RememberFallbackButton(button); return; }
            if (blockedFallbackButtons.Contains(button))
            {
                if (!button.isPressed) blockedFallbackButtons.Remove(button);
                return;
            }
            if (resumed ? button.isPressed : button.wasPressedThisFrame) Runner.Inputs.Press(key, Runner.InputTime);
            if (resumed ? !button.isPressed : button.wasReleasedThisFrame) Runner.Inputs.Release(key, Runner.InputTime);
        }
        void Move(CombatActionInstance instance, Vector3 delta, float turn)
        {
            if (!IsDeployed) return;
            impactMotion.BeforeMotion(instance, Runner.MotionSampleStart, transform, animator);
            Vector3 world = transform.TransformDirection(delta);
            ApplyTargetTracking(instance, ref world, ref turn);
            var controller = GetComponent<CharacterController>();
            if (controller && controller.enabled) controller.Move(world); else transform.position += world;
            transform.Rotate(0, turn, 0, Space.Self);
            if (animationDriver != null)
            {
                float seconds = Runner.MotionSampleDelta;
                animationAdvancedDelta += seconds;
                animationDriver.Evaluate(seconds, instance);
            }
        }
        public void Receive(CombatHitResult result) => Receive(result, null, -result.normal, null, SimulationTime);
        bool Receive(CombatHitResult result, CombatActionRunner sourceRunner, Vector3 knockbackDirection, Action afterDamage,
            double contactTime)
        {
            if (!IsDeployed) return false;
            var victimRunner = Runner;
            if (!CombatHitResolver.Commit(result, sourceRunner, victimRunner, knockbackDirection, afterDamage,
                displacement => knockback.Apply(result, displacement, contactTime, ApplyKnockback))) return false;
            if (health <= 0) knockback.Clear();
            LastHit = result;
            victimRunner.EnemyBrain?.NotifyContact(result, false);
            sourceRunner?.EnemyBrain?.NotifyContact(result, true);
            victimRunner.Log("受击：" + CombatText.Outcome(result.outcome) + "，来源动作 " + result.attackSerial);
            HitReceived?.Invoke(result);
            return true;
        }
        void ApplyKnockback(Vector3 displacement)
        {
            var controller = GetComponent<CharacterController>();
            if (controller && controller.enabled) controller.Move(displacement); else transform.position += displacement;
        }
        void ApplyFeedback(CombatActionActor victim, CombatHitResult result, CombatImpactPlacement placement,
            CombatActionRunner sourceRunner, CombatActionInstance instance)
        {
            var profile = result.feedback;
            if (profile == null)
            {
                if (PresentationDiagnosticsEnabled(sourceRunner))
                    sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, result.windowId,
                        "本次接触未配置打击反馈：" + CombatText.Outcome(result.outcome) + "；未播放镜头震动、命中特效或音效。");
                return;
            }
            bool needsShake = profile.shakeDuration > 0 && profile.shakeAmplitude != 0;
            if (feedbackCamera)
            {
                feedbackCamera.Play(profile);
                if (needsShake && PresentationDiagnosticsEnabled(sourceRunner))
                    sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, result.windowId,
                        (feedbackCamera.isActiveAndEnabled ? "命中镜头震动已启动：" : "命中镜头震动未生效，镜头震动组件未启用：") +
                        "时长 " + profile.shakeDuration.ToString("F3") + " 秒；幅度 " + profile.shakeAmplitude.ToString("F3") + "。",
                        feedbackCamera.isActiveAndEnabled ? CombatRuntimeDiagnosticSeverity.Information : CombatRuntimeDiagnosticSeverity.Warning);
            }
            else if (needsShake && PresentationDiagnosticsEnabled(sourceRunner))
                sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, result.windowId,
                    "命中镜头震动未生效：打击反馈已配置震动，但角色未绑定镜头震动组件。", CombatRuntimeDiagnosticSeverity.Warning);
            Spawn(profile.impactPrefab, victim, placement, result, sourceRunner, instance, "命中特效", result.impactAngle);
            if (CombatHitResolver.IsConfirmedHit(result.outcome)) Spawn(profile.bloodPrefab, victim, placement, result, sourceRunner, instance, "血效");
            else if (profile.bloodPrefab && PresentationDiagnosticsEnabled(sourceRunner))
                sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, result.windowId,
                    "本次未生成血效：" + CombatText.Outcome(result.outcome) + "；血效仅在确认命中或破防时生成。");
            if (profile.sound)
            {
                AudioSource.PlayClipAtPoint(profile.sound, result.point, profile.volume);
                if (PresentationDiagnosticsEnabled(sourceRunner))
                    sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, result.windowId,
                        "命中音效已提交播放：资源「" + profile.sound.name + "」；音量 " + profile.volume.ToString("F3") +
                        "；位置 " + result.point + "；受击角色「" + (victim ? victim.name : "已销毁") + "」。");
            }
        }
        void Spawn(GameObject prefab, CombatActionActor victim, CombatImpactPlacement placement, CombatHitResult result,
            CombatActionRunner sourceRunner, CombatActionInstance instance, string effectKind, float? impactAngle = null)
        {
            if (!prefab) return;
            var profile = result.feedback;
            var effect = Instantiate(prefab, placement.Position, placement.rotation);
            if (effect && victim && victim.isActiveAndEnabled && placement.anchor)
                victim.followingImpacts.Add((effect.transform, placement));
            CombatImpactSlash.Apply(effect, impactAngle);
            Destroy(effect, Mathf.Max(.01f, profile.effectLifetime));
            if (effect && PresentationDiagnosticsEnabled(sourceRunner))
                sourceRunner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Feedback, instance, result.windowId,
                    effectKind + "实例已生成：资源「" + prefab.name + "」；位置 " + effect.transform.position +
                    "；已安排在 " + Mathf.Max(.01f, profile.effectLifetime).ToString("F3") + " 秒后销毁。");
        }
        void OnDrawGizmosSelected()
        {
            if (Runner?.Current == null) return;
            foreach (var window in Runner.Current.Definition.windows)
                if (window.kind == CombatWindowKind.Hit && Runner.Current.Time >= window.start && Runner.Current.Time < window.end)
                { if (CombatHitGeometry.TryResolve(transform, animator, window, out var pose, out _)) DrawHitGizmo(pose); }
        }
    }
    public static class CombatText
    {
        public static readonly CombatWindowKind[] WindowKinds = { CombatWindowKind.Hit, CombatWindowKind.Block, CombatWindowKind.Parry, CombatWindowKind.PerfectDodge, CombatWindowKind.SuperArmor };
        public static readonly string[] WindowNames = { "命中", "格挡", "弹反", "完美闪避", "霸体" };
        public static string WindowName(CombatWindowKind kind)
        {
            int index = Array.IndexOf(WindowKinds, kind);
            return index >= 0 ? WindowNames[index] : "未知";
        }
        public const string AutomaticTransitionName = "自动跳转";
        public static readonly string[] GestureNames = { "短按", "长按", "松开", AutomaticTransitionName, "按下" };
        public static string Outcome(HitOutcome outcome)
        {
            switch (outcome)
            {
                case HitOutcome.Hit: return "命中";
                case HitOutcome.Blocked: return "格挡成功";
                case HitOutcome.Parried: return "弹反成功";
                case HitOutcome.Dodged: return "闪避成功";
                case HitOutcome.PerfectDodged: return "完美闪避成功";
                case HitOutcome.GuardBroken: return "格挡被击破";
                default: return "未知命中结果";
            }
        }
    }
}
