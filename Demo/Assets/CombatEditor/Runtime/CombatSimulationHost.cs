using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [Serializable]
    public sealed class CombatSimulationBodySettings
    {
        internal const float DefaultHeight = 1.8f;
        internal const float DefaultRadius = .35f;
        const float MinimumSize = .001f;

        public bool manual;
        [Min(2 * MinimumSize)] public float height = DefaultHeight;
        [Min(MinimumSize)] public float radius = DefaultRadius;
        public float centerX;
        public float centerZ;
        [Min(0)] public float bottomOffset;

        public string GetValidationError()
        {
            if (!manual) return null;
            if (!CombatValidation.Finite(height) || !CombatValidation.Finite(radius) ||
                height < 2 * MinimumSize || radius < MinimumSize || radius > height * .5f)
                return "高度和半径必须为有效正数，直径不能超过高度。";
            if (!CombatValidation.Finite(centerX) || !CombatValidation.Finite(centerZ) ||
                !CombatValidation.Finite(bottomOffset) || bottomOffset < 0)
                return "中心偏移和底部偏移必须是有效数值，底部偏移不能小于零。";
            return null;
        }
    }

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
        /// <summary>直接 Play 路由模式：宿主自行开启 Game View 输入并绘制血条，不由编辑器视口门控。</summary>
        public bool directPlay;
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
            if (directPlay) EnableDirectPlay();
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
            Vector3 groundOrigin = Vector3.up * transform.position.y;
            Player = CreateActor(playerPrefab, playerSet, "试打玩家", groundOrigin, Quaternion.identity, true, playerSet.simulationBody);
            if (Player)
            {
                basicMovement = useBasicMovement && !Player.UsesConfiguredLocomotion && !HasCustomController(roots[Player]);
                Player.feedbackCamera = ViewCamera ? ViewCamera.GetComponent<CombatCameraShake>() : null;
                CameraController.profile = playerSet.cameraProfile;
                CameraController.SetTarget(Player);
            }
            if (initialEnemy) SpawnEnemy(initialEnemy, enemyPrefab);
            else if (Player && CreateEnemyTarget(null, enemyPrefab, "待机目标",
                groundOrigin + Vector3.forward * Mathf.Clamp(targetDistance, .5f, 20), Quaternion.Euler(0, 180, 0),
                training: true, lockHealth: false))
                enemyNumber = 1;
            if (!playerPrefab)
                CombatRuntimeConsole.Report(Player, CombatRuntimeDiagnosticSeverity.Information, "未指定角色 Prefab，已使用胶囊角色；配置角色模型后可检查动画和挂点。");
            CombatRuntimeConsole.Report(Player, CombatRuntimeDiagnosticSeverity.Information, "Play 模拟已重置，从正常输入入口开始。");
        }

        public CombatActionActor SpawnEnemy(CombatEnemyDefinition definition, GameObject prefab = null, bool lockHealth = false)
            => SpawnEnemy(definition, prefab, training: false, lockHealth: lockHealth);

        public CombatActionActor SpawnTrainingDummy() => SpawnTrainingDummy(initialEnemy, enemyPrefab);

        public CombatActionActor SpawnTrainingDummy(CombatEnemyDefinition definition, GameObject prefab = null, bool lockHealth = false)
            => SpawnEnemy(definition, prefab, training: true, lockHealth: lockHealth);

        CombatActionActor SpawnEnemy(CombatEnemyDefinition definition, GameObject prefab, bool training, bool lockHealth)
        {
            string kind = training ? "木桩" : "敌人";
            if (!Player)
            {
                CombatRuntimeConsole.Report(null, CombatRuntimeDiagnosticSeverity.Error, "无法生成" + kind + "：玩家尚未初始化。");
                return null;
            }
            var errors = definition ? CombatEnemyValidation.Validate(definition, requireBehaviorTree: false, useBehavior: !training) : null;
            if (errors != null && errors.Count > 0)
            {
                CombatRuntimeConsole.Report(Player, CombatRuntimeDiagnosticSeverity.Error,
                    "无法生成" + kind + "：" + string.Join("；", errors.GetRange(0, Math.Min(3, errors.Count))));
                return null;
            }
            GetEnemySpawnPose(out var position, out var rotation);
            string name = definition && !string.IsNullOrWhiteSpace(definition.displayName) ? definition.displayName : "敌人";
            string label = training ? (definition ? name + "（木桩）" : kind) : (definition ? name : "待机训练目标");
            return CreateEnemyTarget(definition, prefab ? prefab : enemyPrefab, label + " " + (++enemyNumber),
                position, rotation, training, lockHealth);
        }

        CombatActionActor CreateEnemyTarget(CombatEnemyDefinition definition, GameObject prefab, string label,
            Vector3 position, Quaternion rotation, bool training, bool lockHealth)
        {
            var enemy = CreateActor(prefab, definition ? definition.actionSet : playerSet, label, position, rotation, false,
                definition ? definition.simulationBody : null, definition ? definition.initialHealth : 100,
                definition ? definition.initialResource : 100, lockHealth);
            if (!enemy) return null;
            enemies.Add(enemy);
            var driver = enemy.GetComponent<CombatEnemyActor>();
            if (!driver) driver = enemy.gameObject.AddComponent<CombatEnemyActor>();
            foreach (var other in roots[enemy].GetComponentsInChildren<CombatEnemyActor>(true))
                if (other != driver) other.enabled = false;
            // The idle driver gates automatic action entries even if the Actor's Runner is recreated.
            driver.actor = enemy; driver.definition = training ? null : definition; driver.target = Player;
            driver.SetIdle(!driver.definition || !driver.definition.behaviorTree || driver.IsIdle);
            driver.enabled = true;
            if (!training && definition && !definition.behaviorTree)
                CombatRuntimeConsole.Report(enemy, CombatRuntimeDiagnosticSeverity.Warning, "未配置行为树，已作为待机目标生成。");
            enemy.feedbackCamera = Player.feedbackCamera;
            if (!training && definition)
                CombatRuntimeConsole.Report(enemy, CombatRuntimeDiagnosticSeverity.Information, "已生成真实敌人角色。");
            return enemy;
        }

        void GetEnemySpawnPose(out Vector3 position, out Quaternion rotation)
        {
            // Removing an earlier enemy must not put the next spawn on a later enemy's slot.
            float angle = enemyNumber * 70 * Mathf.Deg2Rad;
            Vector3 offset = new Vector3(Mathf.Sin(angle), 0, Mathf.Cos(angle)) * Mathf.Clamp(targetDistance, .5f, 20);
            position = Player.transform.position + offset;
            position.y = transform.position.y;
            rotation = Quaternion.LookRotation(-offset);
        }

        public void RemoveEnemy(CombatActionActor actor)
        {
            if (ReferenceEquals(actor, null) || !enemies.Remove(actor)) return;
            targetMotions.Remove(actor);
            if (actor)
            {
                CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Information, "已移除试打敌人。");
                if (CameraController && CameraController.LockTarget == actor.transform)
                    CameraController.SetLockTarget(null);
            }
            if (roots.TryGetValue(actor, out var root))
            {
                roots.Remove(actor); generated.Remove(root);
                if (root) { root.SetActive(false); Destroy(root); }
            }
        }

        public void ClearEnemies()
        {
            for (int i = enemies.Count - 1; i >= 0; i--)
                RemoveEnemy(enemies[i]);
        }

        public bool IsEnemyIdle(CombatActionActor actor)
        {
            var driver = actor ? actor.GetComponent<CombatEnemyActor>() : null;
            return !driver || driver.IsIdle || driver.definition == null || driver.definition.behaviorTree == null;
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

        public bool TrySetActorHealth(CombatActionActor actor, float value)
        {
            if (!actor || !roots.ContainsKey(actor) || actor.Effects?.SetSimulationHealth(value) != true) return false;
            if (actor.health <= 0) actor.Runner?.Stop("生命耗尽");
            return true;
        }

        public void SetActorHealthLocked(CombatActionActor actor, bool locked)
        {
            if (actor && roots.ContainsKey(actor)) actor.SimulationHealthLocked = locked;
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
            Quaternion rotation, bool input, CombatSimulationBodySettings bodySettings = null, float health = 100,
            float resource = 100, bool lockHealth = false)
        {
            GameObject root;
            Transform capsuleVisual = null;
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
                capsuleVisual = body.transform;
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
            actor.SimulationHealthLocked = lockHealth;
            if (input)
                foreach (var driver in root.GetComponentsInChildren<CombatEnemyActor>(true)) driver.enabled = false;
            if (!actor.animator) actor.animator = root.GetComponentInChildren<Animator>(true);
            var controller = actor.GetComponent<CharacterController>();
            bool addController = !prefab || !actor.GetComponentInChildren<Collider>(true);
            if (addController)
                controller = actor.gameObject.AddComponent<CharacterController>();
            if (addController || bodySettings?.manual == true)
                ConfigureBodyController(root.transform, actor, controller, prefab, addController, bodySettings);
            if (capsuleVisual)
            {
                float scaleY = Mathf.Max(.0001f, Mathf.Abs(root.transform.lossyScale.y));
                capsuleVisual.localPosition = controller.center - Vector3.up * (controller.skinWidth / scaleY);
                capsuleVisual.localScale = new Vector3(controller.radius * 2, controller.height * .5f, controller.radius * 2);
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

        static void ConfigureBodyController(Transform root, CombatActionActor actor, CharacterController controller,
            bool hasModel, bool generatedController, CombatSimulationBodySettings settings)
        {
            if (!controller || !controller.enabled)
            {
                CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Warning,
                    "手动胶囊需要角色上启用的 CharacterController。当前 Prefab 的碰撞请在 Prefab 中调整。");
                return;
            }

            string error = settings?.GetValidationError();
            if (error != null)
            {
                string fallback = generatedController ? "身体碰撞体已改用自动估算。" : "身体碰撞体沿用 Prefab 设置。";
                CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Warning, error + fallback);
                if (!generatedController) return;
            }

            float defaultHeight = CombatSimulationBodySettings.DefaultHeight;
            float defaultRadius = CombatSimulationBodySettings.DefaultRadius;
            float height = defaultHeight;
            float radius = defaultRadius;
            float bottomOffset = 0;
            Vector3 center = Vector3.zero;
            if (settings?.manual == true && error == null)
            {
                height = settings.height;
                radius = settings.radius;
                bottomOffset = settings.bottomOffset;
                center.x = settings.centerX;
                center.z = settings.centerZ;
            }
            else if (hasModel && TryGetBodyBounds(root, actor.transform, out var body))
            {
                height = body.size.y;
                center = body.center;
                // Limit the width contributed by arms in the imported pose.
                radius = Mathf.Clamp(Mathf.Max(body.extents.x, body.extents.z),
                    height * (defaultRadius / defaultHeight), height * .25f);
            }
            Vector3 scale = actor.transform.lossyScale;
            float verticalScale = Mathf.Max(.0001f, Mathf.Abs(scale.y));
            float worldRadius = radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
            float halfHeight = Mathf.Max(height * .5f * verticalScale, worldRadius);
            // The simulation arena is flat. Automatic stepping lets a large capsule
            // climb a smaller actor during repeated horizontal Moves and stay elevated.
            controller.stepOffset = 0;
            controller.skinWidth = worldRadius * .1f;
            controller.radius = radius;
            controller.height = height;
            // The controller's collision skin needs clearance above the spawn floor as well.
            // An overlap here makes the first horizontal Move push the entire character upward.
            center.y = actor.transform.InverseTransformPoint(root.position).y + (halfHeight + controller.skinWidth) / verticalScale + bottomOffset;
            controller.center = center;
        }

        static bool TryGetBodyBounds(Transform root, Transform actor, out Bounds body)
        {
            body = default;
            int mostBones = -1;
            Mesh baked = null;
            var worldToActor = actor.worldToLocalMatrix;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || !IsVisibleOnSpawn(renderer.transform, root, actor)) continue;
                Bounds meshBounds;
                int boneCount = 0;
                if (renderer is SkinnedMeshRenderer skin && skin.sharedMesh)
                {
                    // The main skin usually spans more joints than a separate weapon, hair or armor mesh.
                    boneCount = skin.sharedMesh.bindposeCount;
                    if (boneCount < mostBones) continue;
                    if (!baked) baked = new Mesh();
                    skin.BakeMesh(baked);
                    meshBounds = baked.bounds;
                }
                else if (renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh)
                    meshBounds = filter.sharedMesh.bounds;
                else continue;

                var toActor = worldToActor * renderer.transform.localToWorldMatrix;
                var extents = meshBounds.extents;
                var size = 2 * new Vector3(
                    Mathf.Abs(toActor.m00) * extents.x + Mathf.Abs(toActor.m01) * extents.y + Mathf.Abs(toActor.m02) * extents.z,
                    Mathf.Abs(toActor.m10) * extents.x + Mathf.Abs(toActor.m11) * extents.y + Mathf.Abs(toActor.m12) * extents.z,
                    Mathf.Abs(toActor.m20) * extents.x + Mathf.Abs(toActor.m21) * extents.y + Mathf.Abs(toActor.m22) * extents.z);
                var center = toActor.MultiplyPoint3x4(meshBounds.center);
                if (!Finite(center) || !Finite(size) || size.y <= .001f ||
                    boneCount < mostBones || boneCount == mostBones && size.y <= body.size.y) continue;
                body = new Bounds(center, size);
                mostBones = boneCount;
            }
            if (baked) Destroy(baked);
            return mostBones >= 0;
        }

        static bool IsVisibleOnSpawn(Transform part, Transform root, Transform actor)
        {
            // The root is staged inactive while components are configured.
            for (var node = part; node != root; node = node.parent)
                if (node != actor && !node.gameObject.activeSelf) return false;
            return true;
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

        void EnableDirectPlay()
        {
            if (CameraController)
            {
                CameraController.manageCursor = true;
                CameraController.SetExternalMouseLook(false);
            }
            SetGameplayInputEnabled(true);
        }

        GUIStyle healthBarTextStyle;
        static readonly Color HealthBarBorder = new Color(0f, 0f, 0f, .8f);

        void OnGUI()
        {
            if (!directPlay || Event.current.type != EventType.Repaint) return;
            healthBarTextStyle ??= new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleLeft,
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                clipping = TextClipping.Clip
            };
            DrawPlayerHealthBar();
            DrawEnemyHealthBars();
        }

        void DrawPlayerHealthBar()
        {
            if (!Player || Player.Runner == null) return;
            float max = Mathf.Max(1f, Player.Runner.InitialHealth);
            var rect = new Rect(24f, 24f, 300f, 26f);
            DrawHealthBar(rect, Player.health / max, new Color(.88f, .24f, .20f, 1f), new Color(.10f, .07f, .07f, .86f));
            healthBarTextStyle.normal.textColor = Color.white;
            GUI.Label(new Rect(rect.x + 10f, rect.y, rect.width - 20f, rect.height),
                "玩家　" + Mathf.CeilToInt(Mathf.Max(0f, Player.health)) + " / " + Mathf.CeilToInt(max), healthBarTextStyle);
        }

        void DrawEnemyHealthBars()
        {
            if (!ViewCamera) return;
            foreach (var enemy in enemies)
            {
                if (!enemy || !enemy.isActiveAndEnabled || enemy.Runner == null || enemy.health <= 0f) continue;
                float max = Mathf.Max(1f, enemy.Runner.InitialHealth);
                Vector3 screen = ViewCamera.WorldToScreenPoint(enemy.transform.position + Vector3.up * 2.35f);
                if (screen.z <= 0f) continue;
                var center = new Vector2(screen.x, Screen.height - screen.y);
                var rect = new Rect(center.x - 48f, center.y - 5f, 96f, 10f);
                DrawHealthBar(rect, enemy.health / max, new Color(.95f, .62f, .15f, 1f), new Color(.10f, .08f, .04f, .86f));
            }
        }

        void DrawHealthBar(Rect rect, float ratio, Color fill, Color back)
        {
            ratio = Mathf.Clamp01(ratio);
            DrawBarQuad(rect, back);
            if (ratio > 0f)
            {
                var fillRect = rect;
                fillRect.width *= ratio;
                DrawBarQuad(fillRect, fill);
            }
            var previous = GUI.color;
            GUI.color = HealthBarBorder;
            GUI.DrawTexture(new Rect(rect.x, rect.y, rect.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.x, rect.y, 1f, rect.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(rect.xMax - 1f, rect.y, 1f, rect.height), Texture2D.whiteTexture);
            GUI.color = previous;
        }

        void DrawBarQuad(Rect rect, Color color)
        {
            var previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
