using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
#if UNITY_EDITOR_WIN
using System.Runtime.InteropServices;
#endif

namespace CombatEditor.Authoring
{
    /// <summary>Owns one temporary Play session without saving or closing the user's edit scenes.</summary>
    [InitializeOnLoad]
    internal static class CombatSimulationSession
    {
        const string Prefix = "CombatEditor.Simulation.";
        const string FolderPrefix = "Assets/__CombatSimulation_";
        static EditorWindow viewportOwner;
        static Rect viewportScreenRect;
        static bool inputRequested, pointerInside, startingViewportControl, resumeAfterInputUpdate;
        static int pointerControlId;
        internal static bool PointerCaptured { get; private set; }
        static InputSettings originalInput, trialInput;
        static double startupTime;
        static bool restoring;
#if UNITY_EDITOR_WIN
        [StructLayout(LayoutKind.Sequential)] struct NativePoint { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] struct NativeRect
        {
            public int left, top, right, bottom;
            public bool SameAs(NativeRect other) => left == other.left && top == other.top && right == other.right && bottom == other.bottom;
        }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
        [DllImport("user32.dll")] static extern bool GetClipCursor(out NativeRect rect);
        [DllImport("user32.dll")] static extern bool ClipCursor(ref NativeRect rect);
        [DllImport("user32.dll", EntryPoint = "ClipCursor")] static extern bool ReleaseCursorClip(IntPtr rect);
        static Vector2 nativeToGUIOffset;
        static bool pointerCalibrated;
        static bool relativePointerLocked, discardCaptureDelta;
        static NativeRect previousPointerClip, pointerLockRect;
#endif
        internal static bool UsesRelativeMouseInput
        {
            get
            {
#if UNITY_EDITOR_WIN
                return relativePointerLocked;
#else
                return false;
#endif
            }
        }

        internal static bool IsActive => SessionState.GetBool(Prefix + "Owned", false);
        internal static bool IsStarting => IsActive && (!EditorApplication.isPlaying || !CombatSimulationHost.Active);
        internal static string Status => SessionState.GetString(Prefix + "Status", "尚未开始模拟");
        internal static event Action Changed;

        static CombatSimulationSession()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
            EditorApplication.update += Update;
            EditorApplication.quitting += OnQuitting;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            InputSystem.onBeforeUpdate += BeforeInputUpdate;
            InputSystem.onAfterUpdate += AfterInputUpdate;
            startupTime = EditorApplication.timeSinceStartup;
            if (IsActive) EditorApplication.delayCall += RecoverSession;
        }

