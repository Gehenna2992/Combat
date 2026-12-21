using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    /// <summary>A view and debug surface for the actual Play Mode actors, never a second combat simulation.</summary>
    public sealed class CombatSimulationWindow : EditorWindow
    {
        /// <summary>Called before painting the simulation camera, with the fitted viewport in GUI points.</summary>
        public static event Action<CombatSimulationHost, Rect> PreparingViewport;
        /// <summary>Called after painting the simulation camera. Handlers can draw over the fitted viewport.</summary>
        public static event Action<CombatSimulationHost, Rect> DrawingViewportOverlay;

        [SerializeField] CombatActionSet playerSet;
        [SerializeField] GameObject playerPrefab;
        [SerializeField] CombatEnemyDefinition enemyDefinition;
        [SerializeField] GameObject enemyPrefab;
        [SerializeField] bool startWithConfiguredEnemy = true;
        [SerializeField] bool lockHealthOnSpawn;
        [SerializeField] float targetDistance = 2, lightIntensity = 1;
        [SerializeField] bool ownsSession;
        [SerializeField] bool captureOnStart;
        [SerializeField] bool showDebug;
        [SerializeField] bool showEnvironment = true, showEnemySpawn, showPosition = true;
        [SerializeField] bool showCamera;
        [SerializeField] string buffFilter = "";
        [SerializeField] string command = "\\CharactorInfo";
        [SerializeField] int targetId;
        ToolbarButton pauseButton, stepButton, resetButton, endButton;
        ToolbarMenu timeScaleMenu;
        float displayedTimeScale;
        ToolbarToggle debugToggle, consoleToggle;
        Label sessionStatus;
        VisualElement debugPane, consolePane;
        IMGUIContainer viewport;
        RenderTexture renderTexture, previousTexture;
        Camera renderedCamera;
        float previousAspect;
        Rect viewportScreenRect;
        Vector2 debugScroll, consoleScroll;
        bool reloading, showConsole, showActorSetup, autoScroll = true;
        int consoleRevision = -1;
        readonly List<BuffChoice> buffs = new List<BuffChoice>();
        int buffChoice;
        string operationMessage = "";
        CombatRuntimeDiagnosticSeverity operationSeverity;
        CombatActionActor previousPlayer;
        CombatActionActor poseTarget;
        Vector3 posePosition;
        float poseYaw;
        bool poseDirty;
        double nextRepaint;
        bool wasShaking;
        string renderError = "";
        Texture2D hiddenPointer;
        bool restorePointerOnGUI;
        readonly Dictionary<VisualElement, StyleCursor> pointerStyles = new Dictionary<VisualElement, StyleCursor>();
        // Unity exposes custom editor cursors through UI Toolkit, but its pointer cache
        // is empty when Play focuses this window before the first mouse movement.
        // Use the same view-scoped API to apply/release the cursor immediately.
        static readonly MethodInfo setViewCursor = typeof(EditorGUIUtility).GetMethod("SetCurrentViewCursor", BindingFlags.Static | BindingFlags.NonPublic);
        static readonly MethodInfo clearViewCursor = typeof(EditorGUIUtility).GetMethod("ClearCurrentViewCursor", BindingFlags.Static | BindingFlags.NonPublic);

        sealed class BuffChoice
        {
            public CombatEffectDefinition definition;
            public string label;
            public string searchable;
        }

        public static void Open(CombatActionSet set, GameObject prefab, CombatEnemyDefinition enemy = null,
            GameObject opponentPrefab = null, float distance = 2, float intensity = 1, bool startWithConfiguredEnemy = true)
        {
            var window = Resources.FindObjectsOfTypeAll<CombatSimulationWindow>().FirstOrDefault();
            if (!window) window = CreateInstance<CombatSimulationWindow>();
            if (CombatSimulationSession.IsActive)
            {
                // Opening the workbench's Play entry again should reveal the existing session.
                // Its serialized scene configuration must continue to describe the running actors.
                window.ownsSession = true;
                window.titleContent = new GUIContent("Play 模拟");
                window.Show(); CombatWindowControls.Restore(window); window.Focus(); window.RefreshControls();
                return;
            }
            window.playerSet = set; window.playerPrefab = prefab; window.enemyDefinition = enemy;
            window.enemyPrefab = opponentPrefab; window.targetDistance = distance; window.lightIntensity = intensity;
            window.startWithConfiguredEnemy = startWithConfiguredEnemy;
            window.titleContent = new GUIContent("Play 模拟");
            window.Show(); CombatWindowControls.Restore(window); window.Focus();
            window.LoadBuffChoices();
            window.StartSession();
            window.RefreshControls();
        }

        void StartSession()
        {
            captureOnStart = true;
            if (CombatSimulationSession.Start(playerSet, playerPrefab, startWithConfiguredEnemy ? enemyDefinition : null,
                startWithConfiguredEnemy ? enemyPrefab : null, targetDistance, lightIntensity)) ownsSession = true;
            else captureOnStart = false;
        }

        void OnEnable()
        {
            reloading = false; showConsole = false; wantsMouseMove = true;
            AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
            EditorApplication.update += EditorTick;
            CombatSimulationSession.Changed += RefreshControls;
            LoadBuffChoices();
        }

        void BeforeReload() => reloading = true;
        void OnDisable()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
            EditorApplication.update -= EditorTick;
            CombatSimulationSession.Changed -= RefreshControls;
            CombatSimulationSession.ClearViewport(this);
            SetPointerHidden(false);
            if (hiddenPointer) DestroyImmediate(hiddenPointer);
            hiddenPointer = null;
            ReleaseRenderTexture();
        }

        void OnDestroy()
        {
            if (!reloading && ownsSession) CombatSimulationSession.Stop();
        }

        void OnLostFocus()
        {
            CombatSimulationSession.ClearViewport(this);
            SetPointerHidden(false);
        }

        public void CreateGUI()
        {
            minSize = new Vector2(800, 520); titleContent = new GUIContent("Play 模拟");
            SetPointerHidden(false);
            rootVisualElement.Clear();
            var toolbar = new Toolbar { name = "模拟工具栏" };
            toolbar.style.height = StyleKeyword.Auto; toolbar.style.minHeight = 28; toolbar.style.flexWrap = Wrap.Wrap;
            pauseButton = new ToolbarButton(() =>
            {
                if (CombatSimulationSession.IsActive) CombatSimulationSession.SetPaused(!EditorApplication.isPaused);
                else StartSession();
            })
            { text = "暂停", name = "模拟暂停", tooltip = "暂停整个 Play 场景，包括动画、物理和敌人行为" };
            toolbar.Add(pauseButton);
            stepButton = new ToolbarButton(CombatSimulationSession.Step)
            { text = "单步", name = "模拟单步", tooltip = "暂停并推进一帧" }; toolbar.Add(stepButton);
            timeScaleMenu = new ToolbarMenu { name = "模拟倍率", tooltip = "调整本次模拟的游戏时间倍率" };
            displayedTimeScale = float.NaN;
            foreach (float scale in new[] { .25f, .5f, 1f })
                timeScaleMenu.menu.AppendAction(FormatTimeScale(scale), _ => CombatSimulationSession.SetTimeScale(scale),
                    _ => Time.timeScale == scale ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            toolbar.Add(timeScaleMenu);
            resetButton = new ToolbarButton(() => { CombatSimulationSession.Reset(); LoadBuffChoices(); })
            { text = "重置", name = "模拟重置", tooltip = "重新读取配置并重建角色、敌人、Buff 和场景状态" }; toolbar.Add(resetButton);
            endButton = new ToolbarButton(CombatSimulationSession.Stop)
            { text = "结束", name = "模拟结束", tooltip = "结束此临时 Play 会话，返回原工作场景" }; toolbar.Add(endButton);
            sessionStatus = new Label { name = "模拟状态" }; sessionStatus.style.flexGrow = 1;
            sessionStatus.style.minWidth = 120; sessionStatus.style.alignSelf = Align.Center; toolbar.Add(sessionStatus);
            debugToggle = new ToolbarToggle { text = "调试工具", value = showDebug, name = "显示模拟调试" }; toolbar.Add(debugToggle);
            debugToggle.RegisterValueChangedCallback(evt => SetDebugVisible(evt.newValue));
            consoleToggle = new ToolbarToggle { text = "Console", value = false, name = "显示模拟Console" }; toolbar.Add(consoleToggle);
            consoleToggle.RegisterValueChangedCallback(evt => SetConsoleVisible(evt.newValue));
            CombatWindowControls.Add(this, toolbar); rootVisualElement.Add(toolbar);
            CaptureUIInput(toolbar);

            var body = new VisualElement { name = "模拟主体" }; body.style.flexGrow = 1;
            body.style.flexDirection = FlexDirection.Row; rootVisualElement.Add(body);
            viewport = new IMGUIContainer(DrawViewport) { name = "模拟操作画面", focusable = true,
                tooltip = "启动后自动隐藏并捕获鼠标，移动鼠标转镜头；Esc 显示并释放鼠标，点击画面恢复操作。" };
            viewport.style.flexGrow = 1; viewport.style.minWidth = 360; body.Add(viewport);
            debugPane = new VisualElement { name = "模拟调试侧栏" };
            debugPane.style.width = 310; debugPane.style.minWidth = 260; debugPane.style.flexShrink = 0;
            debugPane.style.borderLeftWidth = 1; debugPane.style.borderLeftColor = new Color(.3f, .3f, .3f);
            debugPane.Add(new IMGUIContainer(DrawDebug) { name = "模拟调试配置" });
            debugPane[0].style.flexGrow = 1; body.Add(debugPane); CaptureUIInput(debugPane);

            consolePane = new VisualElement { name = "模拟Console" }; consolePane.style.height = 220;
            consolePane.style.flexShrink = 0; consolePane.style.borderTopWidth = 1;
            consolePane.style.borderTopColor = new Color(.3f, .3f, .3f); rootVisualElement.Add(consolePane);
            var consoleTools = new Toolbar(); consolePane.Add(consoleTools);
            var commandField = new TextField { name = "模拟Console指令", value = command,
                tooltip = "沿用游戏内 Console 指令，例如 \\CharactorAttack、\\Buff、\\Anim、\\EnemyAI；\\Help 查看全部指令" };
            commandField.style.flexGrow = 1;
            commandField.RegisterValueChangedCallback(evt => command = evt.newValue);
            commandField.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter) return;
                ExecuteCommand(); evt.StopImmediatePropagation();
            }); consoleTools.Add(commandField);
            consoleTools.Add(new ToolbarButton(ExecuteCommand) { text = "执行", name = "执行模拟Console指令" });
            consoleTools.Add(new ToolbarButton(() => CombatRuntimeConsole.Instance?.Session.Execute("\\Help")) { text = "帮助" });
            consoleTools.Add(new ToolbarButton(() => CombatRuntimeConsole.Instance?.Session.Clear()) { text = "清空" });
            var autoScrollToggle = new ToolbarToggle { text = "自动滚动", value = autoScroll };
            autoScrollToggle.RegisterValueChangedCallback(evt => autoScroll = evt.newValue); consoleTools.Add(autoScrollToggle);
            var consoleOutput = new IMGUIContainer(DrawConsole) { name = "模拟Console输出" };
            consoleOutput.style.flexGrow = 1; consolePane.Add(consoleOutput); CaptureUIInput(consolePane);
            SetDebugVisible(showDebug); SetConsoleVisible(false); RefreshControls();
        }

        static void CaptureUIInput(VisualElement element)
        {
            element.RegisterCallback<PointerDownEvent>(_ => CombatSimulationSession.SetViewportInputEnabled(false), TrickleDown.TrickleDown);
            element.RegisterCallback<FocusInEvent>(_ => CombatSimulationSession.SetViewportInputEnabled(false), TrickleDown.TrickleDown);
        }

        void SetDebugVisible(bool visible)
        {
            showDebug = visible;
            if (debugPane != null) debugPane.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            CombatSimulationSession.SetViewportInputEnabled(false);
        }
        void SetConsoleVisible(bool visible)
        {
            showConsole = visible;
            if (consolePane != null) consolePane.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (consoleToggle != null) consoleToggle.SetValueWithoutNotify(visible);
            CombatSimulationSession.SetViewportInputEnabled(false);
        }

        void EditorTick()
        {
            var host = CombatSimulationHost.Active;
            if (host && previousPlayer != host.Player)
            {
                previousPlayer = host.Player; targetId = host.Player ? host.Player.GetInstanceID() : 0;
                poseTarget = null; poseDirty = false;
                // Start tracking immediately so failures preceding the first Console opening are retained.
                if (host.Player && CombatRuntimeConsole.Instance)
                    CombatRuntimeConsole.Instance.Session.Execute("\\CharactorInfo " + targetId);
                operationMessage = "";
                // Unity normally focuses GameView when entering Play. Restore the actual trial window.
                Focus(); CombatSimulationSession.SetViewportInputEnabled(false);
            }
            CombatRuntimeConsole.Instance?.Session.Poll();
            var consoleSession = CombatRuntimeConsole.Instance?.Session;
            if (consoleSession != null && consoleRevision != consoleSession.Revision)
            { consoleRevision = consoleSession.Revision; if (autoScroll) consoleScroll.y = float.MaxValue; }
            if (CombatRuntimeConsole.Instance?.Session.CloseRequested == true)
            { SetConsoleVisible(false); CombatRuntimeConsole.Instance.Session.AcknowledgeClose(); }
            RefreshControls();
            bool shaking = host && !EditorApplication.isPaused && host.ViewCamera &&
                host.ViewCamera.TryGetComponent<CombatCameraShake>(out var shake) && shake.IsShaking;
            double now = EditorApplication.timeSinceStartup;
            // Repaint on both edges. Short impulses can lose their first swing at 30 Hz.
            if (now < nextRepaint && shaking == wasShaking) return;
            const double shakeInterval = 1.0 / 60;
            nextRepaint = shaking && wasShaking ? Math.Max(now, nextRepaint + shakeInterval) :
                now + (shaking ? shakeInterval : 1.0 / 30);
            wasShaking = shaking;
            Repaint();
        }

        void RefreshControls()
        {
            bool active = CombatSimulationSession.IsActive;
            pauseButton?.SetEnabled(active && EditorApplication.isPlaying || !active && !CombatSimulationSession.IsStarting && playerSet);
            stepButton?.SetEnabled(active && EditorApplication.isPlaying);
            timeScaleMenu?.SetEnabled(active && EditorApplication.isPlaying);
            resetButton?.SetEnabled(active && !CombatSimulationSession.IsStarting);
            endButton?.SetEnabled(active || CombatSimulationSession.IsStarting);
            if (pauseButton != null) pauseButton.text = !active ? "▶ Play" : EditorApplication.isPaused ? "继续" : "暂停";
            float timeScale = active && EditorApplication.isPlaying ? Time.timeScale : 1;
            if (timeScaleMenu != null && displayedTimeScale != timeScale)
            {
                displayedTimeScale = timeScale;
                timeScaleMenu.text = FormatTimeScale(timeScale);
            }
            if (sessionStatus != null) sessionStatus.text = CombatSimulationSession.Status;
        }

        static string FormatTimeScale(float scale) => scale.ToString("0.##", CultureInfo.InvariantCulture) + "×";

        void DrawViewport()
        {
            int controlId = GUIUtility.GetControlID("CombatSimulationPointer".GetHashCode(), FocusType.Passive);
            CombatSimulationSession.UpdatePointerControl(controlId);
            SetPointerHidden(CombatSimulationSession.PointerCaptured);
            var evt = Event.current;
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                captureOnStart = false;
                CombatSimulationSession.SetViewportInputEnabled(false); evt.Use();
            }
            var area = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            EditorGUI.DrawRect(area, new Color(.08f, .08f, .08f));
            var host = CombatSimulationHost.Active;
            if (!host || !host.ViewCamera)
            {
                CombatSimulationSession.ClearViewport(this);
                SetPointerHidden(false);
                var text = CombatSimulationSession.IsStarting ? "正在进入 Play 模拟…" : CombatSimulationSession.Status;
                GUI.Label(new Rect(area.x + 20, area.center.y - 35, area.width - 40, 70), text, CenteredMessageStyle());
                return;
            }
            EnsureRenderTexture(host.ViewCamera, area);
            if (!renderTexture) return;
            var picture = FittedPictureRect(area, (float)renderTexture.width / renderTexture.height);
            if (evt.type == EventType.Repaint)
            {
                PreparingViewport?.Invoke(host, picture);
                RenderViewportCamera();
            }
            GUI.DrawTexture(area, renderTexture, ScaleMode.ScaleToFit, false);
            if (!string.IsNullOrEmpty(renderError))
                GUI.Label(new Rect(area.x + 20, area.center.y - 35, area.width - 40, 70), renderError, CenteredMessageStyle());
            else if (evt.type == EventType.Repaint)
                DrawingViewportOverlay?.Invoke(host, picture);
            var screenOrigin = GUIUtility.GUIToScreenPoint(picture.position);
            viewportScreenRect = new Rect(screenOrigin, picture.size);
            CombatSimulationSession.RegisterViewport(this, viewportScreenRect);
            if (captureOnStart && ownsSession && host.Player && EditorApplication.isPlaying &&
                !EditorApplication.isPaused && focusedWindow == this && evt.type == EventType.Repaint)
            {
                captureOnStart = false;
                viewport.Focus();
                CombatSimulationSession.BeginViewportControl();
            }
            if (evt.isMouse || evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag)
                CombatSimulationSession.SetViewportPointerPosition(GUIUtility.GUIToScreenPoint(evt.mousePosition));
            if (evt.type == EventType.MouseDown && picture.Contains(evt.mousePosition))
            {
                Focus(); viewport.Focus();
                if (!host.GameplayInputEnabled)
                { CombatSimulationSession.RequestViewportControl(); evt.Use(); }
            }
            CombatSimulationSession.UpdatePointerControl(controlId);
            SetPointerHidden(CombatSimulationSession.PointerCaptured);
            if (host.GameplayInputEnabled && !CombatSimulationSession.UsesRelativeMouseInput &&
                (evt.type == EventType.MouseMove || evt.type == EventType.MouseDrag))
                host.CameraController?.QueueMouseLook(evt.delta * EditorGUIUtility.pixelsPerPoint);
            // Keep Editor mouse-up handling from releasing the viewport's hot control.
            // Combat buttons still reach the runtime through the Input System.
            if (CombatSimulationSession.PointerCaptured && (evt.type == EventType.MouseDown || evt.type == EventType.MouseUp))
                evt.Use();
            if (evt.type == EventType.Repaint)
            {
                var binding = host.Player?.actionSet?.inputProfile?.camera ?? new CombatCameraInputBinding();
                var hint = (host.GameplayInputEnabled ? "Esc 显示并释放鼠标" : "点击画面隐藏鼠标并继续操作") + " · " + CameraOperationHint(binding, host.CameraController && host.CameraController.FreeObserve);
                GUI.Label(new Rect(area.x + 12, area.yMax - 25, area.width - 24, 20), hint, EditorStyles.whiteMiniLabel);
            }
        }

        void SetPointerHidden(bool hidden)
        {
            // Cursor.visible controls GameView, not this EditorWindow. UI Toolkit
            // supports a transparent cursor scoped to the current editor view.
            if (!hidden)
            {
                restorePointerOnGUI |= pointerStyles.Count > 0;
                foreach (var entry in pointerStyles)
                {
                    // Removing an inline cursor alone does not immediately reset the
                    // editor's native cursor until the next pointer movement.
                    entry.Key.style.cursor = new UnityEngine.UIElements.Cursor();
                    entry.Key.style.cursor = entry.Value;
                }
                pointerStyles.Clear();
                if (restorePointerOnGUI && Event.current != null)
                {
                    // Focus loss can happen outside an IMGUI event. Keep the restore
                    // pending until this view paints again; clearing the custom cursor
                    // alone leaves its native image unchanged until mouse movement.
                    setViewCursor?.Invoke(null, new object[] { null, Vector2.zero, MouseCursor.Arrow });
                    clearViewCursor?.Invoke(null, null);
                    restorePointerOnGUI = false;
                }
                return;
            }
            restorePointerOnGUI = false;
            if (pointerStyles.Count > 0)
            {
                if (Event.current != null) setViewCursor?.Invoke(null, new object[] { hiddenPointer, Vector2.zero, MouseCursor.CustomCursor });
                return;
            }
            if (!hiddenPointer)
            {
                hiddenPointer = new Texture2D(32, 32, TextureFormat.RGBA32, false)
                { name = "模拟隐藏光标", hideFlags = HideFlags.HideAndDontSave };
                hiddenPointer.SetPixels32(new Color32[32 * 32]);
                hiddenPointer.Apply();
            }
            var cursor = new UnityEngine.UIElements.Cursor { texture = hiddenPointer, hotspot = Vector2.zero };
            // Cursor is not an inherited USS property. Cover the window's children
            // too: automatic capture can begin over the Play toolbar button.
            pointerStyles[rootVisualElement] = rootVisualElement.style.cursor;
            rootVisualElement.style.cursor = cursor;
            rootVisualElement.Query<VisualElement>().ForEach(element =>
            {
                pointerStyles[element] = element.style.cursor;
                element.style.cursor = cursor;
            });
            if (Event.current != null) setViewCursor?.Invoke(null, new object[] { hiddenPointer, Vector2.zero, MouseCursor.CustomCursor });
        }

        static string CameraOperationHint(CombatCameraInputBinding binding, bool free)
        {
            string Name(string path) => string.IsNullOrWhiteSpace(path) ? "未绑定" : UnityEngine.InputSystem.InputControlPath.ToHumanReadableString(path,
                UnityEngine.InputSystem.InputControlPath.HumanReadableStringOptions.OmitDevice);
            string activation = free || binding.holdToLook ? "按住 " + Name(binding.lookButtonPath) + " 转镜头" : "移动鼠标转镜头";
            if (string.IsNullOrWhiteSpace(binding.lookPath)) activation = "镜头转向已禁用";
            string zoom = string.IsNullOrWhiteSpace(binding.zoomPath) ? "" : " · " + Name(binding.zoomPath) + " 调整距离";
            return activation + zoom + (free ? " · 方向按键移动，" + Name(binding.freeUpPath) + "/" + Name(binding.freeDownPath) + " 升降" : " · 方向输入按镜头朝向移动");
        }

        static GUIStyle CenteredMessageStyle()
        {
            var style = new GUIStyle(EditorStyles.wordWrappedLabel) { alignment = TextAnchor.MiddleCenter };
            style.normal.textColor = Color.gray; return style;
        }

        internal static Rect FittedPictureRect(Rect area, float aspect)
        {
            if (aspect <= 0 || area.width <= 0 || area.height <= 0) return area;
            float width = Mathf.Min(area.width, area.height * aspect), height = Mathf.Min(area.height, area.width / aspect);
            return new Rect(area.center.x - width * .5f, area.center.y - height * .5f, width, height);
        }

        void EnsureRenderTexture(Camera camera, Rect area)
        {
            int width = Mathf.Clamp(Mathf.RoundToInt(area.width * EditorGUIUtility.pixelsPerPoint), 64, 4096);
            int height = Mathf.Clamp(Mathf.RoundToInt(area.height * EditorGUIUtility.pixelsPerPoint), 64, 4096);
            if (renderedCamera == camera && renderTexture && renderTexture.width == width && renderTexture.height == height) return;
            ReleaseRenderTexture(); renderedCamera = camera; previousTexture = camera.targetTexture; previousAspect = camera.aspect;
            renderTexture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            { name = "战斗 Play 模拟画面", hideFlags = HideFlags.HideAndDontSave };
            renderTexture.Create(); camera.targetTexture = renderTexture;
            camera.aspect = (float)width / height;
        }

        void RenderViewportCamera()
        {
            // GameView can stop rendering when hidden behind this window. Binding targetTexture
            // alone does not produce a frame; explicitly render without advancing gameplay time.
            var activeTarget = RenderTexture.active;
            try
            {
                if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null) renderedCamera.Render();
                else
                {
                    var request = new UnityEngine.Rendering.RenderPipeline.StandardRequest { destination = renderTexture };
                    if (!UnityEngine.Rendering.RenderPipeline.SupportsRenderRequest(renderedCamera, request))
                        throw new NotSupportedException("当前渲染管线不支持独立相机画面，请使用支持 StandardRequest 的渲染管线。");
                    UnityEngine.Rendering.RenderPipeline.SubmitRenderRequest(renderedCamera, request);
                }
                renderError = "";
            }
            catch (Exception exception)
            {
                string message = "模拟画面无法渲染：" + exception.Message;
                if (renderError != message) Report(CombatSimulationHost.Active?.Player, message, CombatRuntimeDiagnosticSeverity.Error);
                renderError = message;
            }
            finally { RenderTexture.active = activeTarget; }
        }

        void ReleaseRenderTexture()
        {
            if (renderedCamera && renderedCamera.targetTexture == renderTexture)
            { renderedCamera.targetTexture = previousTexture; renderedCamera.aspect = previousAspect; }
            renderedCamera = null; previousTexture = null; renderError = "";
            if (renderTexture) { renderTexture.Release(); DestroyImmediate(renderTexture); }
            renderTexture = null;
        }

        CombatActionActor[] Actors()
        {
            var host = CombatSimulationHost.Active;
            if (!host) return Array.Empty<CombatActionActor>();
            return (host.Player ? new[] { host.Player } : Array.Empty<CombatActionActor>())
                .Concat(host.Enemies.Where(actor => actor)).ToArray();
        }

        void DrawDebug()
        {
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            bool previousWideMode = EditorGUIUtility.wideMode;
            EditorGUIUtility.labelWidth = 85; EditorGUIUtility.wideMode = true;
            try { DrawDebugContents(); }
            finally { EditorGUIUtility.labelWidth = previousLabelWidth; EditorGUIUtility.wideMode = previousWideMode; }
        }

        void DrawDebugContents()
        {
            using (var scroll = new EditorGUILayout.ScrollViewScope(debugScroll))
            {
                debugScroll = scroll.scrollPosition;
                GUILayout.Space(8);
                var host = CombatSimulationHost.Active;
                using (new EditorGUI.DisabledScope(!host))
                {
                    DrawSpawnControls(host);
                    GUILayout.Space(4);
                    DrawTargetControls(host);
                    GUILayout.Space(4);
                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        DrawCameraDebug(host);
                        showEnvironment = EditorGUILayout.Foldout(showEnvironment, "场地", true, EditorStyles.foldoutHeader);
                        if (showEnvironment)
                        {
                            EditorGUI.BeginChangeCheck();
                            float intensity = EditorGUILayout.Slider(new GUIContent("光源强度", "主光与补光同步调整；1 为标准强度，0 关闭灯光。暂停时也即时生效。"),
                                host ? host.LightIntensity : lightIntensity, 0, 8);
                            if (EditorGUI.EndChangeCheck() && host) host.SetLightIntensity(intensity);
                            if (GUILayout.Button("恢复启动强度") && host) host.SetLightIntensity(lightIntensity);
                        }
                    }
                }
                GUILayout.Space(4);
                showActorSetup = EditorGUILayout.Foldout(showActorSetup, "角色配置", true);
                if (showActorSetup)
                {
                    using (new EditorGUI.DisabledScope(CombatSimulationSession.IsActive || CombatSimulationSession.IsStarting))
                        playerPrefab = (GameObject)EditorGUILayout.ObjectField("角色 Prefab", playerPrefab, typeof(GameObject), false);
                    EditorGUILayout.LabelField(CombatSimulationSession.IsActive ? "结束模拟后可更换角色 Prefab。" : "未指定 Prefab 时使用临时训练角色。", EditorStyles.wordWrappedMiniLabel);
                }
            }
            if (!string.IsNullOrEmpty(operationMessage))
                EditorGUILayout.HelpBox(operationMessage, operationSeverity == CombatRuntimeDiagnosticSeverity.Error
                    ? MessageType.Error : operationSeverity == CombatRuntimeDiagnosticSeverity.Warning ? MessageType.Warning : MessageType.Info);
        }

        void DrawSpawnControls(CombatSimulationHost host)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                using (new EditorGUI.DisabledScope(!host || !host.Player))
                {
                    if (GUILayout.Button(new GUIContent("生成敌人", "使用生成设置的敌人配置和 Prefab。")))
                        SelectSpawnedTarget(host.SpawnEnemy(enemyDefinition, enemyPrefab, lockHealthOnSpawn), "敌人生成失败，请检查敌人配置与 Console。");
                    if (GUILayout.Button(new GUIContent("生成木桩", "使用生成设置的敌人模型和动作集，保持待机并播放配置的受击动作。")))
                        SelectSpawnedTarget(host.SpawnTrainingDummy(enemyDefinition, enemyPrefab, lockHealthOnSpawn),
                            "木桩生成失败，请检查敌人配置与 Console。");
                }
                lockHealthOnSpawn = EditorGUILayout.ToggleLeft(new GUIContent("生成时锁血", "新生成的敌人和木桩会锁定生命值，并保留命中与受击反馈。"), lockHealthOnSpawn);
                showEnemySpawn = EditorGUILayout.Foldout(showEnemySpawn, "生成设置", true);
                if (!showEnemySpawn) return;
                enemyDefinition = (CombatEnemyDefinition)EditorGUILayout.ObjectField("敌人配置", enemyDefinition, typeof(CombatEnemyDefinition), false);
                enemyPrefab = (GameObject)EditorGUILayout.ObjectField("敌人模型 / Prefab", enemyPrefab, typeof(GameObject), false);
                EditorGUI.BeginChangeCheck();
                float distance = EditorGUILayout.Slider(new GUIContent("生成距离", "敌人和木桩距玩家的距离（米），也用于“放到玩家前方”。"),
                    host ? host.targetDistance : targetDistance, .5f, 20);
                if (EditorGUI.EndChangeCheck() && host) host.targetDistance = distance;
                if (!enemyDefinition) EditorGUILayout.LabelField("选择敌人配置可使用该敌人的动作集和受击动画。", EditorStyles.wordWrappedMiniLabel);
            }
        }

        void SelectSpawnedTarget(CombatActionActor spawned, string failureMessage)
        {
            if (spawned)
            {
                targetId = spawned.GetInstanceID();
                Report(spawned, "已生成「" + spawned.name + "」。");
            }
            else Report(null, failureMessage, CombatRuntimeDiagnosticSeverity.Warning);
            GUIUtility.ExitGUI();
        }

        void DrawTargetControls(CombatSimulationHost host)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("操作对象", EditorStyles.boldLabel);
                var actors = Actors();
                if (actors.Length == 0)
                {
                    EditorGUILayout.LabelField(host ? "角色正在初始化…" : "启动模拟后可选择角色。", EditorStyles.wordWrappedLabel);
                    return;
                }

                int index = Math.Max(0, Array.FindIndex(actors, actor => actor.GetInstanceID() == targetId));
                int picked = EditorGUILayout.Popup("角色", index, actors.Select(actor => ActorName(actor, host)).ToArray());
                var target = actors[Mathf.Clamp(picked, 0, actors.Length - 1)];
                targetId = target.GetInstanceID();
                if (picked != index) GUIUtility.ExitGUI();
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(target == host.Player))
                        if (GUILayout.Button("移除选中"))
                        {
                            string name = target.name;
                            host.RemoveEnemy(target);
                            var next = host.Enemies.FirstOrDefault(actor => actor) ?? host.Player;
                            targetId = next ? next.GetInstanceID() : 0;
                            Report(host.Player, "已移除「" + name + "」。");
                            GUIUtility.ExitGUI();
                        }
                    using (new EditorGUI.DisabledScope(host.Enemies.Count == 0))
                        if (GUILayout.Button(new GUIContent("清空敌人", "移除当前模拟中的所有敌人和木桩。")))
                        {
                            host.ClearEnemies();
                            targetId = host.Player ? host.Player.GetInstanceID() : 0;
                            Report(host.Player, "已清空敌人和木桩。");
                            GUIUtility.ExitGUI();
                        }
                }

                GUILayout.Space(6);
                DrawActorHealth(target, host);
                if (target.Runner is CombatActionRunner runner)
                {
                    if (runner.Effects.TryGetAttribute(CombatAttributeKeys.DamageMultiplier, out float attack))
                        EditorGUILayout.LabelField("攻击力（造成伤害倍率）", $"×{attack:0.##}");
                    string poise = $"{runner.Poise:0.##} / {runner.MaximumPoise:0.##}";
                    if (runner.PoiseRecoveryRemaining > 0) poise += $"（{runner.PoiseRecoveryRemaining:F2} 秒后回满）";
                    EditorGUILayout.LabelField("当前韧性 / 上限", poise);
                }
                string action = target.health <= 0 ? "生命耗尽" : target.Runner?.Current?.Definition.displayName ?? "待机";
                EditorGUILayout.LabelField("当前动作", action);
                if (target != host.Player)
                {
                    bool idle = host.IsEnemyIdle(target);
                    bool nextIdle;
                    bool hasBrain = target.Runner?.EnemyBrain != null;
                    using (new EditorGUI.DisabledScope(!hasBrain))
                        nextIdle = EditorGUILayout.Toggle("待机（停止 AI）", idle);
                    if (!hasBrain) EditorGUILayout.LabelField("此目标没有行为树，保持待机。", EditorStyles.wordWrappedMiniLabel);
                    if (nextIdle != idle) { host.SetEnemyIdle(target, nextIdle); Report(target, nextIdle ? "已切换为待机。" : "已恢复 AI 决策。"); }
                }
                GUILayout.Space(6);
                EditorGUILayout.LabelField("Buff", EditorStyles.boldLabel);
                DrawBuffs(target, host);
                GUILayout.Space(6);
                DrawActorPosition(target, host);
            }
        }

        void DrawActorHealth(CombatActionActor target, CombatSimulationHost host)
        {
            using (new EditorGUI.DisabledScope(target.Effects == null))
            {
                EditorGUI.BeginChangeCheck();
                float health = EditorGUILayout.DelayedFloatField(new GUIContent("生命值", "输入数值并按 Enter 应用，可在锁血时手动修改。"), target.health);
                if (EditorGUI.EndChangeCheck() && !host.TrySetActorHealth(target, health))
                    Report(target, "生命值修改失败，请输入有效数值。", CombatRuntimeDiagnosticSeverity.Warning);

                EditorGUI.BeginChangeCheck();
                bool locked = EditorGUILayout.ToggleLeft(new GUIContent("锁血（保留受击）", "冻结当前生命值，仍可触发已配置的受击动画、击退和 Buff。"), target.SimulationHealthLocked);
                if (EditorGUI.EndChangeCheck()) host.SetActorHealthLocked(target, locked);
            }
        }

        void ReadActorPose(CombatActionActor target, CombatSimulationHost host)
        {
            poseTarget = target; poseDirty = false;
            host.TryGetActorPose(target, out posePosition, out poseYaw);
        }

        void DrawActorPosition(CombatActionActor target, CombatSimulationHost host)
        {
            if (poseTarget != target)
            {
                GUI.FocusControl(null);
                ReadActorPose(target, host);
            }
            showPosition = EditorGUILayout.Foldout(showPosition, "位置设置", true);
            if (!showPosition) return;
            // Keep a stable draft while typing, even when AI/root motion is still moving the actor.
            bool editingPose = (GUI.GetNameOfFocusedControl() ?? "").StartsWith("模拟位置", StringComparison.Ordinal);
            if (!poseDirty && !editingPose) ReadActorPose(target, host);
            EditorGUILayout.LabelField("世界位置（米）", EditorStyles.miniLabel);
            EditorGUI.BeginChangeCheck();
            posePosition = DrawPositionCoordinates(posePosition);
            GUI.SetNextControlName("模拟位置朝向");
            poseYaw = EditorGUILayout.FloatField(new GUIContent("朝向 Y（°）", "角色实例根对象的世界 Y 轴旋转；0 朝向世界 +Z，90 朝向 +X。"), poseYaw);
            if (EditorGUI.EndChangeCheck()) poseDirty = true;
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(!poseDirty))
                    if (GUILayout.Button("应用位置")) ApplyActorPose(target, host, posePosition, poseYaw);
                if (GUILayout.Button(new GUIContent("读取当前位置", "丢弃未应用的输入，并读取当前运行位置。")))
                { GUI.FocusControl(null); ReadActorPose(target, host); }
            }
            if (target != host.Player)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("放到玩家前方") && host.Player && host.TryGetActorPose(target, out _, out var rootYaw))
                    {
                        Vector3 forward = host.Player.transform.forward; forward.y = 0;
                        forward = forward.sqrMagnitude > .0001f ? forward.normalized : Vector3.forward;
                        Vector3 placement = host.Player.transform.position + forward * Mathf.Clamp(host.targetDistance, .5f, 20);
                        ApplyActorPose(target, host, placement, RootYawFacingDirection(rootYaw, target.transform.eulerAngles.y, -forward));
                    }
                    if (GUILayout.Button("面向玩家") && host.Player && host.TryGetActorPose(target, out var position, out var yaw))
                    {
                        Vector3 direction = host.Player.transform.position - target.transform.position; direction.y = 0;
                        ApplyActorPose(target, host, position, RootYawFacingDirection(yaw, target.transform.eulerAngles.y, direction));
                    }
                }
                EditorGUILayout.LabelField("精确摆位建议先暂停或设为待机；继续运行后，AI 和动作位移仍会生效。", EditorStyles.wordWrappedMiniLabel);
                DrawTargetMotion(target, host);
            }
        }

        void DrawTargetMotion(CombatActionActor target, CombatSimulationHost host)
        {
            host.GetTargetMotion(target, out var offset, out var velocity);
            GUILayout.Space(4);
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.LabelField(new GUIContent("目标位置偏移（米）", "沿世界 X、Y、Z 轴移动当前选中的目标。"), EditorStyles.miniLabel);
            offset = EditorGUILayout.Vector3Field(GUIContent.none, offset);
            EditorGUILayout.LabelField(new GUIContent("目标移动速度（米／秒）", "运行期间沿世界 X、Y、Z 轴持续移动当前选中的目标。"), EditorStyles.miniLabel);
            velocity = EditorGUILayout.Vector3Field(GUIContent.none, velocity);
            if (EditorGUI.EndChangeCheck())
            {
                if (host.TrySetTargetMotion(target, offset, velocity, out var reason)) ReadActorPose(target, host);
                else Report(target, reason, CombatRuntimeDiagnosticSeverity.Warning);
            }
            if (GUILayout.Button(new GUIContent("重置目标位置与移动", "停止移动，并回到首次调整偏移或速度前的位置。")))
            {
                GUI.FocusControl(null);
                if (host.TryResetTargetMotion(target, out var reason)) ReadActorPose(target, host);
                else Report(target, reason, CombatRuntimeDiagnosticSeverity.Warning);
            }
        }

        void DrawCameraDebug(CombatSimulationHost host)
        {
            showCamera = EditorGUILayout.Foldout(showCamera, "镜头", true, EditorStyles.foldoutHeader);
            var camera = host ? host.CameraController : null;
            if (!showCamera || !camera) return;
            using (new EditorGUI.IndentLevelScope())
            {
                EditorGUILayout.LabelField("配置", camera.ProfileName, EditorStyles.wordWrappedMiniLabel);
                EditorGUI.BeginChangeCheck();
                int mode = EditorGUILayout.Popup("观察模式", camera.FreeObserve ? 1 : 0, new[] { "跟随角色", "自由观察" });
                if (EditorGUI.EndChangeCheck()) host.SetFreeObserve(mode == 1);
                if (!camera.FreeObserve)
                {
                    var settings = camera.EffectiveProfile;
                    EditorGUI.BeginChangeCheck();
                    float distance = EditorGUILayout.Slider("跟随距离", camera.Distance, settings ? settings.minDistance : 1, settings ? settings.maxDistance : 12);
                    if (EditorGUI.EndChangeCheck()) camera.SetDistance(distance);
                    var enemies = host.Enemies.Where(actor => actor && actor.health > 0).ToArray();
                    var choices = new[] { "不锁定" }.Concat(enemies.Select(actor => actor.name)).ToArray();
                    int index = Array.FindIndex(enemies, actor => actor.transform == camera.LockTarget) + 1;
                    EditorGUI.BeginChangeCheck(); int selected = EditorGUILayout.Popup("锁定敌人", index, choices);
                    if (EditorGUI.EndChangeCheck()) { camera.SetLockTarget(selected == 0 ? null : enemies[selected - 1].transform); camera.Evaluate(0); }
                }
                else EditorGUILayout.LabelField("角色输入暂时挂起；按住转镜头键并用方向按键及 Q/E 自由移动。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("重置视角并重新读取配置")) { camera.ResetView(); host.SetFreeObserve(false); }
                EditorGUILayout.LabelField("仅影响本次模拟；距离、锁敌和观察模式不会写回镜头资产。", EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.Space(5);
        }

        static Vector3 DrawPositionCoordinates(Vector3 value)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                float previousWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = 13;
                try
                {
                    GUI.SetNextControlName("模拟位置X"); value.x = EditorGUILayout.FloatField("X", value.x);
                    GUI.SetNextControlName("模拟位置Y"); value.y = EditorGUILayout.FloatField("Y", value.y);
                    GUI.SetNextControlName("模拟位置Z"); value.z = EditorGUILayout.FloatField("Z", value.z);
                }
                finally { EditorGUIUtility.labelWidth = previousWidth; }
            }
            return value;
        }

        static float RootYawFacingDirection(float rootYaw, float actorYaw, Vector3 direction)
        {
            direction.y = 0;
            if (direction.sqrMagnitude < .0001f) return rootYaw;
            // AI may rotate a child Actor independently of its Prefab root.
            float desired = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            return Mathf.Repeat(rootYaw + Mathf.DeltaAngle(actorYaw, desired), 360);
        }

        void ApplyActorPose(CombatActionActor target, CombatSimulationHost host, Vector3 position, float yaw)
        {
            GUI.FocusControl(null);
            if (host.TrySetActorPose(target, position, yaw, out var reason))
            { ReadActorPose(target, host); Report(target, "已调整「" + target.name + "」的位置与朝向。"); }
            else Report(target, "位置调整失败：" + reason, CombatRuntimeDiagnosticSeverity.Warning);
            Repaint();
        }

        static string ActorName(CombatActionActor actor, CombatSimulationHost host)
            => (actor == host.Player ? "自身 · " : "敌人 · ") + actor.name + "（" + actor.GetInstanceID() + "）";

        void DrawBuffs(CombatActionActor target, CombatSimulationHost host)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                buffFilter = EditorGUILayout.TextField(new GUIContent("搜索 Buff", "按中文名称、英文别名或库名称搜索"), buffFilter);
                if (EditorGUI.EndChangeCheck()) buffChoice = 0;
                if (GUILayout.Button(new GUIContent("↻", "刷新项目 Buff 列表"), GUILayout.Width(25))) LoadBuffChoices();
            }
            var matches = buffs.Where(item => MatchWords(item.searchable, buffFilter)).ToList();
            buffChoice = Mathf.Clamp(buffChoice, 0, Math.Max(0, matches.Count - 1));
            var labels = matches.Count > 0 ? matches.Select(item => item.label).ToArray()
                : new[] { buffs.Count == 0 ? "项目的技能与状态库中没有 Buff" : "没有匹配的 Buff" };
            using (new EditorGUI.DisabledScope(matches.Count == 0))
                buffChoice = EditorGUILayout.Popup("状态效果", buffChoice, labels);
            using (new EditorGUI.DisabledScope(matches.Count == 0 || target.Effects == null))
            {
                if (GUILayout.Button("对选中角色施加 Buff"))
                {
                    ApplyDebugBuff(target, host, matches[buffChoice].definition);
                    GUIUtility.ExitGUI();
                }
            }
            GUILayout.Space(6);
            var snapshot = target.Effects?.GetSnapshot();
            if (snapshot == null || snapshot.Effects.Count == 0)
                EditorGUILayout.LabelField("当前没有持续 Buff。", EditorStyles.wordWrappedMiniLabel);
            else foreach (var effect in snapshot.Effects)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    string time = effect.DurationMode == CombatEffectDurationMode.Infinite ? "持续" : effect.Remaining.ToString("0.0") + "s";
                    var label = new GUIContent(effect.DisplayName + " ×" + effect.Stacks + " · " + time, "移除此运行中实例；不修改 Buff 定义。");
                    EditorGUILayout.LabelField(label, EditorStyles.wordWrappedMiniLabel);
                    if (GUILayout.Button("移除", GUILayout.Width(44)))
                    {
                        bool removed = target.Effects.Remove(effect.Handle);
                        Report(target, removed ? "已移除「" + target.name + "」的 Buff「" + effect.DisplayName + "」。"
                            : "「" + target.name + "」的 Buff「" + effect.DisplayName + "」已失效。");
                        GUIUtility.ExitGUI();
                    }
                }
            }
        }

        void ApplyDebugBuff(CombatActionActor target, CombatSimulationHost host, CombatEffectDefinition definition)
        {
            var source = host.Player;
            // Combat actions use their source runner as the stack owner.
            object owner = (object)(source ? source.Runner : null) ?? host;
            var handle = target.Effects.Apply(definition, owner, 0, source, out var reason);
            string operation = "对「" + target.name + "」施加 Buff「" + definition.displayName + "」";
            Report(target, handle > 0 ? operation + "成功。" : operation + "失败。" + reason,
                handle > 0 ? CombatRuntimeDiagnosticSeverity.Information : CombatRuntimeDiagnosticSeverity.Warning);
        }

        void LoadBuffChoices()
        {
            buffs.Clear();
            foreach (var guid in AssetDatabase.FindAssets("t:CombatAbilityLibrary"))
            {
                var library = AssetDatabase.LoadAssetAtPath<CombatAbilityLibrary>(AssetDatabase.GUIDToAssetPath(guid));
                if (!library || library.effects == null) continue;
                foreach (var effect in library.effects.Where(effect => effect != null))
                {
                    string libraryName = string.IsNullOrWhiteSpace(library.displayName) ? library.name : library.displayName;
                    buffs.Add(new BuffChoice { definition = effect, label = effect.displayName + " · " + libraryName,
                        searchable = effect.displayName + " " + effect.aliases + " " + effect.id + " " + libraryName + " " + library.aliases });
                }
            }
            buffs.Sort((left, right) => string.Compare(left.label, right.label, StringComparison.CurrentCultureIgnoreCase));
        }

        internal static bool MatchWords(string value, string query)
            => string.IsNullOrWhiteSpace(query) || query.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .All(word => (value ?? "").IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

        void Report(CombatActionActor target, string message, CombatRuntimeDiagnosticSeverity severity = CombatRuntimeDiagnosticSeverity.Information)
        {
            operationMessage = message; operationSeverity = severity;
            CombatRuntimeConsole.Report(target, severity, "试打调试：" + message);
        }

        void ExecuteCommand()
        {
            CombatSimulationSession.SetViewportInputEnabled(false);
            CombatRuntimeConsole.Instance?.Session.Execute(command); showConsole = true;
            SetConsoleVisible(true); consoleScroll.y = float.MaxValue; Repaint();
        }

        void DrawConsole()
        {
            var session = CombatRuntimeConsole.Instance?.Session;
            if (session == null)
            { EditorGUILayout.LabelField("进入 Play 模拟后可查看运行信息。", EditorStyles.wordWrappedLabel); return; }
            EditorGUILayout.LabelField(session.TargetSummary, EditorStyles.miniLabel);
            consoleScroll = EditorGUILayout.BeginScrollView(consoleScroll);
            var rows = session.Lines;
            foreach (var row in rows.Skip(Math.Max(0, rows.Count - 150)))
            {
                string iconName = row.Severity == CombatRuntimeDiagnosticSeverity.Error ? "console.erroricon.sml"
                    : row.Severity == CombatRuntimeDiagnosticSeverity.Warning ? "console.warnicon.sml" : "console.infoicon.sml";
                using (new EditorGUILayout.HorizontalScope())
                {
                GUILayout.Label(EditorGUIUtility.IconContent(iconName), GUILayout.Width(18), GUILayout.Height(18));
                var previous = GUI.contentColor;
                GUI.contentColor = row.Severity == CombatRuntimeDiagnosticSeverity.Error ? new Color(1, .4f, .4f)
                    : row.Severity == CombatRuntimeDiagnosticSeverity.Warning ? new Color(1, .75f, .25f) : previous;
                EditorGUILayout.LabelField(new GUIContent(row.DisplayMessage, row.Detail), EditorStyles.wordWrappedMiniLabel);
                GUI.contentColor = previous;
                }
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
