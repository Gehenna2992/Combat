using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace CombatEditor
{
    /// <summary>模拟与正式场景共用的镜头。独立求解 Cinemachine 状态，不参与其他 Brain 的镜头仲裁。</summary>
    [DefaultExecutionOrder(10000)]
    [AddComponentMenu("战斗编辑器/第三人称镜头")]
    public sealed partial class CombatCameraController : MonoBehaviour
    {
        public Camera outputCamera;
        public CombatActionActor target;
        public CombatCameraProfile profile;
        public bool cameraRelativeMovement = true;
        public bool readHardwareInput = true;
        public bool manageCursor = true;
        public bool FreeObserve { get; private set; }
        public Transform LockTarget { get; private set; }
        public float Distance => distance;
        public float Yaw => yaw;
        public float Pitch => pitch;
        public CombatCameraProfile EffectiveProfile => profile ? profile : target ? target.actionSet?.cameraProfile : null;
        public string ProfileName => EffectiveProfile ? EffectiveProfile.displayName : "默认第三人称镜头";
        CinemachineCamera virtualCamera;
        CinemachineThirdPersonFollow follow;
        Transform pivot;
        GameObject rig;
        CombatCameraProfile defaults;
        CombatCameraProfile runtimeSettings, sourceSettings;
        CombatActionActor boundTarget;
        Transform previousMovementReference, assignedMovementReference;
        CombatInputProfile boundInput;
        InputAction look, zoom, lookButton, up, down, forward, backward, left, right;
        float yaw, pitch = 22, distance = 5.5f, sinceLook;
        bool initialized, inputEnabled = true, snap = true, blockedLook, wasAllowed;
        bool applicationFocused = true, cursorReleased, ownsCursor, externalMouseLook;
        CursorLockMode previousCursorLock;
        bool previousCursorVisible;
        Vector2 pendingMouseLook;
        CombatCameraInputBinding inputBinding;
        Vector3 freePosition;
        readonly CombatCameraObstacleAvoidance obstacles = new CombatCameraObstacleAvoidance();
        CombatCameraProfile Settings => runtimeSettings ? runtimeSettings : defaults;

        void OnEnable()
        {
            if (!Application.isPlaying) return;
            CombatRuntimeConsole.VisibilityChanged += OnConsoleVisibilityChanged;
            if (!outputCamera) outputCamera = GetComponent<Camera>();
            defaults = ScriptableObject.CreateInstance<CombatCameraProfile>(); defaults.hideFlags = HideFlags.HideAndDontSave;
            // Keep this virtual camera disabled so a scene's existing Brain cannot select it.
            // Its pipeline is evaluated explicitly after character motion has completed.
            rig = new GameObject("战斗镜头运行节点") { hideFlags = HideFlags.DontSave };
            SceneManager.MoveGameObjectToScene(rig, gameObject.scene);
            pivot = new GameObject("镜头跟随锚点").transform; pivot.SetParent(rig.transform, false);
            virtualCamera = rig.AddComponent<CinemachineCamera>(); virtualCamera.enabled = false;
            follow = rig.AddComponent<CinemachineThirdPersonFollow>(); virtualCamera.Follow = pivot;
            BindTarget(); ResetView();
        }

        void BindTarget()
        {
            ReleaseMovementReference();
            if (target && boundTarget != target) RebaseShotAnchor(target.transform.position);
            boundTarget = target ? target : null;
            if (!boundTarget) { ClearShot(); ReleaseCursor(); pendingMouseLook = Vector2.zero; }
            previousMovementReference = target ? target.movementReference : null;
            if (target && outputCamera && cameraRelativeMovement)
                target.movementReference = assignedMovementReference = shownShotPose.HasValue ? pivot : outputCamera.transform;
            BindInput(); snap = true;
        }

        void BindInput()
        {
            DisposeInput(); boundInput = target ? target.actionSet?.inputProfile : null;
            var binding = inputBinding = boundInput?.camera?.Copy() ?? new CombatCameraInputBinding();
            var direction = boundInput?.direction ?? new CombatDirectionBinding();
            try
            {
                look = Action(binding.lookPath, InputActionType.Value, "Vector2");
                zoom = Action(binding.zoomPath, InputActionType.Value, "Vector2");
                lookButton = Action(binding.lookButtonPath, InputActionType.Button, "Button");
                up = Action(binding.freeUpPath, InputActionType.Button, "Button"); down = Action(binding.freeDownPath, InputActionType.Button, "Button");
                if (direction.useKeyboard)
                {
                    forward = Action(direction.forwardPath, InputActionType.Button, "Button"); backward = Action(direction.backwardPath, InputActionType.Button, "Button");
                    left = Action(direction.leftPath, InputActionType.Button, "Button"); right = Action(direction.rightPath, InputActionType.Button, "Button");
                }
                blockedLook = lookButton?.IsPressed() == true; wasAllowed = false;
            }
            catch (System.Exception exception)
            { DisposeInput(); CombatRuntimeConsole.Report(target, CombatRuntimeDiagnosticSeverity.Warning, "镜头输入未启用，请检查输入配置中的镜头控件路径：" + exception.Message); }
        }

        static InputAction Action(string path, InputActionType type, string layout)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            var action = new InputAction("战斗镜头", type, path, expectedControlType: layout);
            try { action.Enable(); return action; } catch { action.Dispose(); throw; }
        }
        void DisposeInput()
        {
            foreach (var action in new[] { look, zoom, lookButton, up, down, forward, backward, left, right }) action?.Dispose();
            look = zoom = lookButton = up = down = forward = backward = left = right = null;
        }

        public void SetInputEnabled(bool enabled)
        {
            if (inputEnabled == enabled) return;
            inputEnabled = enabled; blockedLook = lookButton?.IsPressed() == true; wasAllowed = false;
            pendingMouseLook = Vector2.zero;
            if (enabled) cursorReleased = false;
            else ReleaseCursor();
        }
        /// <summary>外部视口接管鼠标位移与焦点，通过 SetInputEnabled 管理输入，避免依赖隐藏 GameView 的焦点。</summary>
        public void SetExternalMouseLook(bool enabled)
        {
            if (externalMouseLook == enabled) return;
            externalMouseLook = enabled; pendingMouseLook = Vector2.zero; wasAllowed = false;
            // EditorWindow capture belongs to its owner. A GameView cursor lock here
            // would constrain that owner's pointer and prevent relative mouse wrapping.
            if (enabled) ReleaseCursor();
        }
        public void QueueMouseLook(Vector2 delta)
        { if (externalMouseLook && inputEnabled && CombatValidation.Finite(delta.x) && CombatValidation.Finite(delta.y)) pendingMouseLook += delta; }

        bool DirectMouseLook => !FreeObserve && inputBinding?.holdToLook != true &&
            string.Equals(inputBinding?.lookPath, "<Mouse>/delta", System.StringComparison.OrdinalIgnoreCase);
        public bool WantsMouseCapture => inputEnabled && readHardwareInput && !CombatRuntimeConsole.CapturesGameplayInput &&
            string.Equals(inputBinding?.lookPath, "<Mouse>/delta", System.StringComparison.OrdinalIgnoreCase) &&
            (DirectMouseLook || lookButton?.IsPressed() == true && !blockedLook);
        void OnConsoleVisibilityChanged()
        {
            wasAllowed = false; pendingMouseLook = Vector2.zero;
            // Release before Console saves its cursor state, so closing it cannot restore a stale lock.
            if (CombatRuntimeConsole.CapturesGameplayInput) ReleaseCursor();
        }
        void OnApplicationFocus(bool focused)
        {
            applicationFocused = focused;
            // An external viewport manages focus through SetInputEnabled. Hidden GameView
            // focus notifications must not discard its current mouse movement.
            if (externalMouseLook) return;
            wasAllowed = false; pendingMouseLook = Vector2.zero;
            if (!focused) { cursorReleased = true; ReleaseCursor(); }
        }
        void CaptureCursor()
        {
            if (ownsCursor) return;
            previousCursorLock = Cursor.lockState; previousCursorVisible = Cursor.visible; ownsCursor = true;
            Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
        }
        void ReleaseCursor()
        {
            if (!ownsCursor) return;
            ownsCursor = false; Cursor.lockState = previousCursorLock; Cursor.visible = previousCursorVisible;
        }
        public void SetTarget(CombatActionActor actor, bool resetView = true)
        {
            target = actor;
            if (!Application.isPlaying || !rig) return;
            if (resetView && boundTarget != actor) ClearShot();
            BindTarget();
            if (resetView) ResetView();
        }
        public void SetLockTarget(Transform value) { LockTarget = value; sinceLook = 0; }
        public void SetFreeObserve(bool value)
        {
            if (FreeObserve == value) return;
            FreeObserve = value; LockTarget = null;
            ClearShot();
            wasAllowed = false; pendingMouseLook = Vector2.zero; blockedLook = lookButton?.IsPressed() == true;
            ReleaseCursor();
            if (outputCamera)
            {
                outputCamera.GetComponent<CombatCameraShake>()?.RestoreBasePose();
                freePosition = outputCamera.transform.position;
            }
            snap = true; Evaluate(0);
        }
        public void SetDistance(float value)
        { if (Settings && CombatValidation.Finite(value)) { distance = Mathf.Clamp(value, Settings.minDistance, Settings.maxDistance); Evaluate(0); } }
        public void ResetView()
        {
            ReloadSettings();
            if (!Settings) return;
            FreeObserve = false; LockTarget = null;
            distance = Settings.distance; pitch = Settings.initialPitch; yaw = target ? target.transform.eulerAngles.y : 0;
            sinceLook = 0; snap = true; initialized = true;
            if (virtualCamera && outputCamera && target) Evaluate(0);
        }
        public void SnapToTarget() { snap = true; if (virtualCamera && target) Evaluate(0); }

        void ReloadSettings()
        {
            sourceSettings = EffectiveProfile;
            if (runtimeSettings) Destroy(runtimeSettings);
            runtimeSettings = Instantiate(sourceSettings ? sourceSettings : defaults);
            runtimeSettings.hideFlags = HideFlags.HideAndDontSave;
            var errors = runtimeSettings.Validate();
            if (errors.Count > 0)
            {
                CombatRuntimeConsole.Report(target, CombatRuntimeDiagnosticSeverity.Warning, "镜头配置无效，已使用默认镜头：" + string.Join("；", errors));
                Destroy(runtimeSettings); runtimeSettings = Instantiate(defaults); runtimeSettings.hideFlags = HideFlags.HideAndDontSave;
            }
            if (rig) BindInput();
        }

        void ReleaseMovementReference()
        {
            if (boundTarget && assignedMovementReference && boundTarget.movementReference == assignedMovementReference)
                boundTarget.movementReference = previousMovementReference;
            assignedMovementReference = null;
        }

        void UpdateMovementReference(bool shotApplied)
        {
            if (!boundTarget || !assignedMovementReference || boundTarget.movementReference != assignedMovementReference) return;
            // A front-facing shot must not invert camera-relative WASD or directional targeting.
            var reference = shotApplied ? pivot : outputCamera.transform;
            if (assignedMovementReference != reference)
                boundTarget.movementReference = assignedMovementReference = reference;
        }

        public void ApplyLook(Vector2 delta, float scrollSteps)
        {
            var settings = Settings;
            if (!settings || ShotControlsView || !CombatValidation.Finite(delta.x) || !CombatValidation.Finite(delta.y) || !CombatValidation.Finite(scrollSteps)) return;
            yaw = Mathf.Repeat(yaw + delta.x * settings.horizontalSensitivity, 360);
            pitch = Mathf.Clamp(pitch + delta.y * settings.verticalSensitivity * (settings.invertVertical ? 1 : -1), settings.minPitch, settings.maxPitch);
            if (delta.sqrMagnitude > 0) sinceLook = 0;
            if (FreeObserve) freePosition += Quaternion.Euler(pitch, yaw, 0) * Vector3.forward * scrollSteps * settings.zoomPerStep;
            else SetDistance(distance - scrollSteps * settings.zoomPerStep);
        }

        void LateUpdate()
        {
            if (!virtualCamera || !outputCamera) return;
            if (!target)
            {
                if (!ReferenceEquals(boundTarget, null)) BindTarget();
                return;
            }
            if (boundTarget != target) BindTarget();
            else if (boundInput != target.actionSet?.inputProfile) BindInput();
            if (sourceSettings != EffectiveProfile) ResetView();
            float delta = Mathf.Min(Time.unscaledDeltaTime, .1f);
            // An EditorWindow can own the simulation while Unity reports the hidden
            // GameView as unfocused. Its owner supplies the focus gate with SetInputEnabled.
            bool allow = inputEnabled && (externalMouseLook || applicationFocused) && !CombatRuntimeConsole.CapturesGameplayInput;
            if (manageCursor && !externalMouseLook && readHardwareInput && DirectMouseLook)
            {
                if (allow && wasAllowed && Keyboard.current?.escapeKey.wasPressedThisFrame == true) cursorReleased = true;
                else if (allow && cursorReleased && Mouse.current?.leftButton.wasPressedThisFrame == true) cursorReleased = false;
                allow &= !cursorReleased;
                if (allow) CaptureCursor(); else ReleaseCursor();
            }
            else ReleaseCursor();
            bool resumed = allow && !wasAllowed;
            if (!allow || !wasAllowed) blockedLook |= lookButton?.IsPressed() == true;
            wasAllowed = allow;
            if (lookButton?.IsPressed() != true) blockedLook = false;
            if (allow && readHardwareInput)
            {
                bool looking = !FreeObserve && !inputBinding.holdToLook || lookButton?.IsPressed() == true && !blockedLook;
                bool viewportDelta = externalMouseLook && string.Equals(inputBinding.lookPath, "<Mouse>/delta", System.StringComparison.OrdinalIgnoreCase);
                Vector2 lookDelta = viewportDelta ? pendingMouseLook : look != null ? look.ReadValue<Vector2>() : Vector2.zero;
                // Game View 直接读取 <Mouse>/delta 时，Y 轴与编辑器视口（-delta.y）保持一致，
                // 使“反转纵轴”在工作台视口与直接 Play 下作用方向相同。
                if (!viewportDelta && string.Equals(inputBinding.lookPath, "<Mouse>/delta", System.StringComparison.OrdinalIgnoreCase))
                    lookDelta.y = -lookDelta.y;
                // SetInputEnabled clears queued movement, so an external viewport's new
                // events are valid even on its first frame. Only hardware can retain old delta.
                ApplyLook(looking && (!resumed || viewportDelta) ? lookDelta : Vector2.zero, !resumed && zoom != null ? zoom.ReadValue<Vector2>().y / 120f : 0);
                if (FreeObserve && looking)
                {
                    float Held(InputAction action) => action?.IsPressed() == true ? 1 : 0;
                    var input = Vector3.ClampMagnitude(new Vector3(Held(right) - Held(left), Held(up) - Held(down), Held(forward) - Held(backward)), 1);
                    freePosition += Quaternion.Euler(pitch, yaw, 0) * input * Settings.freeMoveSpeed * delta;
                }
            }
            pendingMouseLook = Vector2.zero;
            if (!ShotControlsView) sinceLook += delta;
            Evaluate(delta, Time.deltaTime);
        }

        public void Evaluate(float delta) => Evaluate(delta, 0);

        void Evaluate(float delta, float shotDelta)
        {
            if (!virtualCamera || !outputCamera || !target || !Settings) return;
            if (!initialized) ResetView();
            var settings = Settings;
            delta = CombatValidation.Finite(delta) ? Mathf.Clamp(delta, 0, .1f) : 0;
            pitch = Mathf.Clamp(pitch, settings.minPitch, settings.maxPitch);
            distance = Mathf.Clamp(distance, settings.minDistance, settings.maxDistance);
            var action = FreeObserve ? null : target.Runner?.Current;
            var shot = FindShot(action);
            bool useShot = shot != null || shownShotPose.HasValue;
            Vector3 anchor = target.transform.position + Vector3.up * settings.targetHeight;
            float actualDistance = distance;
            if (LockTarget && !FreeObserve)
            {
                Vector3 enemy = LockTarget.position + Vector3.up * settings.targetHeight;
                Vector3 direction = enemy - anchor; direction.y = 0;
                if (!useShot && direction.sqrMagnitude > .001f) yaw = Mathf.MoveTowardsAngle(yaw, Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg, settings.lockTurnSpeed * delta);
                anchor = Vector3.Lerp(anchor, enemy, settings.lockTargetWeight);
                float tangent = Mathf.Tan(settings.fieldOfView * .5f * Mathf.Deg2Rad) * Mathf.Min(1, Mathf.Max(.1f, outputCamera.aspect));
                float span = direction.magnitude * Mathf.Max(settings.lockTargetWeight, 1 - settings.lockTargetWeight);
                actualDistance = Mathf.Clamp(Mathf.Max(distance, span / tangent), settings.minDistance, settings.maxDistance);
            }
            else if (settings.autoRecenter && !FreeObserve && !useShot && sinceLook >= settings.recenterDelay && target.Runner?.Inputs.DirectionVector.sqrMagnitude > .01f)
                yaw = Mathf.MoveTowardsAngle(yaw, target.transform.eulerAngles.y, settings.recenterSpeed * delta);
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0);
            Vector3 position;
            if (FreeObserve) position = freePosition;
            else
            {
                pivot.SetPositionAndRotation(anchor, rotation);
                follow.ShoulderOffset = Vector3.right * settings.shoulderOffset; follow.VerticalArmLength = 0; follow.CameraSide = 1;
                follow.CameraDistance = actualDistance; follow.Damping = Vector3.one * settings.followDamping;
                // Cinemachine's Tag filter cannot exclude an arbitrary followed character.
                // Keep its follow/damping pipeline, then solve both rig arms with ownership filtering.
                follow.AvoidObstacles = new CinemachineThirdPersonFollow.ObstacleSettings { Enabled = false };
                virtualCamera.Lens.FieldOfView = settings.fieldOfView;
                virtualCamera.InternalUpdateCameraState(Vector3.up, snap ? -1 : delta);
                position = virtualCamera.State.GetFinalPosition(); rotation = virtualCamera.State.GetFinalOrientation();
                follow.GetRigPositions(out var root, out _, out var hand);
                position = obstacles.Resolve(root, hand, position, target, settings, snap ? -1 : delta);
            }
            var pose = new CameraPose(position, rotation, settings.fieldOfView);
            if (!FreeObserve) pose = EvaluateShot(pose, action, shot, shotDelta);
            if (shownShotPose.HasValue)
                pose = ResolveShotObstruction(pose, target.transform.position + Vector3.up * settings.targetHeight);
            UpdateMovementReference(shownShotPose.HasValue);
            var shake = outputCamera.GetComponent<CombatCameraShake>();
            if (shake) shake.SetBasePose(pose.Position, pose.Rotation);
            else outputCamera.transform.SetPositionAndRotation(pose.Position, pose.Rotation);
            outputCamera.fieldOfView = pose.FieldOfView;
            snap = false;
        }

        void OnDisable()
        {
            CombatRuntimeConsole.VisibilityChanged -= OnConsoleVisibilityChanged;
            ReleaseCursor(); wasAllowed = false; pendingMouseLook = Vector2.zero;
            DisposeInput();
            ReleaseMovementReference();
            ClearShot();
            boundTarget = null;
            if (rig) Destroy(rig); if (defaults) Destroy(defaults); if (runtimeSettings) Destroy(runtimeSettings);
            rig = null; virtualCamera = null; follow = null; defaults = runtimeSettings = sourceSettings = null; initialized = false;
        }
    }
}
