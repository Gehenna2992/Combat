using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

namespace CombatEditor
{
    [DefaultExecutionOrder(-10000)]
    [AddComponentMenu("战斗编辑器/游戏内战斗控制台")]
    public sealed class CombatRuntimeConsole : MonoBehaviour
    {
        const string CommandControlName = "CombatRuntimeConsoleCommand";
        static readonly HashSet<CombatActionActor> actors = new HashSet<CombatActionActor>();
        static readonly Queue<CombatRuntimeConsoleLine> pendingReports = new Queue<CombatRuntimeConsoleLine>();
        static CombatRuntimeConsole instance;
        CombatRuntimeConsoleSession session;
        bool visible;
        bool externalPresentation;
        bool focusCommand;
        bool paused;
        bool information = true, warnings = true, errors = true;
        bool autoScroll = true;
        CursorLockMode previousCursorLock;
        bool previousCursorVisible;
        Font chineseFont;
        GUISkin chineseSkin;
        GUIStyle messageStyle, detailStyle, headingStyle;
        GUIStyle tooltipStyle;
        string hoverTooltip = "";
        float tooltipSince;
        Keyboard imeKeyboard;
        bool imeComposing;
        int imeCompletedFrame = -1;
        string command = "\\CharactorInfo";
        string search = "";
        string summary = "";
        Vector2 scroll;
        float nextPoll;
        int cachedRevision = -1;
        float cachedWidth = -1;
        string cachedSearch;
        bool cachedInformation, cachedWarnings, cachedErrors;
        float contentHeight;
        readonly List<CombatRuntimeConsoleLine> view = new List<CombatRuntimeConsoleLine>();
        CombatRuntimeConsoleLine[] pausedLines = Array.Empty<CombatRuntimeConsoleLine>();
        readonly List<float> rowHeights = new List<float>();
        readonly List<string> history = new List<string>();
        int historyIndex;
        string draft = "";
        public static CombatRuntimeConsole Instance => instance;
        public static bool CapturesGameplayInput => instance && instance.isActiveAndEnabled && instance.visible;
        internal static event Action VisibilityChanged;
        public static IReadOnlyList<CombatActionActor> RegisteredActors => actors.Where(actor => actor).OrderBy(actor => actor.GetInstanceID()).ToArray();
        public bool IsVisible => visible;
        /// <summary>将记录和指令交给编辑器等外部窗口展示，停止游戏内GUI与快捷键开关。</summary>
        public bool ExternalPresentation
        {
            get => externalPresentation;
            set
            {
                if (externalPresentation == value) return;
                if (value) SetVisible(false);
                externalPresentation = value;
            }
        }
        public CombatRuntimeConsoleSession Session => session ?? (session = new CombatRuntimeConsoleSession());

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            if (instance)
            {
                instance.SetVisible(false);
                instance.session?.Dispose();
                instance.session = null;
            }
            instance = null;
            actors.Clear();
            pendingReports.Clear();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Bootstrap()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (instance) return;
            var existing = FindFirstObjectByType<CombatRuntimeConsole>(FindObjectsInactive.Exclude);
            if (existing) existing.Initialize();
            else new GameObject("战斗运行控制台").AddComponent<CombatRuntimeConsole>();
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void RestoreSceneRegistration()
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // Enter Play Mode can keep scene objects without invoking their OnEnable again.
            // This is a single startup scan; subsequent scene/actor changes use registration.
            foreach (var actor in FindObjectsByType<CombatActionActor>(FindObjectsSortMode.None))
                if (actor.isActiveAndEnabled && actor.Runner != null) Register(actor);
#endif
        }

        public static void Register(CombatActionActor actor)
        {
            if (!actor) return;
            actors.Add(actor);
            actor.SetConsoleInputSuspended(CapturesGameplayInput);
            if (instance) instance.RegisterInSession(actor);
        }

        public static void Unregister(CombatActionActor actor)
        {
            if (ReferenceEquals(actor, null)) return;
            actors.Remove(actor);
            if (instance) instance.session?.Unregister(actor.GetInstanceID());
            if (actor) actor.SetConsoleInputSuspended(false);
        }

