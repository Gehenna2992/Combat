using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatFootstepWindow : EditorWindow
    {
        [SerializeField] CombatLocomotionProfile profile;
        [SerializeField] CombatFootstepProfile standalone;
        [SerializeField] GameObject previewModel;
        [SerializeField] float previewLightIntensity = 1;
        [SerializeField] string sourceId, targetId, selectedBindingId;
        [SerializeField] float sourceCut, blendSeconds = .08f, targetAnchorTime;
        [SerializeField] bool synchronizeRate, useTargetAnchor;
        [SerializeField] CombatFoot anchorFoot;
        [SerializeField] CombatPreviewCamera previewCamera = new CombatPreviewCamera();
        CombatPreview preview;
        [SerializeField] bool previewSuspended;
        bool previewLifecycleActive;
        bool PreviewSuspended => previewSuspended || EditorApplication.isPlayingOrWillChangePlaymode;
        const string PlayPreviewHint = "Play 运行或切换期间暂停移动预览。脚步时间轴和衔接配置仍可编辑；结束 Play 后自动恢复。";
        CombatLocomotionProfile previewProfile;
        RuntimeAnimatorController previewController;
        GameObject configuredModel;
        CombatFootstepProfile configuredStandalone;
        bool posePlaying;
        CombatFootstepTimeline sourceTimeline, targetTimeline, activeTimeline;
        ScrollView stateList, inspector;
        PopupField<string> sourcePicker, targetPicker;
        FloatField sourceCutField;
        Slider elapsed;
        Label sourceTitle, targetTitle, previewMessage, validationMessage, detailTitle, playbackSummary;
        ToolbarButton play;
        TextField search;
        VisualElement pickerTools, blendTools, anchorTools;
        bool refreshing, clearingSelection;
        double lastUpdate;
        [SerializeField] string filter = "";
        [SerializeField] CombatPaneLayout paneLayout;
        [NonSerialized] string layoutPersistenceScope = "locomotion";
        readonly List<CombatPaneLayoutBinding> paneLayouts = new List<CombatPaneLayoutBinding>();
        void RestorePaneLayouts() { foreach (var binding in paneLayouts) binding.Restore(immediately: true); }
        void ReleasePaneLayouts()
        {
            foreach (var binding in paneLayouts) binding.Dispose();
            paneLayouts.Clear();
        }
        CombatLocomotionStateBinding Source => profile ? profile.Find(sourceId) : null;
        CombatLocomotionStateBinding Target => profile ? profile.Find(targetId) : null;
        CombatLocomotionStateBinding SelectedBinding => profile ? profile.Find(selectedBindingId) : null;
        [MenuItem("战斗编辑器/移动衔接（脚步同步）")]
        public static void OpenMenu() => CombatWorkbench.OpenLocomotion();
        public static void Open(CombatLocomotionProfile asset = null)
        {
            var window = StandaloneWindow();
            window.titleContent = new GUIContent("移动衔接"); window.minSize = new Vector2(860, 600);
            if (asset) { window.ClearTimelineSelections(); window.PauseWorkspacePlayback(); window.ClearWorkspaceDiagnostics(); window.profile = asset; window.standalone = null; window.materialPickerMode = false; window.sourceId = window.targetId = window.selectedBindingId = window.selectedTransitionId = null; }
            window.Show(); if (window.sourceTimeline != null) window.RefreshAll();
        }
        void OnEnable()
        {
            SeedInspectorFoldouts();
            previewLifecycleActive = true; previewSuspended |= EditorApplication.isPlayingOrWillChangePlaymode;
            titleContent = new GUIContent("移动衔接"); lastUpdate = EditorApplication.timeSinceStartup;
            EditorApplication.update -= UpdatePreview; EditorApplication.update += UpdatePreview;
            Undo.undoRedoPerformed -= RefreshAll; Undo.undoRedoPerformed += RefreshAll;
            EditorApplication.playModeStateChanged -= OnPreviewPlayModeChanged; EditorApplication.playModeStateChanged += OnPreviewPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= BeforePreviewReload; AssemblyReloadEvents.beforeAssemblyReload += BeforePreviewReload;
            if (previewSuspended && !EditorApplication.isPlayingOrWillChangePlaymode) QueuePreviewRestore();
        }
        void OnDisable()
        {
            ReleasePaneLayouts();
            previewLifecycleActive = false; EditorApplication.delayCall -= RestoreEditPreview;
            EditorApplication.playModeStateChanged -= OnPreviewPlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= BeforePreviewReload;
            EditorApplication.update -= UpdatePreview; Undo.undoRedoPerformed -= RefreshAll;
            relationshipView?.Dispose(); relationshipView = null; ReleaseEditPreview();
            hostRepaint = null; workspaceRoot = null; diagnostics = null;
        }
        void ReleaseEditPreview()
        {
            PauseWorkspacePlayback(); preview?.Dispose(); preview = null;
            configuredModel = null; configuredStandalone = null; previewProfile = null; previewController = null;
        }
        void BeforePreviewReload() { CaptureInspectorFoldouts(); previewSuspended = true; ReleaseEditPreview(); }
        void OnPreviewPlayModeChanged(PlayModeStateChange state)
        {
            EditorApplication.delayCall -= RestoreEditPreview;
            previewSuspended = true; ReleaseEditPreview();
            if (state == PlayModeStateChange.EnteredEditMode) QueuePreviewRestore();
            ShowPreviewPause(); RepaintWorkspace();
        }
        void QueuePreviewRestore() { EditorApplication.delayCall -= RestoreEditPreview; EditorApplication.delayCall += RestoreEditPreview; }
        internal void RestoreEditPreview()
        {
            if (!this || !previewLifecycleActive || !previewSuspended) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode) { QueuePreviewRestore(); return; }
            previewSuspended = false; lastUpdate = EditorApplication.timeSinceStartup;
            if (previewMessage == null) return;
            RefreshPreview(0); RepaintWorkspace();
        }
        void ShowPreviewPause()
        {
            if (previewMessage != null) previewMessage.text = PlayPreviewHint;
            play?.SetEnabled(false);
        }
        void DrawPreviewViewport()
        {
            var rect = GUILayoutUtility.GetRect(100, 100, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (FootstepMode && !standalone) return;
            if (PreviewSuspended)
            {
                var message = new GUIStyle(EditorStyles.centeredGreyMiniLabel) { wordWrap = true };
                GUI.Label(new Rect(rect.x + 12, rect.y + 8, Mathf.Max(0, rect.width - 24), Mathf.Max(0, rect.height - 16)), PlayPreviewHint, message);
                return;
            }
            preview?.Draw(rect);
        }
        void OnLostFocus() => CancelWorkspaceNavigation();
        static Toolbar Toolbar()
        { var bar = new Toolbar(); bar.style.flexWrap = Wrap.Wrap; bar.style.height = StyleKeyword.Auto; bar.style.minHeight = 24; bar.style.flexShrink = 0; return bar; }
        public void CreateGUI()
        {
            minSize = new Vector2(860, 600);
            ReleasePaneLayouts();
            ViewRoot.Clear(); ViewRoot.style.flexDirection = FlexDirection.Column;
            if (workspaceRoot == null) BuildStandaloneDiagnostics();
            var bar = Toolbar(); ViewRoot.Add(bar);
            var selector = new ObjectField("状态绑定") { objectType = typeof(CombatLocomotionProfile), allowSceneObjects = false, value = profile, name = "移动状态绑定选择" };
            selector.style.flexGrow = 1; selector.style.minWidth = 230; selector.style.maxWidth = 500;
            selector.RegisterValueChangedCallback(evt => { ClearTimelineSelections(); PauseWorkspacePlayback(); ClearWorkspaceDiagnostics(); profile = evt.newValue as CombatLocomotionProfile; standalone = null; materialPickerMode = false; sourceId = targetId = selectedBindingId = selectedTransitionId = null; RefreshAll(); }); bar.Add(selector);
            var materialSelector = FootstepSetField("脚步集", footstepSet);
            materialSelector.name = "脚步集选择";
            materialSelector.style.flexGrow = 1; materialSelector.style.minWidth = 230; materialSelector.style.maxWidth = 500;
            materialSelector.RegisterValueChangedCallback(evt => { filter = ""; SelectFootstepSet(evt.newValue as CombatFootstepSet); }); bar.Add(materialSelector);
            var editMode = new ToolbarMenu { text = "编辑模式", name = "移动编辑模式" }; bar.Add(editMode);
            editMode.menu.AppendAction("状态衔接", _ =>
            {
                if (!FootstepMode) return;
                PauseWorkspacePlayback(); ClearTimelineSelections(); ClearWorkspaceDiagnostics();
                materialPickerMode = false; standalone = null; filter = ""; RefreshAll();
            }, _ => !FootstepMode ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            editMode.menu.AppendAction("脚步素材", _ =>
            {
                if (FootstepMode) return;
                filter = ""; SelectFootstepSet((profile ? profile.footstepSet : null) ?? footstepSet);
            }, _ => FootstepMode ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            bar.Add(new ToolbarButton(() => { RefreshAll(); AssetDatabase.SaveAssets(); }) { text = "保存与校验" });
            var tools = new ToolbarMenu { text = "工具", name = "移动工作区工具" }; bar.Add(tools);
            tools.menu.AppendAction("新建／移动状态绑定", _ => CreateProfile());
            tools.menu.AppendAction("新建／脚步集", _ => CreateFootstepSet());
            tools.menu.AppendAction("定位当前资产", _ => Selection.activeObject = WorkspaceAsset,
                _ => WorkspaceAsset ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            tools.menu.AppendSeparator();
            tools.menu.AppendAction("使用手册", _ => CombatUserManualWindow.Open());
            if(workspaceRoot==null)CombatWindowControls.Add(this,bar);
            var body = CombatWorkbench.Split("脚步列表分隔", 0, 190, TwoPaneSplitViewOrientation.Horizontal); ViewRoot.Add(body);
            var left = new VisualElement(); left.style.minWidth = 150; body.Add(left);
            var leftBar = Toolbar(); left.Add(leftBar);
            leftBar.Add(new Label("移动状态") { name = "移动列表标题" });
            leftBar.Add(new ToolbarButton(AddBinding) { text = "＋ 状态", name = "添加移动状态" });
            leftBar.Add(new ToolbarButton(AddBlankFootstep) { text = "＋ 素材", name = "添加脚步素材" });
            search = new TextField { value = filter, name = "移动状态搜索", tooltip = "搜索状态或衔接规则的中文名称、英文别名和控制器状态路径" };
            search.RegisterValueChangedCallback(evt => { filter = evt.newValue; RefreshList(); }); left.Add(search);
            stateList = new ScrollView { name = "移动状态列表" }; stateList.style.flexGrow = 1; left.Add(stateList);
            RegisterFootstepDrop();
            left.Add(new Button(OpenMovementSettings) { text = "绑定资产设置 · 移动速度", name = "移动绑定概要" });
            var content = new VisualElement(); content.style.minWidth = 650; body.Add(content);
            var split = CombatWorkbench.Split("脚步配置分隔", 1, 280, TwoPaneSplitViewOrientation.Horizontal); content.Add(split);
            var centerPane = new VisualElement(); centerPane.style.minWidth = 350; split.Add(centerPane);
            var center = CombatWorkbench.Split("脚步预览分隔", 0, workspaceRoot != null ? 185 : 295, TwoPaneSplitViewOrientation.Vertical); BuildNetworkViews(centerPane, center);
            var previewArea = new VisualElement(); previewArea.style.minHeight = workspaceRoot != null ? 90 : 190; center.Add(previewArea);
            var previewBar = Toolbar(); previewArea.Add(previewBar); previewBar.Add(new Label("来源 → 目标动画预览") { name = "脚步预览标题" });
            previewBar.Add(new ToolbarButton(() => preview?.FocusActors()) { text = "聚焦角色" });
            previewBar.Add(new ToolbarButton(() => preview?.ResetView()) { text = "重置视角" });
            var settings = new ToolbarToggle { text = "预览设置", name = "移动预览设置" }; previewBar.Add(settings);
            var settingsBar = Toolbar(); settingsBar.style.display = DisplayStyle.None; previewArea.Add(settingsBar);
            settings.RegisterValueChangedCallback(evt => settingsBar.style.display = evt.newValue ? DisplayStyle.Flex : DisplayStyle.None);
            var model = new ObjectField("预览模型") { objectType = typeof(GameObject), allowSceneObjects = false, value = previewModel, name = "移动预览模型" }; model.style.width = 300;
            model.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue && !(AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(evt.newValue)) is ModelImporter))
                {
                    diagnostics?.SetGroup("locomotion.model", new[] { CombatDiagnosticEntry.Error("invalid-model", "移动预览", "请使用导入的骨骼模型资源。", evt.newValue,
                        () => OpenFootstepTimeline(true)) });
                    model.SetValueWithoutNotify(previewModel);
                    return;
                }
                diagnostics?.ClearGroup("locomotion.model");
                previewModel = evt.newValue as GameObject; RefreshPreview(0);
            }); settingsBar.Add(model);
            settingsBar.Add(CombatPreviewLighting.Build(previewLightIntensity, "移动预览光源强度", value =>
            { previewLightIntensity = value; if (preview != null) preview.LightIntensity = value; RepaintWorkspace(); }));
            var viewport = new IMGUIContainer(DrawPreviewViewport)
            { name = "移动衔接预览视口", focusable = true, tooltip = "右键拖动：转动镜头；右键＋WASD：前后左右移动，Q／E：下降／上升；Shift：加速；滚轮：缩放；Alt＋左键：绕角色旋转；中键：平移；F：聚焦" };
            viewport.style.flexGrow = 1; previewArea.Add(viewport);
            var playback = Toolbar(); previewArea.Add(playback);
            play = new ToolbarButton(TogglePlayback) { text = "播放来源 → 目标", name = "播放移动衔接", tooltip = "从来源动画第一帧开始，播放到预览切换时刻，再播放目标动画；循环目标展示一轮。WASD 自动流程请在 Play 模拟中验证。" }; playback.Add(play);
            playback.Add(new ToolbarButton(() => { posePlaying = false; preview?.PauseLocomotion(); if (standalone) SetSourceCut(sourceCut + 1f / Mathf.Max(1, standalone.authoringFps)); else RefreshPreview((preview?.LocomotionCursor ?? 0) + 1f / Mathf.Max(1, Source?.footstepProfile?.authoringFps ?? 60)); }) { text = "步进一帧" });
            playback.Add(new ToolbarButton(() => { posePlaying = false; if (standalone) SetSourceCut(0); else RefreshPreview(0); }) { text = "回到开头" });
            var locateCut = new ToolbarButton(() => RefreshPreview(preview?.LocomotionCutTime ?? 0)) { text = "定位切换", name = "移动预览定位切换", tooltip = "直接查看来源动画切换到目标动画的时刻。" }; playback.Add(locateCut);
            elapsed = new Slider("播放时间（秒）", 0, 1) { name = "移动衔接进度", tooltip = "从来源动画第一帧起计算的整段预览时间，包含来源、切换和目标。" };
            elapsed.RegisterValueChangedCallback(evt => { if (!refreshing) { posePlaying = false; if (standalone) SetSourceCut(evt.newValue); else RefreshPreview(evt.newValue); } }); previewArea.Add(elapsed);
            playbackSummary = new Label { name = "移动动画播放说明" }; playbackSummary.style.whiteSpace = WhiteSpace.Normal; playbackSummary.style.fontSize = 11; previewArea.Add(playbackSummary);
            previewMessage = new Label { name = "移动衔接说明" }; previewMessage.style.display = DisplayStyle.None; previewArea.Add(previewMessage);
            var tracks = new ScrollView { name = "脚步轨道滚动区" }; tracks.style.minHeight = workspaceRoot != null ? 60 : 250; center.Add(tracks);
            var pickers = Toolbar(); pickerTools = pickers; tracks.Add(pickers);
            sourcePicker = new PopupField<string>("来源", new List<string> { "未选择" }, 0) { name = "脚步来源状态" }; sourcePicker.style.width = 235;
            targetPicker = new PopupField<string>("目标", new List<string> { "未选择" }, 0) { name = "脚步目标状态" }; targetPicker.style.width = 235;
            sourcePicker.labelElement.style.minWidth = targetPicker.labelElement.style.minWidth = 35;
            sourcePicker.labelElement.style.width = targetPicker.labelElement.style.width = 35;
            sourcePicker.RegisterValueChangedCallback(evt => { if (!refreshing) PickSource(evt.newValue); }); targetPicker.RegisterValueChangedCallback(evt => { if (!refreshing) PickTarget(evt.newValue); }); pickers.Add(sourcePicker); pickers.Add(targetPicker);
            var options = Toolbar(); tracks.Add(options);
            sourceCutField = new FloatField("预览切换时间（秒）") { name = "移动源切点", isDelayed = true, tooltip = "仅用于姿态预览：来源动画播放到这个素材时间后切换。运行时由右侧的触发方式和离开时机决定，不使用此数值。" }; sourceCutField.style.width = 240;
            sourceCutField.labelElement.style.minWidth = sourceCutField.labelElement.style.width = 145;
            sourceCutField.RegisterValueChangedCallback(evt => { if (!refreshing) SetSourceCut(evt.newValue); }); options.Add(sourceCutField);
            blendTools = new VisualElement(); blendTools.style.flexDirection = FlexDirection.Row; blendTools.style.flexWrap = Wrap.Wrap; options.Add(blendTools);
            var blend = new FloatField("混合（秒）") { value = blendSeconds, isDelayed = true, name = "移动混合时长" }; blend.style.width = 165;
            blend.labelElement.style.minWidth = blend.labelElement.style.width = 80;
            blend.RegisterValueChangedCallback(evt => UpdatePreviewSetting("修改衔接混合时长", settings => settings.blendSeconds = CombatValidation.Finite(evt.newValue) ? Mathf.Clamp(evt.newValue, 0, 3) : .2f,
                () => blendSeconds = CombatValidation.Finite(evt.newValue) ? Mathf.Clamp(evt.newValue, 0, 3) : .2f)); blendTools.Add(blend);
            var rate = new ToolbarToggle { text = "混合期速度协调", value = synchronizeRate, name = "移动速度协调", tooltip = CombatLocomotionInspectorGUI.Tooltip("混合期速度协调") };
            rate.RegisterValueChangedCallback(evt => UpdatePreviewSetting("修改衔接速度协调", settings => settings.synchronizeRate = evt.newValue, () => synchronizeRate = evt.newValue)); blendTools.Add(rate);
            var anchors = Toolbar(); anchorTools = anchors; tracks.Add(anchors);
            var anchorToggle = new ToolbarToggle { text = "指定目标脚步区间", value = useTargetAnchor, name = "使用目标脚步锚点", tooltip = CombatLocomotionInspectorGUI.Tooltip("指定目标脚步区间") }; anchors.Add(anchorToggle);
            var anchorSettings = new VisualElement { name = "目标锚点配置" }; anchorSettings.style.flexDirection = FlexDirection.Row; anchorSettings.style.flexWrap = Wrap.Wrap; anchors.Add(anchorSettings);
            var foot = new PopupField<string>("匹配脚", new List<string> { "左脚", "右脚" }, anchorFoot == CombatFoot.Left ? 0 : 1) { name = "目标锚脚", tooltip = CombatLocomotionInspectorGUI.Tooltip("匹配脚") }; foot.style.width = 135; anchorSettings.Add(foot);
            var anchor = new FloatField("区间内时间（秒）") { value = targetAnchorTime, isDelayed = true, name = "目标脚步锚点", tooltip = CombatLocomotionInspectorGUI.Tooltip("区间内素材时间（秒）") }; anchor.style.width = 220; anchorSettings.Add(anchor);
            foot.labelElement.style.minWidth = foot.labelElement.style.width = 50;
            anchor.labelElement.style.minWidth = anchor.labelElement.style.width = 125;
            anchorSettings.style.display = useTargetAnchor ? DisplayStyle.Flex : DisplayStyle.None;
            anchorToggle.RegisterValueChangedCallback(evt => UpdatePreviewSetting("修改目标脚步区间", settings => settings.useTargetAnchor = evt.newValue, () => useTargetAnchor = evt.newValue));
            foot.RegisterValueChangedCallback(evt => UpdatePreviewSetting("修改目标匹配脚", settings => settings.anchorFoot = evt.newValue == "左脚" ? CombatFoot.Left : CombatFoot.Right, () => anchorFoot = evt.newValue == "左脚" ? CombatFoot.Left : CombatFoot.Right));
            anchor.RegisterValueChangedCallback(evt => UpdatePreviewSetting("修改目标脚步区间时间", settings => settings.targetAnchorTime = CombatValidation.Finite(evt.newValue) ? Mathf.Max(0, evt.newValue) : 0, () => targetAnchorTime = CombatValidation.Finite(evt.newValue) ? Mathf.Max(0, evt.newValue) : 0));
            sourceTitle = new Label(); sourceTitle.style.unityFontStyleAndWeight = FontStyle.Bold; sourceTitle.style.marginTop = 6; tracks.Add(sourceTitle);
            sourceTimeline = new CombatFootstepTimeline { name = "来源脚步时间轴" }; tracks.Add(sourceTimeline);
            targetTitle = new Label(); targetTitle.style.unityFontStyleAndWeight = FontStyle.Bold; targetTitle.style.marginTop = 6; tracks.Add(targetTitle);
            sourceTitle.style.whiteSpace = targetTitle.style.whiteSpace = WhiteSpace.Normal;
            targetTimeline = new CombatFootstepTimeline { name = "目标脚步时间轴" }; tracks.Add(targetTimeline);
            HookTimeline(sourceTimeline, true); HookTimeline(targetTimeline, false);
            sourceTimeline.tooltip = "红线＝播放进度；蓝色虚线＝来源实际切换位置，等待脚步标记时显示等待后的切点。实心＝落地，空心＝离地，色条＝支撑。点击标记编辑，拖动吸帧，右键添加／删除；点击空白处设置预览切换／请求时间。";
            targetTimeline.tooltip = "红线＝播放进度；蓝色虚线＝目标实际起播位置，播放时保持固定。实心＝落地，空心＝离地，色条＝支撑。点击标记编辑，拖动吸帧，右键添加／删除。";
            validationMessage = new Label { name = "脚步校验结果" }; validationMessage.style.display = DisplayStyle.None; tracks.Add(validationMessage);
            var right = new VisualElement(); right.style.minWidth = 240; split.Add(right);
            var inspectorBar = Toolbar(); right.Add(inspectorBar);
            inspectorBar.Add(new ToolbarButton(() => { selectedTransitionId = null; ClearTimelineSelections(); RefreshAll(); }) { text = "素材与状态", name = "脚步素材概要" });
            detailTitle = new Label { name = "脚步所选项标题" }; detailTitle.style.unityFontStyleAndWeight = FontStyle.Bold; detailTitle.style.whiteSpace = WhiteSpace.Normal; detailTitle.style.marginTop = 6; detailTitle.style.marginBottom = 6; right.Add(detailTitle);
            inspector = new ScrollView { name = "脚步所选项配置" }; inspector.style.flexGrow = 1; right.Add(inspector);
            inspector.RegisterCallback<GeometryChangedEvent>(_ => AdaptInspectorFields(inspector));
            if (workspaceRoot == null) ViewRoot.Add(diagnostics);
            RefreshAll();
            paneLayout ??= CombatPaneLayout.Load(layoutPersistenceScope);
            foreach (var paneSplit in new[] { body, split, center })
                paneLayouts.Add(new CombatPaneLayoutBinding(paneSplit, () => paneLayout,
                    () => workspaceRoot == null || workspaceActive, () => paneLayout.Save(layoutPersistenceScope)));
        }
        void HookTimeline(CombatFootstepTimeline timeline, bool source)
        {
            timeline.SelectionChanged += () =>
            {
                if (clearingSelection) return;
                activeTimeline = timeline; selectedBindingId = source ? sourceId : targetId;
                clearingSelection = true; (source ? targetTimeline : sourceTimeline).ClearSelection(); clearingSelection = false;
                RefreshList(); RefreshInspector();
            };
            timeline.Changed += () => { (source ? targetTimeline : sourceTimeline).RefreshVisuals(); InvalidateSimulation(); RefreshInspector(); Validate(); RefreshPreview(preview?.LocomotionCursor ?? 0); };
            timeline.Scrubbed += time =>
            {
                if (source) SetSourceCut(time);
                else if (useTargetAnchor) UpdatePreviewSetting("修改目标脚步区间时间", settings => settings.targetAnchorTime = time, () => targetAnchorTime = time);
            };
        }
        void ClearTimelineSelections()
        { clearingSelection = true; sourceTimeline?.ClearSelection(); targetTimeline?.ClearSelection(); activeTimeline = null; clearingSelection = false; }
        string Choice(CombatLocomotionStateBinding binding) => binding == null ? "未选择" : binding.displayName + " · " + binding.stateFullPath;
        void PickSource(string choice)
        { var binding = profile?.states?.Find(item => item != null && Choice(item) == choice); sourceId = binding?.id; selectedBindingId = sourceId; selectedTransitionId = null; ClearTimelineSelections(); RefreshAll(); }
        void PickTarget(string choice)
        { var binding = profile?.states?.Find(item => item != null && Choice(item) == choice); targetId = binding?.id; selectedBindingId = targetId; selectedTransitionId = null; ClearTimelineSelections(); RefreshAll(); }
        void SetSourceCut(float value)
        {
            sourceCut = CombatValidation.Finite(value) ? Mathf.Clamp(value, 0, sourceTimeline?.Profile?.Duration ?? 0) : 0;
            sourceCutField?.SetValueWithoutNotify(sourceCut); sourceTimeline?.SetCursor(sourceCut); InvalidateSimulation(); RefreshPreview(0);
        }
        void RefreshAll()
        {
            if (sourceTimeline == null) return;
            refreshing = true;
            bool material = FootstepMode;
            if (material && (!footstepSet || footstepSet.entries?.Contains(standalone) != true))
                standalone = footstepSet ? footstepSet.entries?.FirstOrDefault(item => item) : null;
            RestoreRuleSelection();
            RefreshAssetSelectors();
            search?.SetValueWithoutNotify(filter);
            ViewRoot.Q<ObjectField>("移动状态绑定选择").SetValueWithoutNotify(profile);
            ViewRoot.Q<ObjectField>("脚步集选择").SetValueWithoutNotify(footstepSet);
            ViewRoot.Q<Label>("移动列表标题").text = material ? "脚步素材" : "移动状态";
            search.tooltip = material ? "搜索素材名称、别名和动画片段" : "搜索状态或衔接规则的中文名称、英文别名、移动意图和控制器状态路径";
            var addMaterial = ViewRoot.Q("添加脚步素材");
            addMaterial.style.display = material ? DisplayStyle.Flex : DisplayStyle.None;
            addMaterial.SetEnabled(footstepSet);
            ViewRoot.Q("添加移动状态").style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            ViewRoot.Q<Label>("脚步预览标题").text = material ? "脚步素材姿态预览" : "基础控制器衔接预览";
            ViewRoot.Q("移动绑定概要").style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            ViewRoot.Q<FloatField>("移动混合时长").SetValueWithoutNotify(blendSeconds);
            ViewRoot.Q<ToolbarToggle>("移动速度协调").SetValueWithoutNotify(synchronizeRate);
            ViewRoot.Q<ToolbarToggle>("使用目标脚步锚点").SetValueWithoutNotify(useTargetAnchor);
            ViewRoot.Q<PopupField<string>>("目标锚脚").SetValueWithoutNotify(anchorFoot == CombatFoot.Left ? "左脚" : "右脚");
            ViewRoot.Q<FloatField>("目标脚步锚点").SetValueWithoutNotify(targetAnchorTime);
            ViewRoot.Q("目标锚点配置").style.display = useTargetAnchor ? DisplayStyle.Flex : DisplayStyle.None;
            pickerTools.style.display = blendTools.style.display = anchorTools.style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            targetTimeline.style.display = targetTitle.style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            elapsed.label = material ? "素材时间（秒）" : "播放时间（秒）";
            ViewRoot.Q("移动预览定位切换").style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            playbackSummary.style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            var states = profile?.states?.Where(item => item != null).ToList() ?? new List<CombatLocomotionStateBinding>();
            if (SelectedTransition == null)
            {
                if (Source == null) sourceId = states.FirstOrDefault()?.id;
                if (Target == null) targetId = states.Count > 1 ? states[1].id : states.FirstOrDefault()?.id;
            }
            if (SelectedBinding == null && selectedBindingId != null) selectedBindingId = sourceId;
            var choices = states.Select(Choice).Distinct().ToList(); if (choices.Count == 0 || Source == null || Target == null) choices.Add("未选择");
            sourcePicker.choices = choices; targetPicker.choices = choices;
            sourcePicker.SetValueWithoutNotify(Choice(Source)); targetPicker.SetValueWithoutNotify(Choice(Target));
            sourceTitle.text = material ? (standalone ? FootstepName(standalone) : "请选择脚步素材") : "来源动画：" + (Source?.footstepProfile?.displayName ?? "未绑定脚步素材");
            targetTitle.text = "目标切入：" + (Target?.footstepProfile?.displayName ?? "未绑定脚步素材");
            sourceTimeline.Bind(material ? standalone : Source?.footstepProfile); targetTimeline.Bind(material ? null : Target?.footstepProfile);
            sourceCut = CombatValidation.Finite(sourceCut) ? Mathf.Clamp(sourceCut, 0, sourceTimeline.Profile?.Duration ?? 0) : 0; sourceCutField.SetValueWithoutNotify(sourceCut); sourceTimeline.SetCursor(sourceCut);
            RefreshList(); RefreshInspector(); RefreshNetworkView(); RefreshRulePreviewControls(); InvalidateSimulation(); Validate(); refreshing = false; RefreshPreview(preview?.LocomotionCursor ?? 0);
        }
        void RefreshList()
        {
            if (stateList == null) return; stateList.Clear();
            if (FootstepMode) { RefreshFootstepList(); return; }
            int visibleStates = 0;
            foreach (var binding in profile?.states ?? new List<CombatLocomotionStateBinding>())
            {
                if (binding == null || !MatchesSearch(binding, filter)) continue;
                var button = new Button(() => SelectState(binding.id)) { text = binding.displayName, name = "移动状态-" + binding.id, tooltip = binding.stateFullPath + "\n" + binding.aliases };
                button.style.unityTextAlign = TextAnchor.MiddleLeft; button.style.whiteSpace = WhiteSpace.Normal;
                button.style.minHeight = 29; if (selectedBindingId == binding.id) button.style.backgroundColor = new Color(.23f, .29f, .34f); stateList.Add(button); visibleStates++;
            }
            if (profile && visibleStates == 0 && !string.IsNullOrWhiteSpace(filter))
                stateList.Add(new Label("没有匹配的移动状态，请调整搜索词。") { name = "移动状态搜索空结果", style = { whiteSpace = WhiteSpace.Normal } });
            AppendTransitionList();
            if (!profile) stateList.Add(new Label("请选择或新建移动状态绑定。"));
        }
        public static bool MatchesSearch(CombatLocomotionStateBinding binding, string query)
        {
            if (binding == null) return false; if (string.IsNullOrWhiteSpace(query)) return true;
            string text = binding.displayName + " " + binding.aliases + " " + binding.stateFullPath + " " + binding.footstepProfile?.displayName + " " + binding.footstepProfile?.aliases;
            return ChineseInspector.MatchesReferenceSearch(text + " " + binding.id, query);
        }
        void RefreshInspector()
        {
            ClearConfigurationHighlight();
            if (inspector == null) return; inspector.Clear(); detailTitle.tooltip = "";
            inspector.schedule.Execute(() => AdaptInspectorFields(inspector));
            var marker = activeTimeline?.SelectedMarker;
            if (marker != null)
            {
                detailTitle.text = CombatFootstepTimeline.EventName(marker.kind);
                var kinds = new List<string> { "左脚落地", "左脚离地", "右脚落地", "右脚离地" };
                int kindIndex = Mathf.Clamp((int)marker.kind, 0, 3);
                var kind = new PopupField<string>("脚步事件", kinds, kindIndex) { name = "脚步事件类型" }; inspector.Add(kind);
                var time = new FloatField("素材时间（秒）") { value = marker.time, name = "脚步标记时间", isDelayed = true }; inspector.Add(time);
                kind.RegisterValueChangedCallback(evt => { activeTimeline.EditSelected((CombatFootstepEvent)kinds.IndexOf(evt.newValue), time.value); });
                time.RegisterValueChangedCallback(evt => activeTimeline.EditSelected((CombatFootstepEvent)kinds.IndexOf(kind.value), evt.newValue));
                time.tooltip = CombatLocomotionInspectorGUI.Tooltip("素材时间（秒）");
                inspector.Add(new Button(() => activeTimeline?.DeleteSelected()) { text = "删除此标记" }); return;
            }
            var binding = SelectedBinding;
            if (FootstepMode)
            {
                detailTitle.text = standalone ? FootstepName(standalone) : "脚步集";
                if (standalone)
                {
                    AddFootstepFields(standalone);
                    var entry = standalone;
                    inspector.Add(new Button(() => RemoveFootstep(entry)) { text = "从脚步集移除" });
                }
                if (!footstepSet) inspector.Add(new Button(CreateFootstepSet) { text = "新建脚步集" });
                return;
            }
            if (SelectedTransition != null) { RefreshTransitionInspector(); return; }
            if (binding == null)
            {
                detailTitle.text = "移动状态绑定";
                if (!profile) { inspector.Add(new Label("先选择绑定资产，再配置控制器与动画素材。")); return; }
                AddText("名称", profile.displayName, value => profile.displayName = value, profile);
                AddText("搜索别名", profile.aliases, value => profile.aliases = value, profile);
                var controller = new ObjectField("基础动画控制器") { objectType = typeof(RuntimeAnimatorController), allowSceneObjects = false, value = profile.controller, name = "移动基础控制器" };
                controller.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动控制器", () => profile.controller = evt.newValue as RuntimeAnimatorController)); inspector.Add(controller);
                AddLocomotionFootstepSetField();
                AddControlFields();
                AddFloat("协调最小倍率", profile.minimumRateScale, value => profile.minimumRateScale = value, profile, nameof(profile.minimumRateScale));
                AddFloat("协调最大倍率", profile.maximumRateScale, value => profile.maximumRateScale = value, profile);
                return;
            }
            detailTitle.text = binding.displayName;
            AddText("状态名称", binding.displayName, value => binding.displayName = value, profile);
            AddText("搜索别名", binding.aliases, value => binding.aliases = value, profile);
            AddStateRoleFields(binding);
            AddText("完整状态路径", binding.stateFullPath, value => binding.stateFullPath = value, profile, nameof(binding.stateFullPath));
            var layer = new IntegerField("控制器层索引") { value = binding.layer, isDelayed = true, name = nameof(binding.layer) }; layer.RegisterValueChangedCallback(evt => Mutate(profile, "修改状态层", () => binding.layer = evt.newValue)); inspector.Add(layer);
            AddFloat("Animator 基础播放倍率", binding.baselineSpeed, value => binding.baselineSpeed = value, profile, nameof(binding.baselineSpeed));
            AddText("专属播放倍率参数", binding.speedParameter, value => binding.speedParameter = value, profile, nameof(binding.speedParameter));
            AddBindingFootstepField(binding);
            var actions = new VisualElement(); actions.style.flexDirection = FlexDirection.Row;
            actions.Add(new Button(() => { selectedTransitionId = null; sourceId = binding.id; RefreshAll(); }) { text = "设为来源" }); actions.Add(new Button(() => { selectedTransitionId = null; targetId = binding.id; RefreshAll(); }) { text = "设为目标" }); inspector.Add(actions);
            inspector.Add(new Button(() => AddTransition(binding.id, targetId)) { text = "从此状态添加衔接规则", name = "从状态添加移动衔接" });
            if (binding.footstepProfile)
            {
                var data = binding.footstepProfile;
                inspector.Add(new Label("动画素材与标记") { style = { unityFontStyleAndWeight = FontStyle.Bold, marginTop = 10 } });
                AddFootstepFields(data);
            }
            inspector.Add(new Button(() => DeleteBinding(binding)) { text = "删除状态绑定" });
        }
        void AddFootstepFields(CombatFootstepProfile data)
        {
            AddText("素材名称", data.displayName, value => data.displayName = value, data);
            AddText("素材搜索别名", data.aliases, value => data.aliases = value, data);
            var clip = new ObjectField("动画片段") { objectType = typeof(AnimationClip), allowSceneObjects = false, value = data.clip, name = nameof(data.clip) };
            clip.RegisterValueChangedCallback(evt => Mutate(data, "修改脚步动画", () =>
            {
                var animation = evt.newValue as AnimationClip;
                if (!data.clip && animation)
                {
                    data.looping = animation.isLooping;
                    if (data.displayName == "新脚步素材") data.name = data.displayName = animation.name;
                }
                data.clip = animation;
            }));
            inspector.Add(clip);
            var looping = new Toggle("循环素材") { value = data.looping, name = nameof(data.looping) }; looping.RegisterValueChangedCallback(evt => Mutate(data, "修改脚步循环", () => data.looping = evt.newValue)); inspector.Add(looping);
            var fps = new IntegerField("编辑帧率") { value = data.authoringFps, isDelayed = true }; fps.RegisterValueChangedCallback(evt => Mutate(data, "修改标记吸帧", () => data.authoringFps = Mathf.Clamp(evt.newValue, 1, 240))); inspector.Add(fps);
            inspector.Add(new Button(() => Selection.activeObject = data) { text = "定位脚步资产" });
        }
        void AddText(string label, string value, Action<string> assign, UnityEngine.Object owner, string fieldName = null)
        { var field = new TextField(label) { value = value ?? "", isDelayed = true, name = fieldName, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) }; field.RegisterValueChangedCallback(evt => Mutate(owner, "修改" + label, () => assign(evt.newValue))); inspector.Add(field); }
        void AddFloat(string label, float value, Action<float> assign, UnityEngine.Object owner, string fieldName = null)
        { var field = new FloatField(label) { value = value, isDelayed = true, name = fieldName, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) }; field.RegisterValueChangedCallback(evt => Mutate(owner, "修改" + label, () => assign(evt.newValue))); inspector.Add(field); }
        void Mutate(UnityEngine.Object owner, string title, Action change)
        { if (!owner) return; Undo.RecordObjects(new UnityEngine.Object[] { owner, this }, title); change(); EditorUtility.SetDirty(owner); RefreshAll(); }
        void AddBinding()
        {
            if (!profile) return;
            Mutate(profile, "添加移动状态", () =>
            {
                profile.states ??= new List<CombatLocomotionStateBinding>();
                var binding = new CombatLocomotionStateBinding { motionSource = CombatLocomotionMotionSource.BakedRootMotion };
                profile.states.Add(binding);
                selectedBindingId = binding.id;
                selectedTransitionId = null;
            });
        }
        void DeleteBinding(CombatLocomotionStateBinding binding)
        { Mutate(profile, "删除移动状态绑定", () => { profile.states.Remove(binding); profile.transitions?.RemoveAll(rule => rule != null && (rule.sourceId == binding.id || !rule.requestAction && rule.targetId == binding.id)); if (selectedBindingId == binding.id) selectedBindingId = null; }); }
        void CreateProfile()
        {
            string path = EditorUtility.SaveFilePanelInProject("创建移动状态绑定", "移动状态绑定", "asset", "选择移动状态绑定的保存位置。"); if (string.IsNullOrEmpty(path)) return;
            var value = CreateInstance<CombatLocomotionProfile>(); AssetDatabase.CreateAsset(value, path); Undo.RegisterCreatedObjectUndo(value, "创建移动状态绑定"); ClearWorkspaceDiagnostics(); profile = value; standalone = null; materialPickerMode = false; sourceId = targetId = selectedBindingId = selectedTransitionId = null; RefreshAll();
            ViewRoot.Q<ObjectField>("移动状态绑定选择").SetValueWithoutNotify(profile);
        }
        void Validate()
        {
            if (validationMessage == null) return;
            var issues = new List<CombatLocomotionControllerValidation.ConfigurationError>();
            var errors = FootstepMode ? new List<string>() : CombatLocomotionControllerValidation.Validate(profile, true, issues);
            if (standalone)
            {
                CombatFootstepPlanner.Validate(standalone, errors);
                foreach (string error in errors)
                    issues.Add(new CombatLocomotionControllerValidation.ConfigurationError(error, standalone, "脚步标记配置"));
            }
            var warnings = FootstepMode ? new List<CombatLocomotionControllerValidation.ExecutionWarning>() : CombatLocomotionControllerValidation.GetExecutionWarnings(profile);
            validationMessage.text = errors.Count > 0 ? string.Join("\n", errors) : warnings.Count > 0 ? "状态绑定校验通过，但有 " + warnings.Count + " 项衔接执行风险；详见 Console。" : "校验通过。标记精度与动作姿态仍需逐帧检查。";
            var entries = new List<CombatDiagnosticEntry>();
            UnityEngine.Object context = standalone ? (UnityEngine.Object)standalone : profile;
            if (FootstepMode && !standalone)
                entries.Add(CombatDiagnosticEntry.Info("select-material", "脚步标记", footstepSet ? "请选择或添加脚步素材。" : "请选择或新建脚步集。", footstepSet));
            else if (!context) entries.Add(CombatDiagnosticEntry.Info("select-asset", "移动校验", "请选择移动状态绑定，或在“编辑模式”中选择脚步素材。"));
            else if (errors.Count == 0)
            {
                if (warnings.Count == 0) entries.Add(CombatDiagnosticEntry.Info("valid", "移动校验", "移动配置校验通过。", context));
                entries.Add(CombatDiagnosticEntry.Info("pose-check", "脚步标记", "可在脚步时间轴中逐帧核对标记与动作姿态。", context, OpenFootstepTimeline));
            }
            else
                for (int i = 0; i < issues.Count; i++)
                {
                    var issue = issues[i];
                    var diagnosticProfile = profile;
                    entries.Add(CombatDiagnosticEntry.Error("validation-" + i, "移动校验", issue.Message, context,
                        () => LocateConfiguration(diagnosticProfile, issue.Target, issue.Field)));
                }
            for (int i = 0; i < warnings.Count; i++)
            {
                var warning = warnings[i];
                var diagnosticProfile = profile;
                object target = (object)warning.Rule ?? warning.State;
                entries.Add(CombatDiagnosticEntry.Warning("execution-" + (warning.Rule?.id ?? warning.State?.id ?? "") + "-" + i, "移动衔接", warning.Message, context,
                    () => LocateConfiguration(diagnosticProfile, target, warning.Field)));
            }
            var materials = FootstepMode ? (standalone ? new[] { standalone } : null) : profile?.states?.Where(item => item != null).Select(item => item.footstepProfile).Where(item => item).Distinct().ToArray();
            if (materials != null)
                for (int i = 0; i < materials.Length; i++)
                {
                    var material = materials[i]; string name = material.displayName ?? "";
                    if (name.Contains("模板") || name.Contains("待校准") || name.Contains("待逐帧校准"))
                    {
                        var set = FootstepMode ? footstepSet : profile?.footstepSet;
                        entries.Add(CombatDiagnosticEntry.Warning("calibration-" + i, "脚步标记", name + "：人工模板标记尚待逐帧校准。", material,
                            () => LocateFootstepMaterial(set, material)));
                    }
                }
            diagnostics?.SetGroup("locomotion.validation", entries);
        }
        void RefreshPreview(float time)
        {
            RefreshTimelineTransitionMarkers(false);
            if (PreviewSuspended) { ReleaseEditPreview(); ShowPreviewPause(); RepaintWorkspace(); return; }
            if (previewMessage == null) return;
            if (SelectedTransition?.requestAction == true)
            {
                posePlaying = false;
                preview?.PauseLocomotion();
                play?.SetEnabled(false);
                ViewRoot.Q("移动预览定位切换")?.SetEnabled(false);
                elapsed?.SetEnabled(false);
                playbackSummary.text = "";
                SetPreviewDiagnostic("进入 Play 模式，在来源状态松开移动输入，验证自动执行的战斗动作。", CombatDiagnosticSeverity.Information);
                RepaintWorkspace();
                return;
            }
            ViewRoot.Q("移动预览定位切换")?.SetEnabled(true);
            elapsed?.SetEnabled(true);
            if (FootstepMode && !standalone)
            {
                play.SetEnabled(false); elapsed.SetEnabled(false);
                SetPreviewDiagnostic("选择脚步素材后可预览动画。", CombatDiagnosticSeverity.Information);
                RepaintWorkspace(); return;
            }
            if (!standalone && !profile)
            {
                SetPreviewDiagnostic("请选择移动状态绑定后检查衔接，或切换到脚步素材编辑模式。", CombatDiagnosticSeverity.Information);
                play?.SetEnabled(false); return;
            }
            if (preview == null) preview = new CombatPreview(previewCamera);
            preview.LightIntensity = previewLightIntensity;
            if (standalone)
            {
                if (configuredStandalone != standalone || configuredModel != previewModel)
                { preview.ConfigureFootstep(previewModel); configuredStandalone = standalone; configuredModel = previewModel; previewProfile = null; previewController = null; }
                if (!previewModel || !previewModel.GetComponentInChildren<Animator>())
                { posePlaying = false; play.SetEnabled(false); SetPreviewDiagnostic("预览模型缺少动画组件，请在预览设置中选择带骨骼的导入模型。", CombatDiagnosticSeverity.Error); }
                else if (standalone.clip && standalone.Duration > 0)
                {
                    preview.Seek(new CombatAction { clip = standalone.clip, duration = standalone.Duration }, sourceCut);
                    elapsed.highValue = standalone.Duration; elapsed.SetValueWithoutNotify(sourceCut); play.SetEnabled(true);
                    SetPreviewDiagnostic("单素材姿态检查：先确认左右脚接触，再配置支撑标记。", CombatDiagnosticSeverity.Information);
                }
                else { posePlaying = false; play.SetEnabled(false); SetPreviewDiagnostic("请选择有效的动画片段。", CombatDiagnosticSeverity.Error); }
                play.text = posePlaying ? "暂停素材" : "播放素材"; RepaintWorkspace(); return;
            }
            if (previewProfile != profile || configuredModel != previewModel || previewController != (profile ? profile.controller : null))
            { preview.ConfigureLocomotion(previewModel, profile); configuredStandalone = null; posePlaying = false; previewProfile = profile; configuredModel = previewModel; previewController = profile ? profile.controller : null; }
            string reason;
            bool success = SelectedTransition != null
                ? preview.SeekLocomotionRule(selectedTransitionId, sourceCut, Mathf.Max(0, time), out reason, true)
                : preview.SeekLocomotion(sourceId, targetId, sourceCut, blendSeconds, Mathf.Max(0, time), synchronizeRate, out reason, useTargetAnchor ? targetAnchorTime : -1, anchorFoot, true);
            if (success)
            {
                var plan = preview.LocomotionPlan; var match = plan.Match;
                targetTimeline.SetCursor(plan.TargetTime);
                string alignment = plan.Mode == CombatLocomotionTransitionMode.FixedStart ? "指定目标起点"
                    : (match.sourcePhase.contact
                        ? "匹配" + (match.sourcePhase.foot == CombatFoot.Left ? "左脚" : "右脚") + "支撑 "
                        : "双脚腾空阶段 ") + (match.sourcePhase.progress * 100).ToString("F0") + "%";
                string message = (SelectedTransition != null ? "指定规则预览（不检查移动意图与条件）：" + SelectedTransition.displayName + "。\n" : "自由衔接预览：") +
                    alignment +
                    " → 目标 " + plan.TargetTime.ToString("F3") + " 秒；" + (plan.SynchronizesRate ? "混合期目标速度参数 " + plan.TargetSpeedMultiplier.ToString("F2") : "保持原速度") + "。";
                SetPreviewDiagnostic(message, CombatDiagnosticSeverity.Information);
            }
            else
            {
                if (preview.LocomotionConfigurationInvalid)
                {
                    Validate();
                    previewMessage.text = "配置校验失败，请在 Console 定位对应配置。";
                    diagnostics?.ClearGroup("locomotion.preview");
                }
                else SetPreviewDiagnostic(reason, CombatDiagnosticSeverity.Error);
                playbackSummary.text = "预览未就绪；具体原因见 Console。";
            }
            elapsed.highValue = Mathf.Max(.01f, preview.LocomotionDuration); elapsed.SetValueWithoutNotify(preview.LocomotionCursor);
            play.SetEnabled(preview.LocomotionPlan != null); play.text = "播放来源 → 目标";
            ViewRoot.Q("移动预览定位切换").SetEnabled(preview.LocomotionPlan != null);
            RefreshLocomotionPlaybackDisplay(); RepaintWorkspace();
        }
        void RefreshLocomotionPlaybackDisplay()
        {
            var plan = preview?.LocomotionPlan;
            RefreshTimelineTransitionMarkers(plan != null);
            if (plan == null || standalone) return;
            bool before = preview.LocomotionCursor < preview.LocomotionCutTime - .000001f;
            string stage = before ? plan.Source.displayName : plan.Target.displayName;
            playbackSummary.text = "当前：" + stage + " · 切换时刻 " + preview.LocomotionCutTime.ToString("F2") + " 秒 · " +
                (plan.Target.footstepProfile.looping ? "目标播放一轮" : "目标播放至末帧") + " · WASD 流程在 Play 模拟中验证";
            if (preview.TryGetLocomotionState(plan.Source.layer, out var current, out var next, out bool blending))
            {
                if (current.fullPathHash == plan.Source.StateHash)
                    sourceTimeline.SetCursor(ClipCursor(plan.Source, current.normalizedTime));
                var targetState = blending ? next : current;
                targetTimeline.SetCursor(targetState.fullPathHash == plan.Target.StateHash ? ClipCursor(plan.Target, targetState.normalizedTime) : plan.TargetTime);
            }
        }
        void RefreshTimelineTransitionMarkers(bool planned)
        {
            float? departure = null, entry = null;
            if (!FootstepMode)
            {
                var feet = Source?.footstepProfile;
                if (feet && feet.clip && feet.Duration > 0)
                {
                    departure = sourceCut;
                    var rule = SelectedTransition;
                    if (rule?.departureMode == CombatLocomotionDepartureMode.NextFootstep)
                        departure = CombatLocomotionDeparture.TryGetNextEvent(feet, rule.departureEvent,
                            sourceCut / feet.Duration, out float phase, out _) ? phase * feet.Duration : (float?)null;
                    var plan = planned ? preview?.LocomotionPlan : null;
                    if (plan != null) { departure = preview.LocomotionSourceCut; entry = plan.TargetTime; }
                }
            }
            sourceTimeline?.SetTransitionMarker(departure, "切换");
            targetTimeline?.SetTransitionMarker(entry, "切入");
        }
        static float ClipCursor(CombatLocomotionStateBinding state, float normalizedTime) =>
            (state.footstepProfile.looping ? Mathf.Repeat(normalizedTime, 1) : Mathf.Clamp01(normalizedTime)) * state.footstepProfile.Duration;
        void TogglePlayback()
        {
            if (PreviewSuspended) { ShowPreviewPause(); return; }
            if (standalone) { if (sourceCut >= standalone.Duration) SetSourceCut(0); posePlaying = !posePlaying; play.text = posePlaying ? "暂停素材" : "播放素材"; return; }
            if (preview?.LocomotionPlaying == true) preview.PauseLocomotion();
            else { if (preview == null || preview.LocomotionPlan == null || preview.LocomotionCursor >= preview.LocomotionDuration) RefreshPreview(0); preview?.PlayLocomotion(); }
            play.text = preview?.LocomotionPlaying == true ? "暂停播放" : "播放来源 → 目标";
        }
        void UpdatePreview()
        {
            double now = EditorApplication.timeSinceStartup; float delta = Mathf.Clamp((float)(now - lastUpdate), 0, .1f); lastUpdate = now;
            if (PreviewSuspended) return;
            if (workspaceRoot != null && !workspaceActive) return;
            if (standalone && posePlaying)
            {
                float next = sourceCut + delta;
                if (next >= standalone.Duration) { if (standalone.looping) next %= Mathf.Max(.001f, standalone.Duration); else { next = standalone.Duration; posePlaying = false; } }
                SetSourceCut(next); return;
            }
            if (preview?.LocomotionPlaying != true) return;
            preview.TickLocomotion(delta); elapsed?.SetValueWithoutNotify(preview.LocomotionCursor);
            if (play != null) play.text = preview.LocomotionPlaying ? "暂停播放" : "播放来源 → 目标";
            RefreshLocomotionPlaybackDisplay(); RepaintWorkspace();
        }
    }
}
