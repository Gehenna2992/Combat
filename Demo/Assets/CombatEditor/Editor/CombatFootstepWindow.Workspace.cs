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
        VisualElement configurationHighlight;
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

        internal bool LocateTransitionConfiguration(CombatLocomotionProfile diagnosticProfile, string ruleId, float? previewCut = null, string fieldName = null)
        {
            var rule = diagnosticProfile ? diagnosticProfile.FindTransition(ruleId) : null;
            if (rule == null) return false;
            if (profile != diagnosticProfile || FootstepMode) ConfigureWorkspace(diagnosticProfile);
            materialPickerMode = false;
            if (!MatchesTransitionSearch(diagnosticProfile, rule, filter)) filter = "";
            networkGraphMode = false;
            if (!SelectTransition(ruleId, previewCut)) return false;
            ScrollToListItem("移动规则-" + ruleId);
            RevealConfigurationField(fieldName);
            return true;
        }

        void LocateConfiguration(CombatLocomotionProfile diagnosticProfile, object target, string fieldName)
        {
            if (target is CombatFootstepProfile material)
            {
                LocateFootstepMaterial(footstepSet, material);
                return;
            }
            if (!diagnosticProfile) return;
            if (profile != diagnosticProfile || FootstepMode) ConfigureWorkspace(diagnosticProfile);

            if (target is CombatLocomotionStateBinding state &&
                !string.IsNullOrWhiteSpace(state.id) && profile.Find(state.id) == state &&
                profile.states.Count(item => item?.id == state.id) == 1)
            {
                if (fieldName == "脚步标记配置" && profile.footstepSet && profile.footstepSet.Contains(state.footstepProfile))
                {
                    LocateFootstepMaterial(profile.footstepSet, state.footstepProfile);
                    return;
                }
                if (!MatchesSearch(state, filter))
                {
                    filter = "";
                    search?.SetValueWithoutNotify(filter);
                }
                SelectState(state.id);
                ScrollToListItem("移动状态-" + state.id);
                if (fieldName == "脚步标记配置" || (fieldName == nameof(state.footstepProfile) && !profile.footstepSet))
                    fieldName = nameof(profile.footstepSet);
                RevealConfigurationField(ConfigurationFieldName(fieldName));
                return;
            }
            if (target is CombatLocomotionTransitionRule rule &&
                !string.IsNullOrWhiteSpace(rule.id) && profile.FindTransition(rule.id) == rule &&
                profile.transitions.Count(item => item?.id == rule.id) == 1)
            {
                bool inherited = rule.strategy && !rule.overrideStrategy;
                string field = ConfigurationFieldName(fieldName);
                if (inherited && (field == "移动规则速度协调" || field == "移动规则起播方式" ||
                    field == "移动规则混合时长" || field == "移动规则目标起点" || field == "移动规则锚点时间"))
                {
                    LocateTransitionConfiguration(profile, rule.id, fieldName: "移动规则覆盖策略");
                    var reuse = inspector?.Q<Foldout>("移动规则公共策略设置");
                    if (reuse != null) reuse.value = true;
                }
                else LocateTransitionConfiguration(profile, rule.id, fieldName: field);
                return;
            }
            OpenMovementSettings();
            if (target != null)
            {
                Selection.activeObject = diagnosticProfile;
                EditorGUIUtility.PingObject(diagnosticProfile);
            }
            RevealConfigurationField(ConfigurationFieldName(fieldName));
        }

        void LocateFootstepMaterial(CombatFootstepSet set, CombatFootstepProfile material)
        {
            if (!material) return;
            if (!set || !set.Contains(material))
            {
                Selection.activeObject = material;
                EditorGUIUtility.PingObject(material);
                return;
            }
            if (!FootstepMode || footstepSet != set || standalone != material || !string.IsNullOrEmpty(filter))
            {
                filter = "";
                SelectFootstepSet(set, material);
            }
            else ClearTimelineSelections();
            OpenFootstepTimeline(false);
            if (!material.clip || !CombatValidation.Finite(material.Duration) || material.Duration <= 0)
            {
                RefreshInspector();
                RevealConfigurationField(nameof(material.clip));
            }
            else RevealConfigurationField(null);
        }

        static string ConfigurationFieldName(string field) => field switch
        {
            nameof(CombatLocomotionStateBinding.role) => "移动状态用途",
            nameof(CombatLocomotionStateBinding.motionSource) => "移动状态位移来源",
            nameof(CombatLocomotionControlSettings.enabled) => "启用自动移动衔接",
            nameof(CombatLocomotionControlSettings.speedSource) => "移动速度来源",
            nameof(CombatLocomotionControlSettings.deceleration) => "减速度（米／秒²）",
            nameof(CombatLocomotionControlSettings.quickTurnSeconds) => "转向检测时长（秒）",
            nameof(CombatLocomotionTransitionRule.sourceId) => "移动规则来源",
            nameof(CombatLocomotionTransitionRule.targetId) => "移动规则目标",
            nameof(CombatLocomotionTransitionRule.requestedActionId) or nameof(CombatLocomotionTransitionRule.actionBlendSeconds) => "移动规则战斗动作",
            nameof(CombatLocomotionTransitionRule.minimumSourceStateSeconds) => "来源状态持续（秒）",
            nameof(CombatLocomotionTransitionRule.minimumMovingInputSeconds) => "至少持续（秒）",
            nameof(CombatLocomotionTransitionRule.minSpeed) => "移动规则速度开始",
            nameof(CombatLocomotionTransitionRule.minTurnAngle) => "移动规则角度开始",
            nameof(CombatLocomotionTransitionRule.trigger) => "移动规则触发方式",
            nameof(CombatLocomotionTransitionRule.completedActionIds) => "移动规则结束动作",
            nameof(CombatLocomotionTransitionRule.departureMode) => "移动规则离开时机",
            nameof(CombatLocomotionTransitionRule.departureEvent) => "移动规则离开事件",
            nameof(CombatLocomotionTransitionRule.maxWaitSeconds) => "移动规则最长等待",
            nameof(CombatLocomotionTransitionRule.windowStart) => "移动规则时间窗口结束",
            nameof(CombatLocomotionTransitionRule.conditions) => "移动规则通用条件",
            nameof(CombatLocomotionTransitionSettings.mode) => "移动规则起播方式",
            nameof(CombatLocomotionTransitionSettings.blendSeconds) => "移动规则混合时长",
            nameof(CombatLocomotionTransitionSettings.targetStartTime) => "移动规则目标起点",
            nameof(CombatLocomotionTransitionSettings.targetAnchorTime) => "移动规则锚点时间",
            _ => field
        };

        void ScrollToListItem(string name)
        {
            var list = stateList;
            var row = list?.Q(name);
            if (row == null) return;
            row.schedule.Execute(() =>
            {
                if (list.Contains(row)) list.ScrollTo(row);
            }).StartingIn(30);
        }

        void RevealConfigurationField(string name)
        {
            var view = inspector;
            if (view == null) return;
            var field = string.IsNullOrEmpty(name) ? null : view.Q(name);
            if (field == null)
            {
                view.scrollOffset = Vector2.zero;
                HighlightConfigurationTarget(detailTitle);
                return;
            }
            for (var parent = field.parent; parent != null && parent != view; parent = parent.parent)
                if (parent is Foldout foldout) foldout.value = true;
            if (field is Foldout section)
            {
                section.value = true;
                field = section.Q<Toggle>(className: Foldout.toggleUssClassName) ?? field;
            }
            HighlightConfigurationTarget(field, view);
        }

        void ClearConfigurationHighlight()
        {
            configurationHighlight?.RemoveFromHierarchy();
            configurationHighlight = null;
        }

        void HighlightConfigurationTarget(VisualElement target, ScrollView view = null)
        {
            ClearConfigurationHighlight();
            if (target == null) return;

            var highlight = new VisualElement { name = "配置定位高亮", pickingMode = PickingMode.Ignore };
            var style = highlight.style;
            var gold = new Color(1f, .76f, .23f);
            style.position = Position.Absolute;
            style.left = style.right = style.top = style.bottom = 0;
            style.borderTopWidth = style.borderBottomWidth = style.borderLeftWidth = style.borderRightWidth = 2;
            style.borderTopColor = style.borderBottomColor = style.borderLeftColor = style.borderRightColor = gold;
            style.backgroundColor = new Color(gold.r, gold.g, gold.b, .13f);
            style.opacity = 0;
            target.hierarchy.Add(highlight);
            configurationHighlight = highlight;

            highlight.schedule.Execute(() =>
            {
                view?.ScrollTo(target);
                style.opacity = 1;
                double started = EditorApplication.timeSinceStartup;
                highlight.schedule.Execute(() =>
                {
                    const float duration = 3f;
                    float elapsed = (float)(EditorApplication.timeSinceStartup - started);
                    if (elapsed >= duration)
                    {
                        ClearConfigurationHighlight();
                        return;
                    }
                    float pulse = .72f + .28f * Mathf.Cos(2 * Mathf.PI * elapsed);
                    style.opacity = pulse * Mathf.Clamp01((duration - elapsed) / .35f);
                }).Every(33);
            }).StartingIn(30);
        }

        void OpenFootstepTimeline() => OpenFootstepTimeline(previewMessage != null && previewMessage.text.Contains("模型"));

        void OpenFootstepTimeline(bool showPreviewSettings)
        {
            networkGraphMode = false; RefreshNetworkView();
            if (showPreviewSettings)
            {
                var settings = ViewRoot.Q<ToolbarToggle>("移动预览设置");
                if (settings != null) settings.value = true;
                HighlightConfigurationTarget(ViewRoot.Q<ObjectField>("移动预览模型"));
            }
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