        public static void Report(CombatActionActor actor, CombatRuntimeDiagnosticSeverity severity, string message)
        {
            string detail = actor ? "角色：" + actor.name + "　编号：" + actor.GetInstanceID() : "角色未指定";
            if (actor) message = actor.name + "：" + message;
            if (instance) instance.Session.Report(severity, message, detail);
            else
            {
                if (pendingReports.Count >= 32) pendingReports.Dequeue();
                string bounded = message ?? "";
                if (bounded.Length > 4096) bounded = bounded.Substring(0, 4096) + "…（内容已截断）";
                pendingReports.Enqueue(new CombatRuntimeConsoleLine(0, severity, bounded, detail));
            }
        }

        void RegisterInSession(CombatActionActor actor)
            => Session.Register(actor.GetInstanceID(), actor.name, actor.playerInput, () => actor ? actor.Runner : null,
                () => actor ? actor.AnimationDriver : null, () => actor ? actor.LocomotionController : null,
                () => actor ? actor.transform.position : Vector3.zero);

        void Awake() => Initialize();
        void OnEnable() => Initialize();
        void Initialize()
        {
            if (instance && instance != this) { Destroy(this); return; }
            instance = this;
            if (Application.isPlaying && transform.parent == null) DontDestroyOnLoad(gameObject);
            foreach (var actor in RegisteredActors) RegisterInSession(actor);
            while (pendingReports.Count > 0)
            {
                var report = pendingReports.Dequeue();
                Session.Report(report.Severity, report.Message, report.Detail);
            }
            summary = Session.TargetSummary;
        }

        public void SetVisible(bool value)
        {
            if (value && externalPresentation) return;
            if (value && !isActiveAndEnabled) return;
            if (value == visible) return;
            visible = value;
            if (value)
            {
                VisibilityChanged?.Invoke();
                previousCursorLock = Cursor.lockState;
                previousCursorVisible = Cursor.visible;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                focusCommand = true;
                autoScroll = true;
                paused = false;
                hoverTooltip = "";
                SetImeKeyboard(Keyboard.current);
            }
            else
            {
                SetImeKeyboard(null);
                Cursor.lockState = previousCursorLock;
                Cursor.visible = previousCursorVisible;
                VisibilityChanged?.Invoke();
            }
            foreach (var actor in RegisteredActors) actor.SetConsoleInputSuspended(value && isActiveAndEnabled);
        }

        public void ExecuteCommand(string value)
        {
            foreach (var actor in RegisteredActors) RegisterInSession(actor);
            int clearRevision = Session.ClearRevision;
            Session.Execute(value);
            if (clearRevision != Session.ClearRevision) ClearDisplayCache();
            summary = Session.TargetSummary;
            if (Session.CloseRequested) { Session.AcknowledgeClose(); SetVisible(false); }
            autoScroll = true;
        }

