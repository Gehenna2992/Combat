using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatFootstepWindow
    {
        [SerializeField] string selectedTransitionId;
        [SerializeField] bool networkGraphMode = true;
        [SerializeField] string simulatedSelfTags = "", simulatedTargetTags = "";
        [SerializeField] string simulatedSelfAttributes = "", simulatedTargetAttributes = "", simulatedRegistered = "";
        [SerializeField] float simulatedSpeed = 1, simulatedAngle, simulatedWaiting, simulatedResource = 100, simulatedMovingSeconds, simulatedStateSeconds;
        [SerializeField] bool simulatedGrounded = true;
        CombatLocomotionRelationshipView relationshipView;
        VisualElement networkGraphPane, networkTimelinePane;
        ToolbarToggle graphTab, timelineTab;
        Foldout simulator;
        Label simulationResult;
        bool switchingTab;
        CombatLocomotionTransitionRule SelectedTransition => profile && !FootstepMode ? profile.FindTransition(selectedTransitionId) : null;
        public string SelectedTransitionId => SelectedTransition?.id;

        CombatLocomotionTransitionRule UniquePairRule()
        {
            if (!profile || FootstepMode || profile.transitions == null) return null;
            CombatLocomotionTransitionRule match = null;
            foreach (var rule in profile.transitions)
            {
                if (rule == null || rule.requestAction || rule.sourceId != sourceId || rule.targetId != targetId) continue;
                if (match != null) return null;
                match = rule;
            }
            return match;
        }

        // An unmarked Idle / Walk pair has no foot phases for the free preview to match.
        // Use a single saved fixed-start transition for playback only, without selecting it.
        CombatLocomotionTransitionRule PreviewRule()
        {
            var selected = SelectedTransition;
            if (selected != null || FootstepMode) return selected;
            if (Source?.footstepProfile?.markers?.Count != 0 && Target?.footstepProfile?.markers?.Count != 0) return null;
            var rule = UniquePairRule();
            return rule != null && rule.enabled && !rule.HasSourceWindow &&
                rule.departureMode == CombatLocomotionDepartureMode.Immediate &&
                rule.EffectiveSettings?.mode == CombatLocomotionTransitionMode.FixedStart ? rule : null;
        }

        void BuildNetworkViews(VisualElement centerPane, VisualElement timelinePane)
        {
            relationshipView?.Dispose();
            var tabs = Toolbar(); centerPane.Add(tabs);
            graphTab = new ToolbarToggle { text = "移动关系图", name = "移动关系图标签" };
            timelineTab = new ToolbarToggle { text = "脚步时间轴", name = "脚步时间轴标签" };
            tabs.Add(graphTab); tabs.Add(timelineTab);
            graphTab.RegisterValueChangedCallback(evt => { if (!switchingTab && evt.newValue) { networkGraphMode = true; RefreshNetworkView(); } });
            timelineTab.RegisterValueChangedCallback(evt => { if (!switchingTab && evt.newValue) { networkGraphMode = false; RefreshNetworkView(); } });
            var simulationToggle = new ToolbarToggle { text = "规则检查", name = "移动规则检查开关" }; tabs.Add(simulationToggle);
            simulator = RememberedFoldout("模拟规则与条件检查", "移动规则检查", true);
            simulator.style.display = DisplayStyle.None; simulator.style.maxHeight = workspaceRoot != null ? 100 : 350; centerPane.Add(simulator);
            simulationToggle.RegisterValueChangedCallback(evt => simulator.style.display = evt.newValue && !FootstepMode ? DisplayStyle.Flex : DisplayStyle.None);
            BuildSimulator();
            networkGraphPane = new VisualElement { name = "移动关系图区" }; networkGraphPane.style.flexGrow = 1; networkGraphPane.style.minHeight = workspaceRoot != null ? 110 : 240; centerPane.Add(networkGraphPane);
            var graphTools = Toolbar(); networkGraphPane.Add(graphTools);
            graphTools.Add(new ToolbarButton(() => AddTransition(sourceId, targetId)) { text = "＋ 衔接规则", name = "添加移动衔接规则" });
            graphTools.Add(new ToolbarButton(() => { networkGraphMode = false; RefreshNetworkView(); }) { text = "检查脚步与衔接" });
            relationshipView = new CombatLocomotionRelationshipView { name = "移动关系图" };
            if (workspaceRoot != null) relationshipView.style.minHeight = 60;
            relationshipView.style.flexGrow = 1; networkGraphPane.Add(relationshipView);
            relationshipView.StateSelected += id => SelectState(id);
            relationshipView.TransitionSelected += id => SelectTransition(id);
            relationshipView.ConnectionRequested += (source, target) => AddTransition(source, target);
            relationshipView.DeleteTransitionRequested += DeleteTransition;
            relationshipView.DuplicateTransitionRequested += DuplicateTransition;
            graphTab.tooltip = "点击状态编辑绑定，点击连线编辑规则；每个素材只需标记一次。从状态连接到目标创建分支。";
            networkTimelinePane = timelinePane; centerPane.Add(timelinePane);
        }

        void RefreshNetworkView()
        {
            if (relationshipView == null) return;
            bool showGraph = !FootstepMode && networkGraphMode;
            switchingTab = true;
            graphTab.SetValueWithoutNotify(showGraph); timelineTab.SetValueWithoutNotify(!showGraph);
            graphTab.SetEnabled(!FootstepMode); switchingTab = false;
            networkGraphPane.style.display = showGraph ? DisplayStyle.Flex : DisplayStyle.None;
            networkTimelinePane.style.display = showGraph ? DisplayStyle.None : DisplayStyle.Flex;
            var simulationToggle = ViewRoot.Q<ToolbarToggle>("移动规则检查开关");
            simulator.style.display = !FootstepMode && simulationToggle.value ? DisplayStyle.Flex : DisplayStyle.None;
            simulationToggle.SetEnabled(!FootstepMode);
            relationshipView.Bind(profile, selectedBindingId, selectedTransitionId);
            timelineTab.tooltip = FootstepMode ? "标记保存在各自的脚步素材中，可被多个状态重复使用。" : PreviewRule() != null
                ? "预览从来源第一帧开始，切换后播放目标。预览切换／请求时间只用于查看姿态；实际 WASD、松键等待与自动跳转请在 Play 模拟中验证。"
                : "当前为自由衔接预览，参数尚未保存为规则。选中连线后可以保存参数，并检查该规则的来源窗口与条件。";
        }

        public bool SelectTransition(string id) => SelectTransition(id, null);

        bool SelectTransition(string id, float? previewCut)
        {
            var rule = profile ? profile.FindTransition(id) : null;
            if (rule == null || FootstepMode) return false;
            selectedTransitionId = rule.id; selectedBindingId = null;
            ClearTimelineSelections(); preview?.PauseLocomotion(); posePlaying = false;
            ExpandTransitionGroup(rule.sourceId);
            sourceCut = previewCut ?? DefaultRulePreviewCut(rule);
            LoadRulePreviewSettings(rule); RefreshAll(); return true;
        }

        float DefaultRulePreviewCut(CombatLocomotionTransitionRule rule)
        {
            var binding = profile.Find(rule.sourceId);
            float duration = binding?.footstepProfile?.Duration ?? 0;
            if (rule.trigger == CombatLocomotionTrigger.StateEnding) return rule.windowStart * duration;
            if (rule.departureMode == CombatLocomotionDepartureMode.NextFootstep) return 0;
            return rule.useSourceWindow ? rule.windowStart * duration : 0;
        }

        public bool SelectState(string id)
        {
            if (!profile || profile.Find(id) == null) return false;
            bool modeChanged = FootstepMode;
            selectedBindingId = id; selectedTransitionId = null; standalone = null; materialPickerMode = false;
            ClearTimelineSelections(); PauseWorkspacePlayback(); InvalidateSimulation();
            if (modeChanged) { filter = ""; RefreshAll(); return true; }
            RefreshList(); RefreshInspector(); RefreshNetworkView(); RefreshRulePreviewControls(); RefreshPreview(0); return true;
        }

        void RestoreRuleSelection()
        {
            if (FootstepMode) { selectedTransitionId = null; return; }
            var rule = SelectedTransition;
            if (rule == null) { selectedTransitionId = null; return; }
            LoadRulePreviewSettings(rule);
        }

        void LoadRulePreviewSettings(CombatLocomotionTransitionRule rule)
        {
            sourceId = rule.sourceId; targetId = rule.requestAction ? null : rule.targetId;
            var settings = rule.EffectiveSettings;
            if (settings == null) return;
            blendSeconds = settings.blendSeconds; synchronizeRate = settings.synchronizeRate;
            useTargetAnchor = settings.useTargetAnchor; anchorFoot = settings.anchorFoot; targetAnchorTime = settings.targetAnchorTime;
        }

        void RefreshRulePreviewControls()
        {
            if (blendTools == null) return;
            var rule = PreviewRule();
            bool automatic = rule != null && SelectedTransition == null;
            bool editable = rule == null || !automatic && !rule.requestAction && (!rule.strategy || rule.overrideStrategy);
            blendTools.SetEnabled(editable); anchorTools.SetEnabled(editable);
            blendTools.tooltip = automatic ? "正在预览已保存的规则。选中连线可修改混合时长。" : "";
            ViewRoot.Q<FloatField>("移动混合时长").SetValueWithoutNotify(automatic ? rule.EffectiveSettings.blendSeconds : blendSeconds);
            sourcePicker.SetEnabled(SelectedTransition == null); targetPicker.SetEnabled(SelectedTransition == null);
            bool sameState = rule?.trigger == CombatLocomotionTrigger.ActionMovementInterrupted && rule.sourceId == rule.targetId;
            bool fixedStart = rule != null && rule.EffectiveSettings?.mode != CombatLocomotionTransitionMode.FootstepSync;
            bool waitFoot = rule?.departureMode == CombatLocomotionDepartureMode.NextFootstep;
            sourceCutField.label = FootstepMode ? "素材时间（秒）" : waitFoot
                ? rule.trigger == CombatLocomotionTrigger.MovementStopped ? "预览松键时间（秒）" : "预览请求时间（秒）" : "预览切换时间（秒）";
            sourceCutField.tooltip = FootstepMode ? "在当前脚步素材中定位预览时间。" : waitFoot
                ? "在来源动画的这个素材时间模拟请求，预览会等待下一次所选脚步标记后切换。仅用于预览，不修改运行规则。"
                : "来源动画播放到这个素材时间后切换，仅用于姿态预览。实际运行由规则的触发方式和离开时机决定。";
            anchorTools.style.display = FootstepMode || fixedStart ? DisplayStyle.None : DisplayStyle.Flex;
            if (sameState) blendTools.style.display = DisplayStyle.None;
            ViewRoot.Q("移动速度协调").style.display = fixedStart ? DisplayStyle.None : DisplayStyle.Flex;
            var simulationCheck = ViewRoot.Q<Button>("检查模拟移动规则");
            if (simulationCheck != null) simulationCheck.SetEnabled(SelectedTransition != null);
        }

        void UpdatePreviewSetting(string title, Action<CombatLocomotionTransitionSettings> ruleChange, Action freeChange)
        {
            if (refreshing) return;
            var rule = SelectedTransition;
            if (rule != null)
            {
                if (rule.strategy && !rule.overrideStrategy) { RefreshAll(); return; }
                Mutate(profile, title, () => { rule.settings ??= new CombatLocomotionTransitionSettings(); ruleChange(rule.settings); });
            }
            else { freeChange(); RefreshAll(); }
        }

        void AppendTransitionList()
        {
            if (!profile) return;
            var tools = new VisualElement(); tools.style.flexDirection = FlexDirection.Row; tools.style.marginTop = 8;
            tools.Add(new Label("衔接规则") { style = { unityFontStyleAndWeight = FontStyle.Bold, flexGrow = 1 } });
            tools.Add(new Button(() => AddTransition(sourceId, targetId)) { text = "＋", name = "移动规则列表添加" }); stateList.Add(tools);
            var rules = profile.transitions;
            if (rules == null || rules.Count == 0)
            {
                stateList.Add(new Label("先绑定状态与素材，再在图中创建衔接规则。") { style = { whiteSpace = WhiteSpace.Normal } });
                return;
            }
            var groups = rules.Where(rule => MatchesTransitionSearch(profile, rule, filter))
                .GroupBy(rule => profile.Find(rule.sourceId))
                .OrderBy(group => group.Key != null ? profile.states.IndexOf(group.Key) : int.MaxValue).ToList();
            foreach (var group in groups)
            {
                string title = group.Key?.displayName ?? "未绑定来源";
                string key = TransitionGroupKey(group.Key);
                var fold = string.IsNullOrWhiteSpace(filter) ? RememberedFoldout(title, key, true) : new Foldout { text = title, name = key, value = true };
                fold.tooltip = group.Key?.stateFullPath;
                stateList.Add(fold);
                foreach (var rule in group)
                {
                    var button = new Button(() => SelectTransition(rule.id)) { text = (rule.enabled ? "" : "（停用）") + rule.displayName,
                        name = "移动规则-" + rule.id, tooltip = StateName(rule.sourceId) + " → " + (rule.requestAction ? "战斗动作" : StateName(rule.targetId)) + "\n触发方式：" + TriggerDescription(rule) + "\n" + rule.aliases };
                    button.style.unityTextAlign = TextAnchor.MiddleLeft; button.style.whiteSpace = WhiteSpace.Normal; button.style.minHeight = 29;
                    if (selectedTransitionId == rule.id) button.style.backgroundColor = new Color(.23f, .29f, .34f);
                    fold.Add(button);
                }
            }
            if (groups.Count == 0)
                stateList.Add(new Label("没有匹配的衔接规则，请调整搜索词。") { name = "移动规则搜索空结果", style = { whiteSpace = WhiteSpace.Normal } });
        }

        static string TransitionGroupKey(CombatLocomotionStateBinding state) => state == null ? "移动规则来源组-未绑定" : "移动规则来源组-" + state.id;

        void ExpandTransitionGroup(string id)
        {
            string key = TransitionGroupKey(profile.Find(id));
            liveInspectorFoldouts[key] = true;
            SaveInspectorFoldoutState(key, true);
        }

        internal static string TriggerDescription(CombatLocomotionTransitionRule rule)
        {
            if (rule.requestAction) return "连续静止 " + rule.minimumSourceStateSeconds.ToString("0.##") + " 秒后执行战斗动作";
            string description = TriggerName(rule.trigger);
            if (rule.trigger != CombatLocomotionTrigger.StateEnding) return description;
            return description + " · " + (rule.windowStart * 100).ToString("0.##") + "%";
        }

        public static bool MatchesTransitionSearch(CombatLocomotionProfile owner, CombatLocomotionTransitionRule rule, string query)
        {
            if (rule == null) return false;
            if (string.IsNullOrWhiteSpace(query)) return true;
            var source = owner ? owner.Find(rule.sourceId) : null;
            var target = owner && !rule.requestAction ? owner.Find(rule.targetId) : null;
            string action = rule.requestAction && owner && owner.actionSet
                ? CombatConfigurationValidation.CollectActions(owner.actionSet, new List<string>()).Find(item => item.id == rule.requestedActionId)?.displayName
                : null;
            string text = action + " " + rule.displayName + " " + rule.aliases + " " + rule.trigger + " " + TriggerName(rule.trigger) + " " + source?.displayName + " " + source?.aliases + " " + target?.displayName + " " + target?.aliases + " " + rule.strategy?.displayName + " " + rule.strategy?.aliases;
            return ChineseInspector.MatchesReferenceSearch(text + " " + rule.id, query);
        }

        string StateName(string id) => profile?.Find(id)?.displayName ?? "未绑定状态";

        public CombatLocomotionTransitionRule AddTransition(string source, string target)
        {
            if (!profile || FootstepMode) return null;
            source = profile.Find(source) != null ? source : profile.states?.FirstOrDefault(item => item != null)?.id;
            target = profile.Find(target) != null ? target : profile.states?.FirstOrDefault(item => item != null && item.id != source)?.id ?? source;
            if (source == null || target == null) return null;
            var rule = new CombatLocomotionTransitionRule { sourceId = source, targetId = target, displayName = StateName(source) + " → " + StateName(target), trigger = CombatLocomotionTrigger.MovementInput, inputRequirement = CombatLocomotionInputRequirement.Moving };
            Mutate(profile, "添加移动衔接规则", () =>
            {
                profile.transitions ??= new List<CombatLocomotionTransitionRule>(); profile.transitions.Add(rule);
                selectedTransitionId = rule.id; selectedBindingId = null; ExpandTransitionGroup(rule.sourceId); ClearTimelineSelections();
            });
            return rule;
        }

        public void DuplicateTransition(string id)
        {
            var rule = profile ? profile.FindTransition(id) : null; if (rule == null) return;
            var copy = rule.Copy(); copy.id = Guid.NewGuid().ToString("N"); copy.displayName += "（副本）";
            Mutate(profile, "复制移动衔接规则", () =>
            {
                profile.transitions.Add(copy);
                selectedTransitionId = copy.id; selectedBindingId = null; ExpandTransitionGroup(copy.sourceId); ClearTimelineSelections();
            });
        }

        public void DeleteTransition(string id)
        {
            var rule = profile ? profile.FindTransition(id) : null; if (rule == null) return;
            Mutate(profile, "删除移动衔接规则", () => { profile.transitions.Remove(rule); if (selectedTransitionId == id) selectedTransitionId = null; ClearTimelineSelections(); });
        }

        void RefreshTransitionInspector()
        {
            var rule = SelectedTransition; if (rule == null) return;
            detailTitle.text = "衔接规则 · " + rule.displayName;
            AddText("规则名称", rule.displayName, value => rule.displayName = value, profile);
            
            AddRuleToggle("启用规则", rule.enabled, value => rule.enabled = value, "移动规则启用");
            AddStatePopup("来源状态", rule.sourceId, value =>
            {
                rule.sourceId = value;
                ExpandTransitionGroup(value);
                if (rule.trigger == CombatLocomotionTrigger.StateEnding) sourceCut = DefaultRulePreviewCut(rule);
            }, "移动规则来源");
            AddRuleToggle("执行战斗动作", rule.requestAction, value => rule.requestAction = value, "移动规则执行动作");
            if (rule.requestAction)
            {
                inspector.Add(new IMGUIContainer(() => DrawTransitionProperties(rule.id, true)) { name = "移动规则战斗动作" });
                if (!profile.actionSet) inspector.Add(new HelpBox("请先给移动配置关联战斗动作集。", HelpBoxMessageType.Info));
            }
            else AddStatePopup("目标状态", rule.targetId, value => rule.targetId = value, "移动规则目标");
            bool sameState = rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted && rule.sourceId == rule.targetId;
            detailTitle.tooltip = rule.requestAction ? TriggerDescription(rule) : TriggerDescription(rule) +
                (rule.useSpeedRange ? "；速度 " + rule.minSpeed.ToString("0.##") + "～" + rule.maxSpeed.ToString("0.##") + " 米／秒" : "") +
                (rule.trigger == CombatLocomotionTrigger.StateDuration ? "；来源状态持续 " + rule.minimumSourceStateSeconds.ToString("0.##") + " 秒" : "") +
                (rule.useMovingInputDuration ? "；连续输入至少 " + rule.minimumMovingInputSeconds.ToString("0.##") + " 秒" : "") +
                (rule.departureMode == CombatLocomotionDepartureMode.NextFootstep ? "；等待下一次" + CombatLocomotionDeparture.EventName(rule.departureEvent) : "；满足来源窗口后离开") +
                (sameState ? "。" : "；姿态混合 " + (rule.EffectiveSettings?.blendSeconds ?? 0).ToString("0.##") + " 秒。");
            var triggers = RememberedFoldout("触发条件", "移动规则触发条件", true); inspector.Add(triggers);
            if (rule.requestAction)
                ControlFloat(triggers, "连续静止时长（秒）", rule.minimumSourceStateSeconds, value => rule.minimumSourceStateSeconds = value);
            else AddAutomaticTriggerFields(rule, triggers);
            var extraNames = new List<string>();
            if (rule.useSpeedRange) extraNames.Add("速度范围");
            if (!rule.requestAction && rule.useMovingInputDuration) extraNames.Add("连续输入时长");
            if (!rule.requestAction && rule.useTurnAngleRange) extraNames.Add("转向角范围");
            if (rule.groundedRequirement != CombatLocomotionGroundedRequirement.Any) extraNames.Add("着地要求");
            if (rule.conditions?.Count > 0) extraNames.Add("通用条件 " + rule.conditions.Count + " 项");
            var extras = RememberedFoldout(extraNames.Count == 0 ? "附加条件（可选）" : "附加条件（已启用 " + extraNames.Count + " 项）", "移动规则附加条件", false);
            extras.tooltip = extraNames.Count == 0 ? "可选的速度、连续输入、转向与通用条件；这些条件需与触发条件同时满足。" : "还需满足：" + string.Join("、", extraNames);
            triggers.Add(extras);
            var aliases = new TextField("搜索别名") { value = rule.aliases, isDelayed = true, tooltip = CombatLocomotionInspectorGUI.Tooltip("搜索别名") };
            aliases.RegisterValueChangedCallback(evt => Mutate(profile, "修改搜索别名", () => rule.aliases = evt.newValue)); extras.Add(aliases);
            var priority = new IntegerField("优先级（大者优先）") { value = rule.priority, isDelayed = true, name = "移动规则优先级" };
            priority.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动规则优先级", () => rule.priority = evt.newValue)); extras.Add(priority);
            var ground = new PopupField<string>("着地要求", new List<string> { "不限", "必须着地", "必须腾空" }, Mathf.Clamp((int)rule.groundedRequirement, 0, 2)) { name = nameof(rule.groundedRequirement) };
            ground.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动规则着地要求", () => rule.groundedRequirement = (CombatLocomotionGroundedRequirement)ground.choices.IndexOf(evt.newValue))); extras.Add(ground);
            AddRangeFields(extras, "速度范围（米／秒）", rule.useSpeedRange, rule.minSpeed, rule.maxSpeed, value => rule.useSpeedRange = value, value => rule.minSpeed = value, value => rule.maxSpeed = value, "移动规则速度");
            if (!rule.requestAction)
            {
                var duration = new Toggle("连续移动输入时长") { value = rule.useMovingInputDuration, name = "移动规则输入时长开关", tooltip = CombatLocomotionInspectorGUI.Tooltip("连续移动输入时长") };
                duration.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动输入时长条件", () => rule.useMovingInputDuration = evt.newValue)); extras.Add(duration);
                if (rule.useMovingInputDuration)
                    ControlFloat(extras, "至少持续（秒）", rule.minimumMovingInputSeconds, value => rule.minimumMovingInputSeconds = value);
                AddRangeFields(extras, "转向角范围（度）", rule.useTurnAngleRange, rule.minTurnAngle, rule.maxTurnAngle, value => rule.useTurnAngleRange = value, value => rule.minTurnAngle = value, value => rule.maxTurnAngle = value, "移动规则角度");
            }
            if (rule.useSpeedRange)
                extras.Add(new Button(OpenMovementSettings) { text = "编辑移动速度", name = "移动规则编辑速度" });
            extras.Add(new IMGUIContainer(() => DrawTransitionProperties(rule.id, false)) { name = "移动规则通用条件" });
            if (!rule.requestAction) AddMovementDestinationSettings(rule, sameState);
            var actions = new VisualElement(); actions.style.flexDirection = FlexDirection.Row;
            actions.Add(new Button(() => DuplicateTransition(rule.id)) { text = "复制规则", name = "复制移动规则" });
            actions.Add(new Button(() => DeleteTransition(rule.id)) { text = "删除规则", name = "删除移动规则" }); inspector.Add(actions);
        }

        void AddMovementDestinationSettings(CombatLocomotionTransitionRule rule, bool sameState)
        {
            var availability = RememberedFoldout("来源离开时机", "移动规则来源离开", true); inspector.Add(availability);
            AddDepartureFields(availability, rule);
            var timing = RememberedFoldout(rule.HasSourceWindow ? "时间窗口与等待（已限制来源窗口）" : "时间窗口与等待（可选）", "移动规则等待设置", false);
            timing.tooltip = rule.HasSourceWindow ? "只允许在来源素材进度 " + rule.windowStart.ToString("0.##") + "～" + rule.windowEnd.ToString("0.##") + " 离开。" : CombatLocomotionInspectorGUI.Tooltip("暂不可衔接时");
            availability.Add(timing);
            if (rule.trigger == CombatLocomotionTrigger.StateEnding) AddEndingWindowFields(timing, rule);
            else AddRangeFields(timing, "来源时间窗口（归一化）", rule.useSourceWindow, rule.windowStart, rule.windowEnd, value => rule.useSourceWindow = value, value => rule.windowStart = value, value => rule.windowEnd = value, "移动规则时间窗口");
            
            var unavailable = new PopupField<string>("暂不可衔接时", new List<string> { "拒绝请求", "等待可衔接" }, Mathf.Clamp((int)rule.unavailableMode, 0, 1)) { name = nameof(rule.unavailableMode) };
            unavailable.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动规则等待方式", () => rule.unavailableMode = (CombatLocomotionUnavailableMode)unavailable.choices.IndexOf(evt.newValue))); timing.Add(unavailable);
            var waiting = new FloatField("最长等待（秒）") { value = rule.maxWaitSeconds, isDelayed = true, name = "移动规则最长等待", tooltip = CombatLocomotionInspectorGUI.Tooltip("最长等待（秒）") };
            waiting.SetEnabled(rule.unavailableMode == CombatLocomotionUnavailableMode.Wait || rule.departureMode == CombatLocomotionDepartureMode.NextFootstep);
            waiting.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动规则最长等待", () => rule.maxWaitSeconds = evt.newValue)); timing.Add(waiting);
            var blend = RememberedFoldout(sameState ? "目标起播位置" : "目标起点与混合", "移动规则衔接设置", true); inspector.Add(blend);
            var reuse = RememberedFoldout("复用公共策略（可选）", "移动规则公共策略设置", false); blend.Add(reuse);
            var strategy = new ObjectField("公共策略") { value = rule.strategy, objectType = typeof(CombatLocomotionTransitionStrategy), allowSceneObjects = false, name = "移动规则公共策略" };
            strategy.RegisterValueChangedCallback(evt => Mutate(profile, "引用移动公共策略", () => rule.strategy = evt.newValue as CombatLocomotionTransitionStrategy)); reuse.Add(strategy);
            reuse.Add(new Button(() => CreateStrategy(rule)) { text = "将当前设置保存为公共策略", name = "新建移动公共策略" });
            if (rule.strategy)
            {
                AddRuleToggle("覆盖公共策略", rule.overrideStrategy, value => { if (value && !rule.overrideStrategy) rule.settings = rule.EffectiveSettings?.Copy() ?? new CombatLocomotionTransitionSettings(); rule.overrideStrategy = value; }, "移动规则覆盖策略", blend);
                reuse.Add(new Button(() => Selection.activeObject = rule.strategy) { text = "定位并编辑公共策略" });
            }
            bool readOnly = rule.strategy && !rule.overrideStrategy;
            AddSettingsFields(rule, readOnly, sameState, blend);
            if (readOnly) blend.tooltip = "这些设置由公共策略提供；需要单独调整时启用覆盖公共策略。";
        }

        void AddStatePopup(string label, string id, Action<string> assign, string elementName)
        {
            var states = profile.states?.Where(value => value != null).ToList() ?? new List<CombatLocomotionStateBinding>();
            var ids = new List<string> { "" }; var labels = new List<string> { "未指定" };
            foreach (var state in states) { ids.Add(state.id); labels.Add(Choice(state)); }
            if (!ids.Contains(id ?? "")) { ids.Add(id); labels.Add("缺失状态：" + id); }
            var field = new PopupField<string>(label, labels, Mathf.Max(0, ids.IndexOf(id ?? ""))) { name = elementName };
            field.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => assign(ids[labels.IndexOf(evt.newValue)]))); inspector.Add(field);
        }

        void AddRuleToggle(string label, bool value, Action<bool> assign, string elementName, VisualElement parent = null)
        {
            var field = new Toggle(label) { value = value, name = elementName, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) };
            field.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => assign(evt.newValue))); (parent ?? inspector).Add(field);
        }

        void AddRangeFields(VisualElement parent, string label, bool enabled, float min, float max, Action<bool> toggle, Action<float> setMin, Action<float> setMax, string elementName)
        {
            var use = new Toggle(label) { value = enabled, name = elementName + "开关", tooltip = CombatLocomotionInspectorGUI.Tooltip(label) }; parent.Add(use);
            use.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => toggle(evt.newValue)));
            if (!enabled) return;
            var row = new VisualElement(); row.SetEnabled(enabled); parent.Add(row);
            var from = new FloatField("最小值／开始") { value = min, isDelayed = true, name = elementName + "开始" }; row.Add(from);
            var to = new FloatField("最大值／结束") { value = max, isDelayed = true, name = elementName + "结束" }; row.Add(to);
            from.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => setMin(evt.newValue)));
            to.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => setMax(evt.newValue)));
        }

        void DrawTransitionProperties(string ruleId, bool action)
        {
            if (!profile) return;
            var serialized = new SerializedObject(profile); serialized.Update();
            var rules = serialized.FindProperty("transitions");
            for (int i = 0; i < rules.arraySize; i++)
            {
                var property = rules.GetArrayElementAtIndex(i); if (property.FindPropertyRelative("id").stringValue != ruleId) continue;
                EditorGUI.BeginChangeCheck();
                if (action) CombatLocomotionInspectorGUI.DrawActionDestination(property, profile);
                else ChineseInspector.DrawConditions(property.FindPropertyRelative("conditions"), profile.actionSet);
                bool changed = EditorGUI.EndChangeCheck();
                if (serialized.ApplyModifiedProperties() || changed)
                    ViewRoot.schedule.Execute(() => { if (this) RefreshAll(); });
                return;
            }
        }

        void AddSettingsFields(CombatLocomotionTransitionRule rule, bool readOnly, bool sameState, VisualElement parent)
        {
            var settings = rule.EffectiveSettings ?? new CombatLocomotionTransitionSettings();
            var group = new VisualElement { name = "移动规则策略参数" }; parent.Add(group); group.SetEnabled(!readOnly);
            var modes = CombatLocomotionInspectorGUI.Modes.ToList();
            var mode = new PopupField<string>("起播方式", modes, Mathf.Clamp((int)settings.mode, 0, modes.Count - 1)) { name = "移动规则起播方式", tooltip = CombatLocomotionInspectorGUI.Tooltip("起播方式") }; group.Add(mode);
            if (sameState) mode.tooltip = "接回同一移动状态时，左右脚阶段同步默认沿用当前相位，也可指定目标脚步区间；指定目标起点按填写的素材时间重定位。";
            mode.RegisterValueChangedCallback(evt => ChangeRuleSettings(rule, "修改衔接起播方式", value => value.mode = (CombatLocomotionTransitionMode)modes.IndexOf(evt.newValue)));
            if (!sameState) AddSettingFloat(group, rule, "姿态混合（秒）", settings.blendSeconds, value => value.blendSeconds, (value, number) => value.blendSeconds = number, "移动规则混合时长");
            if (settings.mode == CombatLocomotionTransitionMode.FixedStart)
            {
                AddSettingFloat(group, rule, "目标素材起点（秒）", settings.targetStartTime, value => value.targetStartTime, (value, number) => value.targetStartTime = number, "移动规则目标起点");
                return;
            }
            if (!sameState)
            {
                var rate = new Toggle("混合期速度协调") { value = settings.synchronizeRate, name = "移动规则速度协调", tooltip = CombatLocomotionInspectorGUI.Tooltip("混合期速度协调") }; group.Add(rate);
                rate.RegisterValueChangedCallback(evt => ChangeRuleSettings(rule, "修改衔接速度协调", value => value.synchronizeRate = evt.newValue));
            }
            var useAnchor = new Toggle("指定目标脚步区间") { value = settings.useTargetAnchor, name = "移动规则使用锚点", tooltip = CombatLocomotionInspectorGUI.Tooltip("指定目标脚步区间") }; group.Add(useAnchor);
            useAnchor.RegisterValueChangedCallback(evt => ChangeRuleSettings(rule, "修改目标脚步区间", value => value.useTargetAnchor = evt.newValue));
            if (!settings.useTargetAnchor) return;
            var anchorGroup = new VisualElement(); group.Add(anchorGroup);
            var feet = new List<string> { "左脚", "右脚" }; var foot = new PopupField<string>("匹配脚", feet, settings.anchorFoot == CombatFoot.Left ? 0 : 1) { name = "移动规则锚脚" }; anchorGroup.Add(foot);
            foot.RegisterValueChangedCallback(evt => ChangeRuleSettings(rule, "修改目标匹配脚", value => value.anchorFoot = evt.newValue == "左脚" ? CombatFoot.Left : CombatFoot.Right));
            AddSettingFloat(anchorGroup, rule, "区间内素材时间（秒）", settings.targetAnchorTime, value => value.targetAnchorTime, (value, number) => value.targetAnchorTime = number, "移动规则锚点时间");
        }

        void AddSettingFloat(VisualElement parent, CombatLocomotionTransitionRule rule, string label, float number,
            Func<CombatLocomotionTransitionSettings, float> read, Action<CombatLocomotionTransitionSettings, float> assign, string elementName)
        {
            var field = new FloatField(label) { value = number, isDelayed = true, name = elementName, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) }; parent.Add(field);
            field.RegisterValueChangedCallback(evt => ChangeRuleSettings(rule, "修改" + label, value => assign(value, evt.newValue)));
        }

        void ChangeRuleSettings(CombatLocomotionTransitionRule rule, string title, Action<CombatLocomotionTransitionSettings> change)
        {
            if (rule.strategy && !rule.overrideStrategy) return;
            Mutate(profile, title, () => { rule.settings ??= new CombatLocomotionTransitionSettings(); change(rule.settings); });
        }

        void CreateStrategy(CombatLocomotionTransitionRule rule)
        {
            string path = EditorUtility.SaveFilePanelInProject("创建移动衔接公共策略", "移动衔接策略", "asset", "多个规则可复用同一份混合与脚步同步设置。");
            if (string.IsNullOrEmpty(path)) return;
            var strategy = CreateInstance<CombatLocomotionTransitionStrategy>(); strategy.displayName = rule.displayName + "策略";
            strategy.settings = rule.EffectiveSettings?.Copy() ?? new CombatLocomotionTransitionSettings();
            AssetDatabase.CreateAsset(strategy, path); Undo.RegisterCreatedObjectUndo(strategy, "创建移动公共策略");
            Mutate(profile, "引用新移动公共策略", () => { rule.strategy = strategy; rule.overrideStrategy = false; });
        }

        void BuildSimulator()
        {
            var fields = new ScrollView { name = "移动规则检查配置" }; fields.style.maxHeight = workspaceRoot != null ? 75 : 280; simulator.Add(fields);
            AddSimulationFloat(fields, "当前控制速度（米／秒）", simulatedSpeed, value => simulatedSpeed = value, "模拟移动速度");
            AddSimulationFloat(fields, "连续移动输入（秒）", simulatedMovingSeconds, value => simulatedMovingSeconds = value, "模拟移动输入时长");
            AddSimulationFloat(fields, "来源状态持续（秒）", simulatedStateSeconds, value => simulatedStateSeconds = value, "模拟来源状态时长");
            AddSimulationFloat(fields, "期望转向（度）", simulatedAngle, value => simulatedAngle = value, "模拟移动转向");
            var ground = new Toggle("当前着地") { value = simulatedGrounded, name = "模拟移动着地" }; fields.Add(ground);
            ground.RegisterValueChangedCallback(evt => { simulatedGrounded = evt.newValue; InvalidateSimulation(); });
            AddSimulationFloat(fields, "已等待（秒）", simulatedWaiting, value => simulatedWaiting = value, "模拟移动等待");
            var conditions = RememberedFoldout("模拟标签与属性", "移动模拟标签属性", false); fields.Add(conditions);
            AddSimulationText(conditions, "自身标签", simulatedSelfTags, value => simulatedSelfTags = value, "模拟自身标签", "用逗号或换行分隔，例如：crouching, exhausted");
            AddSimulationText(conditions, "目标标签", simulatedTargetTags, value => simulatedTargetTags = value, "模拟目标标签", "用逗号或换行分隔");
            AddSimulationText(conditions, "自身属性", simulatedSelfAttributes, value => simulatedSelfAttributes = value, "模拟自身属性", "每项写成标识＝数值，用逗号或换行分隔，例如：stamina=50");
            AddSimulationText(conditions, "目标属性", simulatedTargetAttributes, value => simulatedTargetAttributes = value, "模拟目标属性", "每项写成标识＝数值，用逗号或换行分隔");
            AddSimulationFloat(conditions, "自身资源", simulatedResource, value => simulatedResource = value, "模拟自身资源");
            AddSimulationText(conditions, "自定义判断结果", simulatedRegistered, value => simulatedRegistered = value, "模拟自定义条件", "每项写成标识=true 或 标识=false；未填写的判断仍视为未注册");
            conditions.tooltip = "这些数据仅用于检查。命中确认按未命中处理；自定义判断使用此处的模拟结果。实际游戏应提供真实条件来源。";
            fields.Add(new Button(() => EvaluateSimulatedRule())
            {
                text = "检查规则与条件", name = "检查模拟移动规则",
                tooltip = "检查选中规则的来源窗口和附加条件。请在 Play 模拟中验证真实输入、动作结束与跨帧脚步事件。"
            });
            simulationResult = new Label("以当前来源状态和预览请求时间进行检查。") { name = "移动规则检查结果" }; simulationResult.style.display = DisplayStyle.None; fields.Add(simulationResult);
        }

        void AddSimulationFloat(VisualElement parent, string label, float value, Action<float> assign, string elementName)
        {
            var field = new FloatField(label) { value = value, isDelayed = true, name = elementName, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) }; parent.Add(field);
            field.RegisterValueChangedCallback(evt => { assign(evt.newValue); InvalidateSimulation(); });
        }

        void AddSimulationText(VisualElement parent, string label, string value, Action<string> assign, string elementName, string hint)
        {
            var field = new TextField(label) { value = value, isDelayed = true, multiline = true, name = elementName, tooltip = hint }; parent.Add(field);
            field.RegisterValueChangedCallback(evt => { assign(evt.newValue); InvalidateSimulation(); });
        }

        void InvalidateSimulation()
        {
            if (simulationResult != null) simulationResult.text = "以当前来源状态和预览请求时间进行检查；参数修改后请重新检查。";
            diagnostics?.ClearGroup("locomotion.simulation");
        }

        public bool EvaluateSimulatedRule()
        {
            var rule = SelectedTransition;
            if (rule == null) return SimulationError("请先选择移动衔接规则。");
            if (!profile || FootstepMode || Source == null || !Source.footstepProfile || Source.footstepProfile.Duration <= 0)
                return SimulationError("请先选择有脚步素材的来源状态。");
            var self = new CombatConditionValues(); var target = new CombatConditionValues();
            if (!TryFillValues(self, simulatedSelfTags, simulatedSelfAttributes, out var parseReason) || !TryFillValues(target, simulatedTargetTags, simulatedTargetAttributes, out parseReason))
                return SimulationError(parseReason);
            if (!CombatValidation.Finite(simulatedResource)) return SimulationError("自身资源必须为有限数值。");
            var registered = new Dictionary<string, Func<CombatConditionContext, CombatConditionResult>>(StringComparer.Ordinal);
            foreach (string entry in Entries(simulatedRegistered))
            {
                var pair = entry.Split(new[] { '=', '＝' }, 2);
                if (pair.Length != 2 || string.IsNullOrWhiteSpace(pair[0]) || !bool.TryParse(pair[1].Trim(), out bool allowed))
                    return SimulationError("自定义判断格式应为 标识=true 或 标识=false：" + entry);
                bool result = allowed; registered[pair[0].Trim()] = _ => new CombatConditionResult(result, "模拟自定义判断未满足：" + pair[0].Trim());
            }
            var request = new CombatLocomotionRequest { ruleId = rule.id,
                speed = simulatedSpeed, movingInputSeconds = simulatedMovingSeconds, sourceStateSeconds = simulatedStateSeconds, turnAngle = simulatedAngle, grounded = simulatedGrounded, elapsedSeconds = simulatedWaiting,
                conditionContext = new CombatConditionContext(self, target, simulatedResource), registeredConditions = registered };
            bool selected = CombatLocomotionRules.TrySelect(profile, sourceId, sourceCut / Source.footstepProfile.Duration, request, out var decision);
            string ruleText = decision.Rule == null ? "" : "\n规则：" + decision.Rule.displayName + "，优先级 " + decision.Rule.priority + "，目标 " + StateName(decision.Rule.targetId);
            simulationResult.text = "检查结果：" + DecisionStatusName(decision.Status) + ruleText + "\n" + decision.Reason;
            if (decision.Status == CombatLocomotionDecisionStatus.Waiting) simulationResult.text += "\n剩余等待预算：" + decision.WaitSecondsRemaining.ToString("F3") + " 秒；调整预览请求时间和已等待时间后重新检查。";
            var severity = decision.Status == CombatLocomotionDecisionStatus.Ready || decision.Status == CombatLocomotionDecisionStatus.Started
                ? CombatDiagnosticSeverity.Information : CombatDiagnosticSeverity.Warning;
            var diagnosticProfile = profile;
            string diagnosticRuleId = rule.id;
            float diagnosticCut = sourceCut;
            diagnostics?.SetGroup("locomotion.simulation", new[] {
                new CombatDiagnosticEntry("current-rule", severity, "移动规则检查", simulationResult.text, profile,
                    () => LocateTransitionConfiguration(diagnosticProfile, diagnosticRuleId, diagnosticCut))
            });
            return selected;
        }

        bool SimulationError(string reason)
        {
            string message = "无法检查：" + reason;
            if (simulationResult != null) simulationResult.text = message;
            diagnostics?.SetGroup("locomotion.simulation", new[] { CombatDiagnosticEntry.Error("invalid-rule", "移动规则检查", message, profile) });
            return false;
        }

        public static string DecisionStatusName(CombatLocomotionDecisionStatus status)
        {
            switch (status)
            {
                case CombatLocomotionDecisionStatus.Ready: return "可开始衔接";
                case CombatLocomotionDecisionStatus.Waiting: return "等待可衔接";
                case CombatLocomotionDecisionStatus.Started: return "已开始衔接";
                case CombatLocomotionDecisionStatus.Expired: return "等待已超时";
                default: return "请求被拒绝";
            }
        }

        static IEnumerable<string> Entries(string text) => (text ?? "").Split(new[] { ',', '，', ';', '；', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).Where(value => value.Length > 0);
        static bool TryFillValues(CombatConditionValues values, string tags, string attributes, out string reason)
        {
            reason = "";
            foreach (string tag in Entries(tags)) values.SetTag(tag);
            foreach (string entry in Entries(attributes))
            {
                var pair = entry.Split(new[] { '=', '＝' }, 2);
                if (pair.Length != 2 || string.IsNullOrWhiteSpace(pair[0]) || !float.TryParse(pair[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !CombatValidation.Finite(value))
                { reason = "属性格式应为 标识=有限数值：" + entry; return false; }
                values.SetAttribute(pair[0].Trim(), value);
            }
            return true;
        }
    }
}