        internal static bool Start(CombatActionSet set, GameObject playerPrefab,
            CombatEnemyDefinition enemy = null, GameObject enemyPrefab = null,
            float distance = 2, float lightIntensity = 1)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            { SetStatus("Unity 正在运行其他场景。请先结束当前 Play，再启动独立模拟。"); return false; }
            if (!PrepareForPlay(set, playerPrefab, enemy, enemyPrefab, distance, lightIntensity, directPlay: false))
                return false;
            EditorApplication.isPlaying = true;
            return true;
        }

        /// <summary>校验配置并生成临时练习场、把 Play 起始场景指过去；不主动进入 Play，供直接 Play 路由复用。</summary>
        internal static bool PrepareForPlay(CombatActionSet set, GameObject playerPrefab,
            CombatEnemyDefinition enemy, GameObject enemyPrefab, float distance, float lightIntensity, bool directPlay)
        {
            if (IsActive) { SetStatus("当前模拟仍在运行，请结束后再启动另一套配置。"); return false; }
            if (!set || !AssetDatabase.Contains(set))
            { SetStatus("请先保存并选择一个战斗动作集。"); return false; }
            var configurationErrors = CombatValidation.Validate(set);
            if (configurationErrors.Count > 0)
            {
                SetStatus("无法启动模拟：动作集存在 " + configurationErrors.Count + " 项配置问题。" +
                    string.Join("；", configurationErrors.GetRange(0, Math.Min(3, configurationErrors.Count))));
                return false;
            }
            if (playerPrefab && !AssetDatabase.Contains(playerPrefab) || enemyPrefab && !AssetDatabase.Contains(enemyPrefab))
            { SetStatus("模拟角色需要使用项目中的 Prefab 或模型资源。"); return false; }
            var enemyErrors = enemy ? CombatEnemyValidation.Validate(enemy, false) : null;
            if (enemyErrors != null && enemyErrors.Count > 0)
            {
                SetStatus("无法启动模拟：敌人配置存在 " + enemyErrors.Count + " 项问题。" +
                    string.Join("；", enemyErrors.GetRange(0, Math.Min(3, enemyErrors.Count))));
                return false;
            }

            string folder = FolderPrefix + Guid.NewGuid().ToString("N");
            string scenePath = folder + "/CombatSimulation.unity";
            try
            {
                SessionState.SetBool(Prefix + "Owned", true);
                SessionState.SetString(Prefix + "Scene", scenePath);
                SessionState.SetString(Prefix + "PreviousStartScene", AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene));
                SessionState.SetBool(Prefix + "OptionsEnabled", EditorSettings.enterPlayModeOptionsEnabled);
                SessionState.SetInt(Prefix + "Options", (int)EditorSettings.enterPlayModeOptions);
                SessionState.SetBool(Prefix + "RunInBackground", Application.runInBackground);
                SessionState.SetBool(Prefix + "AudioPaused", AudioListener.pause);
                SessionState.SetFloat(Prefix + "PreviousTimeScale", Time.timeScale);
                originalInput = InputSystem.settings;
                SessionState.SetInt(Prefix + "InputId", originalInput ? originalInput.GetInstanceID() : 0);
                SessionState.SetString(Prefix + "InputPath", AssetDatabase.GetAssetPath(originalInput));
                SessionState.SetInt(Prefix + "InputFlags", originalInput ? (int)originalInput.hideFlags : 0);
                SessionState.SetBool(Prefix + "InputFallbackReported", false);
                WriteTemporaryScene(scenePath, set, playerPrefab, enemy, enemyPrefab, distance, lightIntensity, directPlay);
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath);
                // A separate start scene requires a scene reload; preserve the user's domain-reload choice.
                if (EditorSettings.enterPlayModeOptionsEnabled)
                    EditorSettings.enterPlayModeOptions &= ~EnterPlayModeOptions.DisableSceneReload;
                startupTime = EditorApplication.timeSinceStartup;
                SetStatus(directPlay ? "已为直接 Play 生成战斗练习场。" : "正在进入 Play 模拟…");
                ProtectBaselineInputSettings();
                return true;
            }
            catch (Exception exception)
            {
                Cleanup(); SetStatus("无法启动模拟：" + exception.Message);
                return false;
            }
        }

        internal static void WriteTemporaryScene(string scenePath, CombatActionSet set, GameObject playerPrefab,
            CombatEnemyDefinition enemy, GameObject enemyPrefab, float distance, float lightIntensity, bool directPlay)
        {
            if (!IsOwnedTemporaryScenePath(scenePath)) throw new ArgumentException("模拟临时场景路径无效。", nameof(scenePath));
            string folder = Path.GetDirectoryName(scenePath).Replace('\\', '/');
            if (AssetDatabase.IsValidFolder(folder)) throw new IOException("模拟临时目录已存在。");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            // NewScene(Additive) rejects untitled edit scenes, and preview scenes cannot be saved.
            // Emit the single-host scene without opening it, so even unsaved scene state stays untouched.
            MonoScript script = null;
            foreach (string guid in AssetDatabase.FindAssets("CombatSimulationHost t:MonoScript"))
            {
                var candidate = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
                if (candidate && candidate.GetClass() == typeof(CombatSimulationHost)) { script = candidate; break; }
            }
            if (!script) throw new IOException("无法找到模拟运行组件。");
            var yaml = new StringBuilder(@"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!104 &2
RenderSettings:
  m_ObjectHideFlags: 0
  serializedVersion: 10
  m_Fog: 0
  m_FogColor: {r: 0.5, g: 0.5, b: 0.5, a: 1}
  m_FogMode: 3
  m_FogDensity: 0.01
  m_LinearFogStart: 0
  m_LinearFogEnd: 300
");
            // The pose renderer uses flat ambient lighting. Persist the same environment
            // in this owned scene, rather than inheriting Unity's default sky illumination.
            var ambient = CombatStageLighting.Ambient;
            string ambientYaml = string.Format(CultureInfo.InvariantCulture,
                "{{r: {0:R}, g: {1:R}, b: {2:R}, a: {3:R}}}", ambient.r, ambient.g, ambient.b, ambient.a);
            yaml.AppendLine("  m_AmbientSkyColor: " + ambientYaml);
            yaml.AppendLine("  m_AmbientEquatorColor: " + ambientYaml);
            yaml.AppendLine("  m_AmbientGroundColor: " + ambientYaml);
            yaml.Append(@"  m_AmbientIntensity: 1
  m_AmbientMode: 3
  m_SubtractiveShadowColor: {r: 0.42, g: 0.478, b: 0.627, a: 1}
  m_SkyboxMaterial: {fileID: 0}
  m_HaloStrength: 0.5
  m_FlareStrength: 1
  m_FlareFadeSpeed: 3
  m_HaloTexture: {fileID: 0}
  m_SpotCookie: {fileID: 0}
  m_DefaultReflectionMode: 0
  m_DefaultReflectionResolution: 128
  m_ReflectionBounces: 1
  m_ReflectionIntensity: 0
  m_CustomReflection: {fileID: 0}
  m_Sun: {fileID: 0}
  m_IndirectSpecularColor: {r: 0, g: 0, b: 0, a: 1}
  m_UseRadianceAmbientProbe: 0
--- !u!1 &1000
GameObject:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  serializedVersion: 6
  m_Component:
  - component: {fileID: 1001}
  - component: {fileID: 1002}
  m_Layer: 0
  m_Name: 战斗模拟会话
  m_TagString: Untagged
  m_Icon: {fileID: 0}
  m_NavMeshLayer: 0
  m_StaticEditorFlags: 0
  m_IsActive: 1
--- !u!4 &1001
Transform:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 1000}
  serializedVersion: 2
  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
  m_LocalPosition: {x: 0, y: 0, z: 0}
  m_LocalScale: {x: 1, y: 1, z: 1}
  m_ConstrainProportionsScale: 0
  m_Children: []
  m_Father: {fileID: 0}
  m_LocalEulerAnglesHint: {x: 0, y: 0, z: 0}
--- !u!114 &1002
MonoBehaviour:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 1000}
  m_Enabled: 1
  m_EditorHideFlags: 0
");
            yaml.AppendLine("  m_Script: " + AssetReference(script));
            yaml.AppendLine("  m_Name:"); yaml.AppendLine("  m_EditorClassIdentifier:");
            yaml.AppendLine("  playerSet: " + AssetReference(set));
            yaml.AppendLine("  playerPrefab: " + AssetReference(playerPrefab));
            yaml.AppendLine("  initialEnemy: " + AssetReference(enemy));
            yaml.AppendLine("  enemyPrefab: " + AssetReference(enemyPrefab));
            yaml.AppendLine("  targetDistance: " + (CombatValidation.Finite(distance) ? Mathf.Clamp(distance, .5f, 20) : 2).ToString("R", CultureInfo.InvariantCulture));
            yaml.AppendLine("  lightIntensity: " + (CombatValidation.Finite(lightIntensity) ? Mathf.Clamp(lightIntensity, 0, 8) : 1).ToString("R", CultureInfo.InvariantCulture));
            yaml.AppendLine("  useBasicMovement: 1\n  movementSpeed: 4\n  movementSpeedParameter: Speed\n  directPlay: " + (directPlay ? "1" : "0"));
            bool hudAppended = directPlay && AppendDirectPlayHud(yaml);
            yaml.Append("--- !u!1660057539 &9223372036854775807\nSceneRoots:\n  m_ObjectHideFlags: 0\n  m_Roots:\n  - {fileID: 1001}");
            if (hudAppended) yaml.Append("\n  - {fileID: 2001}");
            yaml.AppendLine();
            File.WriteAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "..", scenePath)), yaml.ToString(), new UTF8Encoding(false));
            AssetDatabase.ImportAsset(scenePath, ImportAssetOptions.ForceSynchronousImport);
            if (!AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath)) throw new IOException("无法创建临时模拟场景。");
        }

        static bool AppendDirectPlayHud(StringBuilder yaml)
        {
            MonoScript script = null;
            foreach (string guid in AssetDatabase.FindAssets("RhythmDirectPlayHud t:MonoScript"))
            {
                var candidate = AssetDatabase.LoadAssetAtPath<MonoScript>(AssetDatabase.GUIDToAssetPath(guid));
                if (candidate && candidate.name == "RhythmDirectPlayHud") { script = candidate; break; }
            }
            if (!script) return false;

            var art = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/RhythmPrototype/RhythmHudArt.png");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/RhythmPrototype/RhythmHudParticles.shader");
            yaml.AppendLine("--- !u!1 &2000");
            yaml.AppendLine("GameObject:");
            yaml.AppendLine("  m_ObjectHideFlags: 0");
            yaml.AppendLine("  m_CorrespondingSourceObject: {fileID: 0}");
            yaml.AppendLine("  m_PrefabInstance: {fileID: 0}");
            yaml.AppendLine("  m_PrefabAsset: {fileID: 0}");
            yaml.AppendLine("  serializedVersion: 6");
            yaml.AppendLine("  m_Component:");
            yaml.AppendLine("  - component: {fileID: 2001}");
            yaml.AppendLine("  - component: {fileID: 2002}");
            yaml.AppendLine("  m_Layer: 0");
            yaml.AppendLine("  m_Name: 节奏条HUD");
            yaml.AppendLine("  m_TagString: Untagged");
            yaml.AppendLine("  m_Icon: {fileID: 0}");
            yaml.AppendLine("  m_NavMeshLayer: 0");
            yaml.AppendLine("  m_StaticEditorFlags: 0");
            yaml.AppendLine("  m_IsActive: 1");
            yaml.AppendLine("--- !u!4 &2001");
            yaml.AppendLine("Transform:");
            yaml.AppendLine("  m_ObjectHideFlags: 0");
            yaml.AppendLine("  m_CorrespondingSourceObject: {fileID: 0}");
            yaml.AppendLine("  m_PrefabInstance: {fileID: 0}");
            yaml.AppendLine("  m_PrefabAsset: {fileID: 0}");
            yaml.AppendLine("  m_GameObject: {fileID: 2000}");
            yaml.AppendLine("  serializedVersion: 2");
            yaml.AppendLine("  m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}");
            yaml.AppendLine("  m_LocalPosition: {x: 0, y: 0, z: 0}");
            yaml.AppendLine("  m_LocalScale: {x: 1, y: 1, z: 1}");
            yaml.AppendLine("  m_ConstrainProportionsScale: 0");
            yaml.AppendLine("  m_Children: []");
            yaml.AppendLine("  m_Father: {fileID: 0}");
            yaml.AppendLine("  m_LocalEulerAnglesHint: {x: 0, y: 0, z: 0}");
            yaml.AppendLine("--- !u!114 &2002");
            yaml.AppendLine("MonoBehaviour:");
            yaml.AppendLine("  m_ObjectHideFlags: 0");
            yaml.AppendLine("  m_CorrespondingSourceObject: {fileID: 0}");
            yaml.AppendLine("  m_PrefabInstance: {fileID: 0}");
            yaml.AppendLine("  m_PrefabAsset: {fileID: 0}");
            yaml.AppendLine("  m_GameObject: {fileID: 2000}");
            yaml.AppendLine("  m_Enabled: 1");
            yaml.AppendLine("  m_EditorHideFlags: 0");
            yaml.AppendLine("  m_Script: " + AssetReference(script));
            yaml.AppendLine("  m_Name:");
            yaml.AppendLine("  m_EditorClassIdentifier:");
            yaml.AppendLine("  hudArt: " + AssetReference(art));
            yaml.AppendLine("  hudParticleShader: " + AssetReference(shader));
            return true;
        }

        static string AssetReference(UnityEngine.Object value)
        {
            if (!value) return "{fileID: 0}";
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value, out string guid, out long localId))
                throw new IOException("模拟配置引用了未保存的资源：" + value.name);
            int type = Path.GetExtension(AssetDatabase.GetAssetPath(value)).Equals(".asset", StringComparison.OrdinalIgnoreCase) ? 2 : 3;
            return "{fileID: " + localId.ToString(CultureInfo.InvariantCulture) + ", guid: " + guid + ", type: " + type + "}";
        }

        internal static void Stop()
        {
            if (!IsActive) return;
            SetViewportInputEnabled(false);
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                SetStatus("正在结束模拟…");
                EditorApplication.isPaused = false;
                EditorApplication.isPlaying = false;
            }
            else { Cleanup(); SetStatus("模拟已结束"); }
        }

        internal static void Reset()
        {
            if (!IsActive || !EditorApplication.isPlaying || !CombatSimulationHost.Active) return;
            SetViewportInputEnabled(false);
            CombatSimulationHost.Active.ResetSimulation();
            SetStatus("已重置角色与敌人；点击画面继续操作。");
        }

        internal static void SetPaused(bool paused)
        {
            if (!IsActive || !EditorApplication.isPlaying) return;
            if (paused) SetViewportInputEnabled(false);
            EditorApplication.isPaused = paused;
            AudioListener.pause = paused || SessionState.GetBool(Prefix + "AudioPaused", false);
            SetStatus(paused ? "模拟已暂停" : "模拟继续运行；点击画面操作。");
        }

        internal static void Step()
        {
            if (!IsActive || !EditorApplication.isPlaying) return;
            SetViewportInputEnabled(false);
            EditorApplication.isPaused = true;
            AudioListener.pause = true;
            EditorApplication.Step();
            SetStatus("已推进一帧，保持暂停。");
        }

        internal static void SetTimeScale(float scale)
        {
            if (!IsActive || !EditorApplication.isPlaying || float.IsNaN(scale) || float.IsInfinity(scale) || scale <= 0) return;
            SessionState.SetBool(Prefix + "ChangedTimeScale", true);
            Time.timeScale = scale;
        }

        internal static void RegisterViewport(EditorWindow owner, Rect screenRect)
        {
            if (!owner) return;
            viewportOwner = owner; viewportScreenRect = screenRect;
        }

        internal static void SetViewportPointerPosition(Vector2 screenPoint)
        {
            pointerInside = viewportScreenRect.Contains(screenPoint);
#if UNITY_EDITOR_WIN
            if (!relativePointerLocked && GetCursorPos(out var native))
            {
                float scale = Mathf.Max(.1f, EditorGUIUtility.pixelsPerPoint);
                nativeToGUIOffset = screenPoint - new Vector2(native.x, native.y) / scale;
                pointerCalibrated = true;
            }
#endif
        }

        internal static void ClearViewport(EditorWindow owner)
        {
            if (viewportOwner && viewportOwner != owner) return;
            SetViewportInputEnabled(false); viewportOwner = null; viewportScreenRect = default;
            pointerInside = false;
#if UNITY_EDITOR_WIN
            pointerCalibrated = false;
#endif
        }

        internal static void SetViewportInputEnabled(bool enabled)
        {
            resumeAfterInputUpdate = false;
            inputRequested = enabled;
            if (!enabled) SetPointerCaptured(false);
            RefreshInputGate();
        }

        internal static void RequestViewportControl()
        {
            if (!IsActive || !EditorApplication.isPlaying || EditorApplication.isPaused) return;
            // IMGUI may receive the focus click before the Input System processes it.
            // Keep gameplay suspended through that native update, then resume with
            // held buttons blocked until release. The focus click must never attack.
            resumeAfterInputUpdate = true;
        }

        internal static void BeginViewportControl()
        {
            // A new simulation starts with the pointer over the workbench's Play button,
            // so its first capture must not depend on hovering this viewport.
            startingViewportControl = true;
            try { SetViewportInputEnabled(true); }
            finally { startingViewportControl = false; }
        }

        internal static void UpdatePointerControl(int controlId)
        {
            if (PointerCaptured)
            {
                pointerControlId = controlId;
                GUIUtility.hotControl = controlId;
                // Native relative input does not need editor drag wrapping. Keep Unity's
                // mouse jumping as a fallback on platforms without native point capture.
                EditorGUIUtility.SetWantsMouseJumping(UsesRelativeMouseInput ? 0 : 1);
            }
            else ReleasePointerControl();
        }

        static void ReleasePointerControl()
        {
            if (pointerControlId != 0 && GUIUtility.hotControl == pointerControlId)
                GUIUtility.hotControl = 0;
            pointerControlId = 0;
        }

        static void SetPointerCaptured(bool captured)
        {
            if (PointerCaptured == captured) return;
            PointerCaptured = captured;
            if (captured) CaptureRelativePointer();
            else { ReleaseRelativePointer(); ReleasePointerControl(); }
            EditorGUIUtility.SetWantsMouseJumping(captured && !UsesRelativeMouseInput ? 1 : 0);
            viewportOwner?.Repaint();
        }

        static void CaptureRelativePointer()
        {
#if UNITY_EDITOR_WIN
            if (Application.isBatchMode || !GetClipCursor(out previousPointerClip)) return;
            // GUIToScreenPoint is in editor points; native cursor clipping uses physical
            // desktop pixels. The last uncaptured pointer event calibrates the DPI offset.
            float scale = Mathf.Max(.1f, EditorGUIUtility.pixelsPerPoint);
            Vector2 center = (viewportScreenRect.center - (pointerCalibrated ? nativeToGUIOffset : Vector2.zero)) * scale;
            int x = Mathf.RoundToInt(center.x), y = Mathf.RoundToInt(center.y);
            pointerLockRect = new NativeRect { left = x, top = y, right = x + 1, bottom = y + 1 };
            relativePointerLocked = ClipCursor(ref pointerLockRect);
            discardCaptureDelta = relativePointerLocked;
#endif
        }

        static void ReleaseRelativePointer()
        {
#if UNITY_EDITOR_WIN
            if (!relativePointerLocked) return;
            relativePointerLocked = discardCaptureDelta = false;
            // Do not overwrite a newer lock established by another foreground window.
            if (GetClipCursor(out var current) && !current.SameAs(pointerLockRect)) return;
            if (!ClipCursor(ref previousPointerClip)) ReleaseCursorClip(IntPtr.Zero);
#endif
        }

        static bool PointerWithinViewport()
        {
#if UNITY_EDITOR_WIN
            if (GetCursorPos(out var native))
            {
                float scale = Mathf.Max(.1f, EditorGUIUtility.pixelsPerPoint);
                return viewportScreenRect.Contains(new Vector2(native.x, native.y) / scale +
                    (pointerCalibrated ? nativeToGUIOffset : Vector2.zero));
            }
#endif
            return pointerInside && EditorWindow.mouseOverWindow == viewportOwner;
        }

        static void BeforeInputUpdate() => RefreshInputGate();
        static void AfterInputUpdate()
        {
            if (InputState.currentUpdateType == InputUpdateType.Editor ||
                InputState.currentUpdateType == InputUpdateType.BeforeRender) return;
            if (resumeAfterInputUpdate) { SetViewportInputEnabled(true); return; }
#if UNITY_EDITOR_WIN
            if (!PointerCaptured || !relativePointerLocked) return;
            // Capture can move the native pointer to the viewport center. Discard that
            // first update, then use raw relative delta regardless of desktop position.
            if (discardCaptureDelta) { discardCaptureDelta = false; return; }
            if (Mouse.current == null) return;
            Vector2 delta = Mouse.current.delta.ReadValue();
            CombatSimulationHost.Active?.CameraController?.QueueMouseLook(new Vector2(delta.x, -delta.y));
#endif
        }
        static void RefreshInputGate()
        {
            // This editor hook also runs during ordinary Play and runtime tests. Only an
            // owned simulation session may take control of its host's gameplay input.
            if (!IsActive) return;
            var host = CombatSimulationHost.Active;
            // 直接 Play 路由：Game View 拥有输入，宿主自行开启并管理；不由编辑器视口门控。
            if (host && host.directPlay) return;
            bool enabled = IsActive && EditorApplication.isPlaying && !EditorApplication.isPaused &&
                inputRequested && viewportOwner && UnityEditorInternal.InternalEditorUtility.isApplicationActive && EditorWindow.focusedWindow == viewportOwner &&
                viewportScreenRect.width > 0 && (startingViewportControl || PointerCaptured || PointerWithinViewport());
            if (!enabled) inputRequested = false;
            if (host)
            {
                host.CameraController?.SetExternalMouseLook(true);
                host.SetGameplayInputEnabled(enabled);
            }
            SetPointerCaptured(enabled && host && host.CameraController && host.CameraController.WantsMouseCapture);
        }

        static void Update()
        {
            if (!IsActive) return;
            if (EditorApplication.isPlaying)
            {
                if (!trialInput) InstallInputSettings();
                RefreshInputGate();
                if (CombatSimulationHost.Active && CombatSimulationHost.Active.Player && CombatSimulationHost.Active.Player.Runner != null) return;
                if (CombatSimulationHost.Active && !CombatSimulationHost.Active.Player && EditorApplication.timeSinceStartup - startupTime > 1)
                { Stop(); SetStatus("模拟角色初始化失败，已结束 Play。请查看 Console 中的角色 Prefab 配置问题。"); return; }
                if (EditorApplication.timeSinceStartup - startupTime > 20)
                { Stop(); SetStatus("模拟场景初始化失败，已结束 Play。请查看 Unity Console。"); }
            }
            else if (!EditorApplication.isPlayingOrWillChangePlaymode)
            { Cleanup(); SetStatus("模拟已结束"); }
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (!IsActive) return;
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                startupTime = EditorApplication.timeSinceStartup;
                InstallInputSettings(); SetViewportInputEnabled(false);
                AudioListener.pause = SessionState.GetBool(Prefix + "AudioPaused", false);
                SetStatus("模拟运行中；Esc 释放鼠标后可操作调试工具。");
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            { SetViewportInputEnabled(false); RestoreInputSettings(); }
            else if (state == PlayModeStateChange.EnteredEditMode)
            { Cleanup(); SetStatus("模拟已结束"); }
        }

        static void RecoverSession()
        {
            if (!IsActive) return;
            if (EditorApplication.isPlaying) { InstallInputSettings(); SetViewportInputEnabled(false); }
            else if (!EditorApplication.isPlayingOrWillChangePlaymode) Cleanup();
        }

        static void InstallInputSettings()
        {
            if (trialInput || !IsActive || !EditorApplication.isPlaying) return;
            originalInput = ResolveBaselineInputSettings();
            if (!originalInput)
            {
                originalInput = InputSystem.settings;
                SessionState.SetInt(Prefix + "InputId", originalInput.GetInstanceID());
                SessionState.SetString(Prefix + "InputPath", AssetDatabase.GetAssetPath(originalInput));
                SessionState.SetInt(Prefix + "InputFlags", (int)originalInput.hideFlags);
                if (!SessionState.GetBool(Prefix + "InputFallbackReported", false))
                {
                    SessionState.SetBool(Prefix + "InputFallbackReported", true);
                    CombatRuntimeConsole.Report(null, CombatRuntimeDiagnosticSeverity.Warning,
                        "模拟前的临时输入设置未能跨 Domain Reload 保留，已沿用当前输入设置。模拟仍使用独立副本，项目输入资产不会被修改。");
                }
            }
            trialInput = UnityEngine.Object.Instantiate(originalInput);
            trialInput.name = "战斗模拟临时输入设置";
            trialInput.hideFlags = HideFlags.HideAndDontSave;
            trialInput.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            trialInput.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            ProtectBaselineInputSettings();
            InputSystem.settings = trialInput;
            Application.runInBackground = true;
        }

        static void RestoreInputSettings()
        {
            var original = ResolveBaselineInputSettings();
            if (original && (!trialInput || InputSystem.settings == trialInput)) InputSystem.settings = original;
            if (trialInput) UnityEngine.Object.DestroyImmediate(trialInput);
            if (original) original.hideFlags = (HideFlags)SessionState.GetInt(Prefix + "InputFlags", (int)original.hideFlags);
            trialInput = null; originalInput = null;
        }

        static void ProtectBaselineInputSettings()
        {
            // InputManager destroys a replaced default settings object whose flags equal HideAndDontSave.
            // Keep DontUnloadUnusedAsset for domain reload, and restore the exact flags when returning it.
            if (originalInput && originalInput.hideFlags == HideFlags.HideAndDontSave)
                originalInput.hideFlags &= ~HideFlags.NotEditable;
        }

        static InputSettings ResolveBaselineInputSettings()
        {
            if (originalInput) return originalInput;
            var original = EditorUtility.InstanceIDToObject(SessionState.GetInt(Prefix + "InputId", 0)) as InputSettings;
            string path = SessionState.GetString(Prefix + "InputPath", "");
            return original ? original : (string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<InputSettings>(path));
        }

        static void BeforeReload()
        {
            if (!IsActive) return;
            SetViewportInputEnabled(false); RestoreInputSettings();
        }
        static void OnQuitting() { if (IsActive) Cleanup(); }

        internal static bool IsOwnedTemporaryScenePath(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(FolderPrefix, StringComparison.Ordinal) ||
                !path.EndsWith("/CombatSimulation.unity", StringComparison.Ordinal)) return false;
            string token = path.Substring(FolderPrefix.Length, path.Length - FolderPrefix.Length - "/CombatSimulation.unity".Length);
            return token.Length == 32 && Guid.TryParseExact(token, "N", out _);
        }

        static void Cleanup()
        {
            if (!IsActive || restoring) return;
            restoring = true;
            try
            {
                SetViewportInputEnabled(false); RestoreInputSettings();
                Application.runInBackground = SessionState.GetBool(Prefix + "RunInBackground", false);
                AudioListener.pause = SessionState.GetBool(Prefix + "AudioPaused", false);
                if (SessionState.GetBool(Prefix + "ChangedTimeScale", false))
                    Time.timeScale = SessionState.GetFloat(Prefix + "PreviousTimeScale", 1);
                SessionState.EraseBool(Prefix + "ChangedTimeScale");
                SessionState.EraseFloat(Prefix + "PreviousTimeScale");
                EditorSceneManager.playModeStartScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(SessionState.GetString(Prefix + "PreviousStartScene", ""));
                EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)SessionState.GetInt(Prefix + "Options", 0);
                EditorSettings.enterPlayModeOptionsEnabled = SessionState.GetBool(Prefix + "OptionsEnabled", false);
                string path = SessionState.GetString(Prefix + "Scene", "");
                SessionState.SetBool(Prefix + "Owned", false);
                viewportOwner = null; inputRequested = pointerInside = false;
                if (IsOwnedTemporaryScenePath(path))
                {
                    string folder = Path.GetDirectoryName(path).Replace('\\', '/');
                    string absolute = Path.GetFullPath(Path.Combine(Application.dataPath, "..", folder));
                    string assetsRoot = Path.GetFullPath(Application.dataPath) + Path.DirectorySeparatorChar;
                    if (absolute.StartsWith(assetsRoot, StringComparison.OrdinalIgnoreCase)) AssetDatabase.DeleteAsset(folder);
                }
                SessionState.EraseString(Prefix + "Scene"); SessionState.EraseString(Prefix + "PreviousStartScene");
                SessionState.EraseInt(Prefix + "InputId"); SessionState.EraseString(Prefix + "InputPath");
                SessionState.EraseInt(Prefix + "InputFlags");
                SessionState.EraseBool(Prefix + "InputFallbackReported");
            }
            finally { restoring = false; }
        }

        static void SetStatus(string value)
        { SessionState.SetString(Prefix + "Status", value); Changed?.Invoke(); }
    }
}