        void Update()
        {
            var keyboard = Keyboard.current;
            if (!externalPresentation)
            {
                if (keyboard?.backquoteKey.wasPressedThisFrame == true) SetVisible(!visible);
                else if (visible && keyboard?.escapeKey.wasPressedThisFrame == true && !IsConfirmingIme()) SetVisible(false);
            }
            if (visible) SetImeKeyboard(keyboard);
            if (Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + .05f;
            Session.Poll();
            if (visible) summary = Session.TargetSummary;
        }

        void EnsureSkin()
        {
            if (chineseSkin) return;
            chineseFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "Noto Sans CJK SC" }, 15);
            chineseSkin = Instantiate(GUI.skin);
            chineseSkin.font = chineseFont;
            foreach (var style in new[] { chineseSkin.label, chineseSkin.button, chineseSkin.toggle, chineseSkin.textField })
            { style.font = chineseFont; style.fontSize = 14; style.richText = false; }
            messageStyle = new GUIStyle(chineseSkin.label) { wordWrap = true, padding = new RectOffset(4, 4, 3, 3) };
            messageStyle.normal.textColor = new Color(.88f, .9f, .94f);
            detailStyle = new GUIStyle(chineseSkin.label) { fontSize = 12, clipping = TextClipping.Clip };
            detailStyle.normal.textColor = new Color(.68f, .72f, .8f);
            headingStyle = new GUIStyle(chineseSkin.label) { fontSize = 17, fontStyle = FontStyle.Bold };
            headingStyle.normal.textColor = Color.white;
            tooltipStyle = new GUIStyle(messageStyle) { fontSize = 12, padding = new RectOffset(9, 9, 7, 7) };
            tooltipStyle.normal.textColor = new Color(.91f, .94f, 1);
        }

        void OnGUI()
        {
            if (externalPresentation || !visible || instance != this) return;
            EnsureSkin();
            var previousSkin = GUI.skin;
            var previousColor = GUI.color;
            int previousDepth = GUI.depth;
            GUI.skin = chineseSkin;
            GUI.depth = -10000;
            try
            {
                // Handle Return before the text field consumes a key event.
                HandleCommandKeys();
                if (!visible) return;
                float margin = Screen.width < 500 ? 4 : 10;
                float width = Mathf.Max(1, Screen.width - margin * 2);
                float height = Mathf.Min(Screen.height - margin * 2, Mathf.Max(240, Screen.height * .7f));
                GUI.BeginGroup(new Rect(margin, margin, width, height));
                Fill(new Rect(0, 0, width, height), new Color(.07f, .085f, .11f, .98f));
                GUI.Label(new Rect(12, 8, Mathf.Max(1, width - 90), 26), "战斗运行控制台", headingStyle);
                if (GUI.Button(new Rect(width - 66, 8, 54, 24), "关闭")) SetVisible(false);
                GUI.Label(new Rect(12, 37, Mathf.Max(1, width - 24), 21), new GUIContent(summary, summary), detailStyle);
                bool compact = width < 740;
                float logTop = width < 430 ? 149 : compact ? 120 : 91;
                DrawToolbar(width, compact);
                float commandTop = height - 60;
                var logRect = new Rect(10, logTop, Mathf.Max(1, width - 20), Mathf.Max(1, commandTop - logTop - 8));
                DrawLogs(logRect);
                GUI.SetNextControlName(CommandControlName);
                command = GUI.TextField(new Rect(12, commandTop, Mathf.Max(1, width - 90), 27), command, 256);
                if (GUI.Button(new Rect(width - 70, commandTop, 58, 27), "执行")) SubmitCommand();
                GUI.Label(new Rect(12, commandTop + 32, Mathf.Max(1, width - 24), 20),
                    new GUIContent("\\Help 按用途查指令 · \\Help 命令 查看用法", "命令可加编号或名称，支持中英文。反引号键开关，Esc关闭；关闭后仍记录，off停止。上下方向键调用命令历史。"), detailStyle);
                if (focusCommand && Event.current.type == EventType.Repaint) { GUI.FocusControl(CommandControlName); focusCommand = false; }
                DrawRecordTooltip(logRect);
                GUI.EndGroup();
            }
            finally { GUI.skin = previousSkin; GUI.color = previousColor; GUI.depth = previousDepth; }
        }

        void DrawToolbar(float width, bool compact)
        {
            float top = 62;
            bool tiny = width < 430;
            information = GUI.Toggle(new Rect(12, top, 62, 24), information, "信息");
            var color = GUI.contentColor;
            GUI.contentColor = new Color(1, .78f, .28f);
            warnings = GUI.Toggle(new Rect(76, top, 62, 24), warnings, "警告");
            GUI.contentColor = new Color(1, .43f, .43f);
            errors = GUI.Toggle(new Rect(140, top, 62, 24), errors, "错误");
            GUI.contentColor = color;
            float buttonLeft = tiny ? 12 : compact ? width - 210 : width - 215;
            float buttonTop = tiny ? top + 29 : top;
            if (GUI.Button(new Rect(buttonLeft, buttonTop, 64, 24), paused ? "继续显示" : "暂停显示"))
            {
                paused = !paused;
                if (paused) pausedLines = Session.Lines.ToArray();
                if (!paused) { cachedRevision = -1; autoScroll = true; }
            }
            if (GUI.Button(new Rect(buttonLeft + 70, buttonTop, 58, 24), "复制")) GUIUtility.systemCopyBuffer = Session.CopyText();
            if (GUI.Button(new Rect(buttonLeft + 134, buttonTop, 64, 24), "清空"))
            { Session.Clear(); ClearDisplayCache(); }
            float searchLeft = compact ? 12 : 215;
            float searchTop = tiny ? top + 58 : compact ? top + 29 : top;
            float searchWidth = compact ? width - 24 : buttonLeft - searchLeft - 8;
            GUI.Label(new Rect(searchLeft, searchTop, 34, 24), "搜索", detailStyle);
            search = GUI.TextField(new Rect(searchLeft + 36, searchTop, Mathf.Max(1, searchWidth - 36), 24), search, 128);
        }

        void ClearDisplayCache()
        { pausedLines = Array.Empty<CombatRuntimeConsoleLine>(); cachedRevision = -1; view.Clear(); rowHeights.Clear(); contentHeight = 0; scroll = Vector2.zero; }

        void CacheView(float width)
        {
            bool filtersChanged = cachedSearch != search || cachedInformation != information || cachedWarnings != warnings || cachedErrors != errors;
            if ((paused || cachedRevision == Session.Revision) && !filtersChanged && Mathf.Abs(width - cachedWidth) < .5f) return;
            // Pause freezes the rows currently visible while the session keeps collecting in the background.
            var source = paused ? pausedLines : Session.Lines.ToArray();
            view.Clear(); rowHeights.Clear(); contentHeight = 0;
            foreach (var line in source)
            {
                bool enabled = line.Severity == CombatRuntimeDiagnosticSeverity.Error ? errors :
                    line.Severity == CombatRuntimeDiagnosticSeverity.Warning ? warnings : information;
                if (!enabled || (!string.IsNullOrEmpty(search) && line.DisplayMessage.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0 && line.Detail.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0)) continue;
                view.Add(line);
                float rowHeight = Mathf.Max(25, messageStyle.CalcHeight(new GUIContent(line.DisplayMessage), Mathf.Max(1, width - 93))) + 3;
                rowHeights.Add(rowHeight); contentHeight += rowHeight;
            }
            cachedRevision = Session.Revision; cachedWidth = width; cachedSearch = search;
            cachedInformation = information; cachedWarnings = warnings; cachedErrors = errors;
        }

        void DrawLogs(Rect rect)
        {
            Fill(rect, new Color(.045f, .055f, .075f, 1));
            float rowWidth = Mathf.Max(1, rect.width - 18);
            CacheView(rowWidth);
            if (Event.current.type == EventType.ScrollWheel && rect.Contains(Event.current.mousePosition)) autoScroll = false;
            if (autoScroll && !paused) scroll.y = Mathf.Max(0, contentHeight - rect.height);
            Vector2 previousScroll = scroll;
            scroll = GUI.BeginScrollView(rect, scroll, new Rect(0, 0, rowWidth, Mathf.Max(rect.height, contentHeight)));
            if (scroll.y < previousScroll.y - 1) autoScroll = false;
            float y = 0;
            for (int i = 0; i < view.Count; i++)
            {
                var line = view[i]; float rowHeight = rowHeights[i];
                if (y + rowHeight >= scroll.y && y <= scroll.y + rect.height)
                {
                    if ((i & 1) == 0) Fill(new Rect(0, y, rowWidth, rowHeight), new Color(.1f, .12f, .15f, .5f));
                    Color color = line.Severity == CombatRuntimeDiagnosticSeverity.Error ? new Color(1, .43f, .43f) :
                        line.Severity == CombatRuntimeDiagnosticSeverity.Warning ? new Color(1, .78f, .28f) : new Color(.58f, .77f, 1);
                    Fill(new Rect(3, y + 7, 3, Mathf.Max(10, rowHeight - 14)), color);
                    GUI.Label(new Rect(11, y + 3, 75, 23), line.Time.ToString("F3") + " 秒", detailStyle);
                    messageStyle.normal.textColor = line.Severity == CombatRuntimeDiagnosticSeverity.Information ? new Color(.88f, .9f, .94f) : color;
                    GUI.Label(new Rect(86, y, Mathf.Max(1, rowWidth - 89), rowHeight), new GUIContent(line.DisplayMessage, line.Detail), messageStyle);
                }
                y += rowHeight;
            }
            if (view.Count == 0) GUI.Label(new Rect(12, 10, Mathf.Max(1, rowWidth - 24), 55),
                Session.Lines.Count == 0 ? "暂无记录。输入 \\CharactorInfo 开始跟踪角色。" : "当前筛选条件下没有记录。", messageStyle);
            GUI.EndScrollView();
            if (!autoScroll && GUI.Button(new Rect(rect.xMax - 94, rect.yMax - 28, 82, 23), "回到最新")) autoScroll = true;
        }

        static void Fill(Rect rect, Color color)
        {
            var previous = GUI.color;
            GUI.color = color; GUI.DrawTexture(rect, Texture2D.whiteTexture); GUI.color = previous;
        }

        void DrawRecordTooltip(Rect logRect)
        {
            if (Event.current.type != EventType.Repaint) return;
            string text = GUI.tooltip;
            var mouse = Event.current.mousePosition;
            if (!logRect.Contains(mouse) || string.IsNullOrWhiteSpace(text))
            { hoverTooltip = ""; return; }
            if (hoverTooltip != text)
            { hoverTooltip = text; tooltipSince = Time.unscaledTime; return; }
            if (Time.unscaledTime - tooltipSince < .35f || logRect.width < 40 || logRect.height < 35) return;
            if (text.Length > 700) text = text.Substring(0, 700) + "…（完整信息可复制记录查看）";
            float width = Mathf.Min(520, logRect.width - 12);
            float height = Mathf.Min(logRect.height - 12, tooltipStyle.CalcHeight(new GUIContent(text), width));
            float x = mouse.x + 14;
            float y = mouse.y + 18;
            if (x + width > logRect.xMax - 6) x = mouse.x - width - 14;
            if (y + height > logRect.yMax - 6) y = mouse.y - height - 12;
            x = Mathf.Clamp(x, logRect.x + 6, logRect.xMax - width - 6);
            y = Mathf.Clamp(y, logRect.y + 6, logRect.yMax - height - 6);
            var rect = new Rect(x, y, width, height);
            Fill(new Rect(x - 1, y - 1, width + 2, height + 2), new Color(.36f, .43f, .55f, 1));
            Fill(rect, new Color(.08f, .11f, .17f, .98f));
            GUI.Label(rect, text, tooltipStyle);
        }

        void SubmitCommand()
        {
            if (string.IsNullOrWhiteSpace(command)) return;
            string value = command.Trim();
            if (history.Count == 0 || history[history.Count - 1] != value)
            { if (history.Count >= 30) history.RemoveAt(0); history.Add(value); }
            historyIndex = history.Count; draft = "";
            ExecuteCommand(value); command = ""; focusCommand = true;
        }

        void HandleCommandKeys()
        {
            var current = Event.current;
            if (current.type != EventType.KeyDown) return;
            if (current.keyCode == KeyCode.BackQuote)
            { current.Use(); return; }
            if (current.keyCode == KeyCode.Escape)
            { if (!IsConfirmingIme()) current.Use(); return; }
            if (GUI.GetNameOfFocusedControl() != CommandControlName) return;
            if (current.keyCode == KeyCode.Return || current.keyCode == KeyCode.KeypadEnter)
            {
                // Candidate confirmation belongs to the text field, including its commit frame.
                if (IsConfirmingIme()) return;
                SubmitCommand(); current.Use();
            }
            else if (current.keyCode == KeyCode.UpArrow || current.keyCode == KeyCode.DownArrow)
            {
                if (IsImeComposing()) return;
                if (historyIndex == history.Count) draft = command;
                historyIndex = Mathf.Clamp(historyIndex + (current.keyCode == KeyCode.UpArrow ? -1 : 1), 0, history.Count);
                command = historyIndex == history.Count ? draft : history[historyIndex]; current.Use();
            }
        }

        void SetImeKeyboard(Keyboard keyboard)
        {
            if (ReferenceEquals(imeKeyboard, keyboard)) return;
            if (imeKeyboard != null) imeKeyboard.onIMECompositionChange -= OnImeCompositionChanged;
            imeKeyboard = keyboard;
            imeComposing = false; imeCompletedFrame = -1;
            if (imeKeyboard != null) imeKeyboard.onIMECompositionChange += OnImeCompositionChanged;
        }

        void OnImeCompositionChanged(IMECompositionString composition)
        {
            bool composing = composition.Count > 0;
            if (imeComposing && !composing) imeCompletedFrame = Time.frameCount;
            imeComposing = composing;
        }

        bool IsConfirmingIme()
        {
            return imeCompletedFrame == Time.frameCount || IsImeComposing();
        }

        bool IsImeComposing()
        {
            if (imeComposing) return true;
#if ENABLE_LEGACY_INPUT_MANAGER
            return !string.IsNullOrEmpty(UnityEngine.Input.compositionString);
#else
            return false;
#endif
        }

        void OnDisable()
        {
            SetImeKeyboard(null);
            if (instance == this)
            {
                SetVisible(false);
                session?.Dispose(); session = null; instance = null;
            }
            if (chineseSkin) Destroy(chineseSkin);
            if (chineseFont) Destroy(chineseFont);
            chineseSkin = null; chineseFont = null;
        }
    }
}
