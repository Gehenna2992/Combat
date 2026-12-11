using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatFootstepWindow
    {
        VisualElement workspaceRoot;
        CombatDiagnosticsPanel diagnostics;
        Action hostRepaint;
        bool workspaceActive, embeddedOwner;
        [SerializeField] bool materialPickerMode;
        VisualElement ViewRoot => workspaceRoot ?? rootVisualElement;
        UnityEngine.Object WorkspaceAsset => FootstepMode ? (UnityEngine.Object)footstepSet : profile;
        public bool WorkspaceActive => workspaceRoot != null && workspaceActive;
        internal CombatActionSet LinkedActionSet => profile ? profile.actionSet : null;

        static CombatFootstepWindow StandaloneWindow()
        {
            var existing = Resources.FindObjectsOfTypeAll<CombatFootstepWindow>()
                .FirstOrDefault(window => !window.embeddedOwner);
            return existing ? existing : CreateInstance<CombatFootstepWindow>();
        }

        /// <summary>Creates a content owner without opening a second native editor window.</summary>
        public static CombatFootstepWindow CreateEmbedded(VisualElement parent, CombatDiagnosticsPanel diagnostics, Action hostRepaint, bool initialPreviewSuspended = false, string layoutScope = "workbench.locomotion")
        {
            if (parent == null) throw new ArgumentNullException(nameof(parent));
            if (diagnostics == null) throw new ArgumentNullException(nameof(diagnostics));
            var owner = CreateInstance<CombatFootstepWindow>();
            owner.hideFlags = HideFlags.HideAndDontSave;
            owner.embeddedOwner = true;
            owner.layoutPersistenceScope = layoutScope;
            owner.previewSuspended |= initialPreviewSuspended;
            owner.workspaceRoot = parent; owner.diagnostics = diagnostics; owner.hostRepaint = hostRepaint;
            parent.style.flexGrow = 1; parent.style.minHeight = 0;
            owner.CreateGUI();
            return owner;
        }

        public void SetWorkspaceActive(bool active)
        {
            if (!active) foreach (var binding in paneLayouts) binding.FinishResize();
            workspaceActive = active;
            lastUpdate = EditorApplication.timeSinceStartup;
            if (!active) PauseWorkspacePlayback();
            else { RestorePaneLayouts(); RepaintWorkspace(); }
        }

        void PauseWorkspacePlayback()
        {
            posePlaying = false; preview?.PauseLocomotion(); CancelWorkspaceNavigation();
            if (play != null) play.text = FootstepMode ? "播放素材" : "播放来源 → 目标";
        }

        public void CancelWorkspaceNavigation()
        {
            preview?.CancelInteraction(); sourceTimeline?.CancelInteraction(); targetTimeline?.CancelInteraction();
            relationshipView?.CancelInteraction();
        }

        void RepaintWorkspace()
        {
            if (workspaceRoot == null) Repaint();
            else
            {
                if (!workspaceActive) return;
                ViewRoot.Q<IMGUIContainer>("移动衔接预览视口")?.MarkDirtyRepaint();
                hostRepaint?.Invoke();
            }
        }

        public void ConfigureWorkspace(CombatLocomotionProfile profile = null, bool network = false, CombatFootstepSet set = null, CombatFootstepProfile entry = null)
        {
            if (!profile && !set) return;
            if (profile) this.profile = profile;
            if (set)
            {
                filter = "";
                SelectFootstepSet(set, entry);
                return;
            }
            PauseWorkspacePlayback(); ClearTimelineSelections(); ClearWorkspaceDiagnostics();
            standalone = null; materialPickerMode = false;
            sourceId = targetId = selectedBindingId = selectedTransitionId = null;
            sourceCut = 0; networkGraphMode = network;
            RefreshAll();
            if (network) relationshipView?.FrameAll();
        }

        void RefreshAssetSelectors()
        {
            bool material = FootstepMode;
            var state = ViewRoot.Q<ObjectField>("移动状态绑定选择");
            var feet = ViewRoot.Q<ObjectField>("脚步集选择");
            if (state != null) state.style.display = material ? DisplayStyle.None : DisplayStyle.Flex;
            if (feet != null) feet.style.display = material ? DisplayStyle.Flex : DisplayStyle.None;
            var mode = ViewRoot.Q<ToolbarMenu>("移动编辑模式");
            if (mode != null) mode.text = material ? "脚步素材" : "状态衔接";
        }

        void BuildStandaloneDiagnostics()
        {
            diagnostics = new CombatDiagnosticsPanel(); diagnostics.SetScope("locomotion.");
            diagnostics.style.flexGrow = 0; diagnostics.style.height = 26;
            diagnostics.ExpandedChanged += expanded => diagnostics.style.height = expanded ? 175 : 26;
        }

        void ClearWorkspaceDiagnostics()
        {
            diagnostics?.ClearGroup("locomotion.validation"); diagnostics?.ClearGroup("locomotion.preview");
            diagnostics?.ClearGroup("locomotion.simulation"); diagnostics?.ClearGroup("locomotion.model");
        }

        void SetPreviewDiagnostic(string message, CombatDiagnosticSeverity severity)
        {
            if (previewMessage != null) previewMessage.text = message;
            // A diagnostic belongs to the rule and cut that produced it, even after the user opens asset settings.
            var diagnosticProfile = profile;
            var rule = SelectedTransition;
            if (rule == null && profile && !FootstepMode)
            {
                // Free preview may have a matching saved rule; never guess between parallel branches.
                var matches = profile.transitions?.Where(item => item != null && item.sourceId == sourceId && item.targetId == targetId).Take(2).ToArray();
                if (matches?.Length == 1) rule = matches[0];
            }
            string ruleId = rule?.id;
            float diagnosticCut = sourceCut;
            bool showPreviewSettings = message != null && message.Contains("模型");
            Action locate = ruleId == null ? () => OpenFootstepTimeline(showPreviewSettings) : () =>
            {
                if (LocateTransitionConfiguration(diagnosticProfile, ruleId, diagnosticCut))
                    OpenFootstepTimeline(showPreviewSettings);
            };
            diagnostics?.SetGroup("locomotion.preview", new[] {
                new CombatDiagnosticEntry("current-preview", severity, "移动预览", message,
                    standalone ? (UnityEngine.Object)standalone : WorkspaceAsset, locate)
            });
        }

        internal bool LocateTransitionConfiguration(CombatLocomotionProfile diagnosticProfile, string ruleId, float? previewCut = null)
        {
            var rule = diagnosticProfile ? diagnosticProfile.FindTransition(ruleId) : null;
            if (rule == null) return false;
            if (profile != diagnosticProfile || FootstepMode) ConfigureWorkspace(diagnosticProfile);
            materialPickerMode = false;
            if (!MatchesTransitionSearch(diagnosticProfile, rule, filter)) filter = "";
            networkGraphMode = false;
            if (!SelectTransition(ruleId, previewCut)) return false;
            var configuration = ViewRoot.Q<ScrollView>("脚步所选项配置");
            if (configuration != null) configuration.scrollOffset = Vector2.zero;
            // Scroll after layout, and ignore a pending request if selection has already changed.
            var list = stateList;
            list?.schedule.Execute(() =>
            {
                if (profile != diagnosticProfile || FootstepMode || selectedTransitionId != ruleId) return;
                var row = list.Q<Button>("移动规则-" + ruleId);
                if (row != null) list.ScrollTo(row);
            });
            return true;
        }

        void OpenFootstepTimeline() => OpenFootstepTimeline(previewMessage != null && previewMessage.text.Contains("模型"));

        void OpenFootstepTimeline(bool showPreviewSettings)
        {
            networkGraphMode = false; RefreshNetworkView();
            if (showPreviewSettings)
            {
                var settings = ViewRoot.Q<ToolbarToggle>("移动预览设置");
                if (settings != null) settings.value = true;
            }
        }

        void ShowAssetSettings()
        {
            selectedBindingId = selectedTransitionId = null;
            ClearTimelineSelections(); RefreshList(); RefreshInspector(); RefreshNetworkView();
        }

        [Serializable]
        sealed class WorkspaceState
        {
            public CombatLocomotionProfile profile;
            public CombatFootstepSet footstepSet;
            public GameObject previewModel;
            public bool hasPreviewLighting;
            public float previewLightIntensity;
            public string profileGuid, modelGuid;
            public string footstepSetGuid, footstepObjectId;
            public string sourceId, targetId, selectedBindingId, selectedTransitionId, filter;
            public float sourceCut, blendSeconds, targetAnchorTime;
            public bool synchronizeRate, useTargetAnchor, networkGraphMode, materialPickerMode;
            public CombatFoot anchorFoot;
            public CombatPreviewCamera camera;
            public string simulatedSelfTags, simulatedTargetTags;
            public string simulatedSelfAttributes, simulatedTargetAttributes, simulatedRegistered;
            public float simulatedSpeed, simulatedAngle, simulatedWaiting, simulatedResource;
            public bool simulatedGrounded;
            public List<InspectorFoldoutState> inspectorFoldouts;
            public CombatPaneLayout paneLayout;
        }

        public string CaptureWorkspaceState() => JsonUtility.ToJson(new WorkspaceState
        {
            profile = profile, footstepSet = footstepSet, previewModel = previewModel,
            hasPreviewLighting = true, previewLightIntensity = previewLightIntensity,
            profileGuid = AssetGuid(profile), modelGuid = AssetGuid(previewModel),
            footstepSetGuid = AssetGuid(footstepSet),
            footstepObjectId = standalone && AssetDatabase.Contains(standalone) ? GlobalObjectId.GetGlobalObjectIdSlow(standalone).ToString() : "",
            sourceId = sourceId, targetId = targetId, selectedBindingId = selectedBindingId, selectedTransitionId = selectedTransitionId, filter = filter,
            sourceCut = sourceCut, blendSeconds = blendSeconds, targetAnchorTime = targetAnchorTime,
            synchronizeRate = synchronizeRate, useTargetAnchor = useTargetAnchor, networkGraphMode = networkGraphMode, materialPickerMode = materialPickerMode,
            anchorFoot = anchorFoot, camera = previewCamera,
            simulatedSelfTags = simulatedSelfTags, simulatedTargetTags = simulatedTargetTags,
            simulatedSelfAttributes = simulatedSelfAttributes, simulatedTargetAttributes = simulatedTargetAttributes, simulatedRegistered = simulatedRegistered,
            simulatedSpeed = simulatedSpeed, simulatedAngle = simulatedAngle, simulatedWaiting = simulatedWaiting, simulatedResource = simulatedResource, simulatedGrounded = simulatedGrounded,
            inspectorFoldouts = CaptureInspectorFoldouts(), paneLayout = paneLayout
        });

        public void RestoreWorkspaceState(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            WorkspaceState state;
            try { state = JsonUtility.FromJson<WorkspaceState>(json); }
            catch (ArgumentException) { return; }
            if (state == null) return;
            PauseWorkspacePlayback(); ClearTimelineSelections(); ClearWorkspaceDiagnostics();
            preview?.Dispose(); preview = null; configuredModel = null; configuredStandalone = null; previewProfile = null; previewController = null;
            profile = RestoreAsset(state.profileGuid, state.profile); previewModel = RestoreAsset(state.modelGuid, state.previewModel);
            footstepSet = RestoreAsset(state.footstepSetGuid, state.footstepSet);
            standalone = footstepSet && GlobalObjectId.TryParse(state.footstepObjectId ?? "", out var footstepId)
                ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(footstepId) as CombatFootstepProfile
                : null;
            previewLightIntensity = state.hasPreviewLighting ? CombatPreviewLighting.Normalize(state.previewLightIntensity) : 1;
            sourceId = state.sourceId; targetId = state.targetId; selectedBindingId = state.selectedBindingId; selectedTransitionId = state.selectedTransitionId; filter = state.filter ?? "";
            sourceCut = state.sourceCut; blendSeconds = state.blendSeconds; targetAnchorTime = state.targetAnchorTime;
            synchronizeRate = state.synchronizeRate; useTargetAnchor = state.useTargetAnchor; networkGraphMode = state.networkGraphMode; materialPickerMode = state.materialPickerMode;
            anchorFoot = state.anchorFoot; previewCamera = state.camera ?? new CombatPreviewCamera();
            simulatedSelfTags = state.simulatedSelfTags; simulatedTargetTags = state.simulatedTargetTags;
            simulatedSelfAttributes = state.simulatedSelfAttributes; simulatedTargetAttributes = state.simulatedTargetAttributes; simulatedRegistered = state.simulatedRegistered;
            simulatedSpeed = state.simulatedSpeed; simulatedAngle = state.simulatedAngle; simulatedWaiting = state.simulatedWaiting; simulatedResource = state.simulatedResource; simulatedGrounded = state.simulatedGrounded;
            RestoreInspectorFoldouts(state.inspectorFoldouts);
            if (state.paneLayout != null) { paneLayout = state.paneLayout; RestorePaneLayouts(); }
            RefreshAll();
            // Simulator fields are built once; synchronize them after restoring the saved authoring state.
            RestoreSimulatorFields();
            ViewRoot.Q<ObjectField>("移动预览模型")?.SetValueWithoutNotify(previewModel);
            ViewRoot.Q<Slider>("移动预览光源强度")?.SetValueWithoutNotify(previewLightIntensity);
        }

        static string AssetGuid(UnityEngine.Object asset) => asset ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset)) : "";
        static T RestoreAsset<T>(string guid, T fallback) where T : UnityEngine.Object
            => string.IsNullOrEmpty(guid) ? fallback : AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(guid));

        void RestoreSimulatorFields()
        {
            ViewRoot.Q<TextField>("模拟自身标签")?.SetValueWithoutNotify(simulatedSelfTags ?? "");
            ViewRoot.Q<TextField>("模拟目标标签")?.SetValueWithoutNotify(simulatedTargetTags ?? "");
            ViewRoot.Q<TextField>("模拟自身属性")?.SetValueWithoutNotify(simulatedSelfAttributes ?? "");
            ViewRoot.Q<TextField>("模拟目标属性")?.SetValueWithoutNotify(simulatedTargetAttributes ?? "");
            ViewRoot.Q<TextField>("模拟自定义条件")?.SetValueWithoutNotify(simulatedRegistered ?? "");
            ViewRoot.Q<FloatField>("模拟移动速度")?.SetValueWithoutNotify(simulatedSpeed);
            ViewRoot.Q<FloatField>("模拟移动转向")?.SetValueWithoutNotify(simulatedAngle);
            ViewRoot.Q<FloatField>("模拟移动等待")?.SetValueWithoutNotify(simulatedWaiting);
            ViewRoot.Q<FloatField>("模拟自身资源")?.SetValueWithoutNotify(simulatedResource);
            ViewRoot.Q<Toggle>("模拟移动着地")?.SetValueWithoutNotify(simulatedGrounded);
        }
    }
}
