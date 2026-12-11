using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    /// <summary>临时 Play 试打场景的运行宿主。所有操作作用于真实角色，不写回任何战斗资产。</summary>
    [DefaultExecutionOrder(-9000)]
    [AddComponentMenu("")]
    public sealed class CombatSimulationHost : MonoBehaviour
    {
        public CombatActionSet playerSet;
        public GameObject playerPrefab;
        public CombatEnemyDefinition initialEnemy;
        public GameObject enemyPrefab;
        public float targetDistance = 2;
        public float lightIntensity = 1;
        public bool useBasicMovement = true;
        public float movementSpeed = 4;
        public string movementSpeedParameter = "Speed";
        public static CombatSimulationHost Active { get; private set; }
        public CombatActionActor Player { get; private set; }
        public Camera ViewCamera { get; private set; }
        public CombatCameraController CameraController { get; private set; }
        public IReadOnlyList<CombatActionActor> Enemies => enemies;
        public bool GameplayInputEnabled => gameplayInputEnabled;
        public float LightIntensity => currentLightIntensity;
        readonly List<CombatActionActor> enemies = new List<CombatActionActor>();
        readonly List<GameObject> generated = new List<GameObject>();
        readonly List<Material> materials = new List<Material>();
        readonly Dictionary<Color, Material> materialCache = new Dictionary<Color, Material>();
        readonly Dictionary<CombatActionActor, GameObject> roots = new Dictionary<CombatActionActor, GameObject>();
        readonly Dictionary<CombatActionActor, TargetMotion> targetMotions = new Dictionary<CombatActionActor, TargetMotion>();
        sealed class TargetMotion
        {
            public Vector3 origin, offset, velocity;
        }
        bool gameplayInputEnabled, basicMovement;
        int enemyNumber;
        Light mainLight, fillLight;
        float initialLightIntensity = 1, currentLightIntensity = 1;
        float initialTargetDistance = 2;
        CombatStageLighting.Environment lightingEnvironment;
        CombatRuntimeConsole hostedConsole;
        bool previousConsolePresentation;
        bool IsHdrp => CombatStageLighting.IsHdrp;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ClearStatics() => Active = null;

        void Awake()
        {
            if (!Application.isPlaying) return;
            Active = this;
            initialTargetDistance = Finite(targetDistance) ? Mathf.Clamp(targetDistance, .5f, 20) : 2;
            hostedConsole = CombatRuntimeConsole.Instance;
            if (hostedConsole)
            {
                previousConsolePresentation = hostedConsole.ExternalPresentation;
                hostedConsole.ExternalPresentation = true;
            }
            BuildEnvironment();
            ResetSimulation();
        }

        void BuildEnvironment()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "试打临时地面"; floor.transform.SetParent(transform, false);
            floor.transform.localScale = new Vector3(5, 1, 5);
            floor.GetComponent<Renderer>().sharedMaterial = Material(CombatStageLighting.Floor);
            var lightRoot = new GameObject("试打光源"); lightRoot.transform.SetParent(transform, false);
            mainLight = lightRoot.AddComponent<Light>(); mainLight.type = LightType.Directional;
            initialLightIntensity = CombatStageLighting.Normalize(lightIntensity);
            var fillRoot = new GameObject("试打补光"); fillRoot.transform.SetParent(transform, false);
            fillLight = fillRoot.AddComponent<Light>(); fillLight.type = LightType.Directional;
            CombatStageLighting.Apply(mainLight, fillLight, initialLightIntensity);
            currentLightIntensity = initialLightIntensity;
            var cameraRoot = new GameObject("试打摄像机"); cameraRoot.transform.SetParent(transform, false);
            ViewCamera = cameraRoot.AddComponent<Camera>(); ViewCamera.fieldOfView = 50;
            ViewCamera.nearClipPlane = .05f; ViewCamera.farClipPlane = 150;
            CombatStageLighting.ConfigureCamera(ViewCamera);
            lightingEnvironment = CombatStageLighting.CreateEnvironment(transform);
            cameraRoot.tag = "MainCamera";
            cameraRoot.AddComponent<AudioListener>();
            cameraRoot.AddComponent<CombatCameraShake>();
            CameraController = cameraRoot.AddComponent<CombatCameraController>();
            CameraController.outputCamera = ViewCamera;
            // The independent editor viewport owns pointer capture, rather than Unity's GameView.
            CameraController.manageCursor = false;
            CameraController.SetInputEnabled(false);
        }

        /// <summary>重新读取配置并重建角色，清空本次战斗状态；不进入当前选中的攻击。</summary>
        public void ResetSimulation()
        {
            SetGameplayInputEnabled(false);
            SetLightIntensity(initialLightIntensity);
            targetDistance = initialTargetDistance;
            foreach (var root in generated)
                if (root) { root.SetActive(false); Destroy(root); }
            generated.Clear(); enemies.Clear(); roots.Clear(); targetMotions.Clear(); Player = null; enemyNumber = 0;
            if (!playerSet || CombatValidation.Validate(playerSet).Count > 0)
            {
                CombatRuntimeConsole.Report(null, CombatRuntimeDiagnosticSeverity.Error, "试打玩家动作集无效，请修复工作台 Console 中的配置问题后重置。");
                return;
            }
            Player = CreateActor(playerPrefab, playerSet, "试打玩家", Vector3.zero, Quaternion.identity, true);
            if (Player)
            {
                basicMovement = useBasicMovement && !Player.UsesConfiguredLocomotion && !HasCustomController(roots[Player]);
                Player.feedbackCamera = ViewCamera ? ViewCamera.GetComponent<CombatCameraShake>() : null;
                CameraController.profile = playerSet.cameraProfile;
                CameraController.SetTarget(Player);
            }
            if (initialEnemy) SpawnEnemy(initialEnemy, enemyPrefab);
            else
            {
                var dummy = CreateActor(enemyPrefab, playerSet, "待机目标", Vector3.forward * Mathf.Clamp(targetDistance, .5f, 20), Quaternion.Euler(0, 180, 0), false);
                if (dummy) { SetTrainingIdle(dummy); enemies.Add(dummy); }
            }
            if (!playerPrefab)
                CombatRuntimeConsole.Report(Player, CombatRuntimeDiagnosticSeverity.Information, "未指定角色 Prefab，已使用胶囊角色；配置角色模型后可检查动画和挂点。");
            CombatRuntimeConsole.Report(Player, CombatRuntimeDiagnosticSeverity.Information, "Play 模拟已重置，从正常输入入口开始。");
        }

        public CombatActionActor SpawnEnemy(CombatEnemyDefinition definition, GameObject prefab = null)
        {
            if (!Player)
            {
                CombatRuntimeConsole.Report(null, CombatRuntimeDiagnosticSeverity.Error, "无法生成敌人：玩家尚未初始化。");
                return null;
            }
            var errors = definition ? CombatEnemyValidation.Validate(definition, false) : null;
            if (errors != null && errors.Count > 0)
            {
                CombatRuntimeConsole.Report(Player, CombatRuntimeDiagnosticSeverity.Error,
                    "无法生成敌人：" + string.Join("；", errors.GetRange(0, Math.Min(3, errors.Count))));
                return null;
            }
            float angle = enemies.Count * 70 * Mathf.Deg2Rad;
            Vector3 offset = new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * Mathf.Clamp(targetDistance, .5f, 20);
            Vector3 position = Player.transform.position + offset;
            if (!definition)
            {
                var dummy = CreateActor(prefab ? prefab : enemyPrefab, playerSet, "待机训练目标 " + (++enemyNumber), position, Quaternion.LookRotation(-offset), false);
                if (dummy) { SetTrainingIdle(dummy); enemies.Add(dummy); }
                return dummy;
            }
            var enemy = CreateActor(prefab ? prefab : enemyPrefab, definition.actionSet,
                (string.IsNullOrWhiteSpace(definition.displayName) ? "敌人" : definition.displayName) + " " + (++enemyNumber),
                position, Quaternion.LookRotation(-offset), false, definition.initialHealth, definition.initialResource);
            if (!enemy) return null;
            enemies.Add(enemy);
            var driver = enemy.GetComponent<CombatEnemyActor>();
            if (!driver) driver = enemy.gameObject.AddComponent<CombatEnemyActor>();
            foreach (var other in roots[enemy].GetComponentsInChildren<CombatEnemyActor>(true))
                if (other != driver) other.enabled = false;
            driver.actor = enemy; driver.definition = definition; driver.target = Player;
            driver.enabled = true;
            driver.SetIdle(driver.IsIdle);
            if (!definition.behaviorTree)
            {
                driver.SetIdle(true);
                CombatRuntimeConsole.Report(enemy, CombatRuntimeDiagnosticSeverity.Warning, "未配置行为树，已作为待机目标生成。");
            }
            enemy.feedbackCamera = Player.feedbackCamera;
            CombatRuntimeConsole.Report(enemy, CombatRuntimeDiagnosticSeverity.Information, "已生成真实敌人角色。");
            return enemy;
        }

        public void RemoveEnemy(CombatActionActor actor)
        {
            if (!actor || !enemies.Remove(actor)) return;
            targetMotions.Remove(actor);
            CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Information, "已移除试打敌人。");
            if (roots.TryGetValue(actor, out var root))
            {
                roots.Remove(actor); generated.Remove(root);
                root.SetActive(false); Destroy(root);
            }
        }

        public bool IsEnemyIdle(CombatActionActor actor)
        {
            var driver = actor ? actor.GetComponent<CombatEnemyActor>() : null;
            return !driver || driver.IsIdle || driver.definition == null || driver.definition.behaviorTree == null;
        }
        void SetTrainingIdle(CombatActionActor actor)
        {
            // Keep the idle driver alive: a Prefab may recreate its Actor/Runner on enable.
            // It must reapply the training gate before the new Runner arbitrates Automatic rules.
            var driver = actor.GetComponent<CombatEnemyActor>();
            if (!driver) driver = actor.gameObject.AddComponent<CombatEnemyActor>();
            foreach (var other in roots[actor].GetComponentsInChildren<CombatEnemyActor>(true))
                if (other != driver) other.enabled = false;
            driver.actor = actor; driver.definition = null; driver.target = Player;
            driver.SetIdle(true);
            driver.enabled = true;
        }
        public void SetEnemyIdle(CombatActionActor actor, bool idle)
        {
            if (!actor || !enemies.Contains(actor)) return;
            var driver = actor.GetComponent<CombatEnemyActor>();
            if (!driver || !driver.definition || !driver.definition.behaviorTree)
            {
                if (!idle) CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Warning, "此目标没有行为树，无法启用 AI。请生成已配置行为树的敌人。");
                return;
            }
            driver.SetIdle(idle);
        }

        public void SetGameplayInputEnabled(bool enabled)
        {
            gameplayInputEnabled = enabled;
            if (Player) Player.SetExternalInputSuspended(!enabled || CameraController && CameraController.FreeObserve);
            if (CameraController) CameraController.SetInputEnabled(enabled);
        }

        /// <summary>自由观察只接管本次模拟的输入，不改变角色资产或当前战斗状态。</summary>
        public void SetFreeObserve(bool enabled)
        {
            if (!CameraController) return;
            CameraController.SetFreeObserve(enabled); SetGameplayInputEnabled(gameplayInputEnabled);
        }

        /// <summary>即时调整本次模拟的主光与补光倍率；不改变启动配置，重置时恢复。</summary>
        public void SetLightIntensity(float intensity)
        {
            if (!Finite(intensity)) return;
            currentLightIntensity = CombatStageLighting.Normalize(intensity);
            CombatStageLighting.Apply(mainLight, fillLight, currentLightIntensity);
        }

        /// <summary>读取生成实例根对象的世界位置与 Y 轴朝向，避免单独移动 Prefab 内的模型。</summary>
        public bool TryGetActorPose(CombatActionActor actor, out Vector3 position, out float yaw)
        {
            position = default; yaw = 0;
            if (!actor || !roots.TryGetValue(actor, out var root) || !root) return false;
            position = root.transform.position; yaw = root.transform.eulerAngles.y;
            return true;
        }

        public void GetTargetMotion(CombatActionActor actor, out Vector3 offset, out Vector3 velocity)
        {
            offset = velocity = Vector3.zero;
            if (!actor || !targetMotions.TryGetValue(actor, out var motion)) return;
            offset = motion.offset;
            velocity = motion.velocity;
        }

        public bool TrySetTargetMotion(CombatActionActor actor, Vector3 offset, Vector3 velocity, out string reason)
        {
            reason = null;
            if (actor == Player || !TryGetActorPose(actor, out var position, out float yaw))
            { reason = "请选择当前模拟中的敌人或待机目标。"; return false; }
            if (!Finite(offset) || !Finite(velocity))
            { reason = "目标偏移和速度必须是有效数值。"; return false; }
            if (!targetMotions.TryGetValue(actor, out var motion)) motion = new TargetMotion { origin = position };
            if (!offset.Equals(motion.offset) && !TrySetActorPose(actor, position + (offset - motion.offset), yaw, out reason)) return false;
            motion.offset = offset;
            motion.velocity = velocity;
            targetMotions[actor] = motion;
            return true;
        }

        public bool TryResetTargetMotion(CombatActionActor actor, out string reason)
        {
            reason = null;
            if (!actor || !targetMotions.TryGetValue(actor, out var motion)) return true;
            if (!TryGetActorPose(actor, out _, out float yaw) || !TrySetActorPose(actor, motion.origin, yaw, out reason))
            { reason = reason ?? "目标已离开当前模拟。"; return false; }
            targetMotions.Remove(actor);
            return true;
        }

        /// <summary>立即摆放模拟角色并同步碰撞。仅改变空间位置，不重建动作、Buff 或 AI。</summary>
        public bool TrySetActorPose(CombatActionActor actor, Vector3 position, float yaw, out string reason)
        {
            reason = null;
            if (!actor || !roots.TryGetValue(actor, out var root) || !root)
            { reason = "操作对象不属于当前模拟，或已经被移除。"; return false; }
            if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z) || !Finite(yaw))
            { reason = "位置和朝向必须是有效数值。"; return false; }

            var controllers = root.GetComponentsInChildren<CharacterController>(true);
            var controllerEnabled = new bool[controllers.Length];
            var bodies = root.GetComponentsInChildren<Rigidbody>(true);
            var bodyPositions = new Vector3[bodies.Length];
            var bodyRotations = new Quaternion[bodies.Length];
            Vector3 oldPosition = root.transform.position;
            Quaternion rotation = Quaternion.Euler(0, Mathf.Repeat(yaw, 360), 0);
            Quaternion deltaRotation = rotation * Quaternion.Inverse(root.transform.rotation);
            for (int i = 0; i < bodies.Length; i++)
            {
                // Use the displayed hierarchy pose even when Rigidbody interpolation is enabled.
                // Its simulation pose can be one physics step ahead of the rendered root.
                bodyPositions[i] = position + deltaRotation * (bodies[i].transform.position - oldPosition);
                bodyRotations[i] = deltaRotation * bodies[i].transform.rotation;
            }
            for (int i = 0; i < controllers.Length; i++)
            {
                controllerEnabled[i] = controllers[i].enabled;
                if (controllerEnabled[i]) controllers[i].enabled = false;
            }
            try
            {
                root.transform.SetPositionAndRotation(position, rotation);
                for (int i = 0; i < bodies.Length; i++)
                {
                    var body = bodies[i];
                    body.position = bodyPositions[i]; body.rotation = bodyRotations[i];
                    body.transform.SetPositionAndRotation(bodyPositions[i], bodyRotations[i]);
                    if (!body.isKinematic)
                    {
                        body.linearVelocity = Vector3.zero;
                        body.angularVelocity = Vector3.zero;
                    }
                }
            }
            finally
            {
                for (int i = 0; i < controllers.Length; i++)
                    if (controllers[i]) controllers[i].enabled = controllerEnabled[i];
                Physics.SyncTransforms();
            }
            if (actor == Player) CameraController?.SnapToTarget();
            return true;
        }

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);

        CombatActionActor CreateActor(GameObject prefab, CombatActionSet set, string label, Vector3 position,
            Quaternion rotation, bool input, float health = 100, float resource = 100)
        {
            GameObject root;
            if (prefab)
            {
                // Configure under an inactive parent so Actor.OnEnable reads this session's action set.
                var staging = new GameObject("试打创建暂存"); staging.SetActive(false);
                root = Instantiate(prefab, staging.transform); root.SetActive(false);
                root.transform.SetParent(transform, false); Destroy(staging);
            }
            else
            {
                root = new GameObject(label); root.SetActive(false); root.transform.SetParent(transform, false);
                var body = GameObject.CreatePrimitive(PrimitiveType.Capsule); body.transform.SetParent(root.transform, false);
                body.transform.localPosition = Vector3.up * .9f; body.transform.localScale = new Vector3(.7f, .9f, .7f);
                var bodyCollider = body.GetComponent<Collider>(); bodyCollider.enabled = false; Destroy(bodyCollider);
                body.GetComponent<Renderer>().sharedMaterial = Material(input ? CombatStageLighting.Player : CombatStageLighting.Target);
            }
            root.name = label; root.transform.SetPositionAndRotation(position, rotation);
            var actors = root.GetComponentsInChildren<CombatActionActor>(true);
            if (actors.Length > 1)
            {
                CombatRuntimeConsole.Report(null, CombatRuntimeDiagnosticSeverity.Error, label + "：Prefab 中包含多个动作执行角色，请使用单个角色 Prefab。");
                Destroy(root); return null;
            }
            var actor = actors.Length == 1 ? actors[0] : root.AddComponent<CombatActionActor>();
            // This practice session presents its own camera. Prefab camera rigs remain on the asset,
            // but their instantiated cameras/listeners must not compete with the session view.
            foreach (var camera in root.GetComponentsInChildren<Camera>(true)) camera.enabled = false;
            foreach (var listener in root.GetComponentsInChildren<AudioListener>(true)) listener.enabled = false;
            foreach (var camera in root.GetComponentsInChildren<CombatCameraController>(true)) camera.enabled = false;
            actor.actionSet = set; actor.playerInput = input; actor.health = health; actor.resource = resource;
            if (input)
                foreach (var driver in root.GetComponentsInChildren<CombatEnemyActor>(true)) driver.enabled = false;
            if (!actor.animator) actor.animator = root.GetComponentInChildren<Animator>(true);
            if (!prefab || !actor.GetComponentInChildren<Collider>(true))
            {
                var collider = actor.gameObject.AddComponent<CharacterController>(); collider.height = 1.8f;
                collider.center = Vector3.up * .9f; collider.radius = .35f;
            }
            actor.enabled = true;
            actor.SetExternalInputSuspended(input && !gameplayInputEnabled);
            if (actor.gameObject != root) actor.gameObject.SetActive(true);
            generated.Add(root); roots.Add(actor, root); root.SetActive(true);
            if (actor.Runner == null)
            {
                root.SetActive(false); generated.Remove(root); roots.Remove(actor); Destroy(root); return null;
            }
            return actor;
        }

        static bool HasCustomController(GameObject root)
        {
            foreach (var behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                if (behaviour && behaviour.enabled && !(behaviour is CombatActionActor) && !(behaviour is CombatEnemyActor)
                    && !(behaviour is CombatCameraShake) && !(behaviour is CombatCameraController)) return true;
            return root.GetComponentInChildren<Rigidbody>(true);
        }

        void Update()
        {
            float deltaTime = Time.deltaTime;
            if (deltaTime <= 0) return;
            bool moved = false;
            foreach (var pair in targetMotions)
            {
                var actor = pair.Key;
                var velocity = pair.Value.velocity;
                if (!actor || !actor.isActiveAndEnabled || actor.health <= 0 || velocity.Equals(Vector3.zero) ||
                    !roots.TryGetValue(actor, out var root) || !root) continue;
                var position = root.transform.position + velocity * deltaTime;
                if (!Finite(position)) continue;
                root.transform.position = position;
                moved = true;
            }
            if (moved) Physics.SyncTransforms();
        }

        void LateUpdate()
        {
            float deltaTime = Mathf.Min(Time.deltaTime, .1f);
            if (deltaTime <= 0 || !Player || !basicMovement || Player.LocomotionController != null) return;
            if (gameplayInputEnabled && !Player.IsGameplayInputSuspended && Player.Runner?.Current == null && Player.health > 0)
            {
                Vector3 direction = Player.ResolveWorldMovementInput();
                float speed = Mathf.Max(0, movementSpeed);
                Vector3 delta = direction * speed * deltaTime;
                var controller = Player.GetComponent<CharacterController>();
                if (controller && controller.enabled) controller.Move(delta); else Player.transform.position += delta;
                if (direction.sqrMagnitude > .0001f)
                    Player.transform.rotation = Quaternion.RotateTowards(Player.transform.rotation, Quaternion.LookRotation(direction), 720 * deltaTime);
                Player.AnimationDriver?.TrySetFloat(movementSpeedParameter, direction.magnitude * speed);
            }
            else Player.AnimationDriver?.TrySetFloat(movementSpeedParameter, 0);
        }

        Material Material(Color color)
        {
            if (materialCache.TryGetValue(color, out var existing) && existing) return existing;
            bool srp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            var shader = Shader.Find(IsHdrp ? "HDRP/Lit" : srp ? "Universal Render Pipeline/Lit" : "Standard") ?? Shader.Find("Unlit/Color");
            var material = new Material(shader) { color = color };
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            materials.Add(material); materialCache[color] = material; return material;
        }

        void OnDestroy()
        {
            if (Active == this) Active = null;
            if (hostedConsole) hostedConsole.ExternalPresentation = previousConsolePresentation;
            lightingEnvironment?.Dispose();lightingEnvironment = null;
            foreach (var material in materials) if (material) Destroy(material);
            materials.Clear(); materialCache.Clear();
        }
    }
}
