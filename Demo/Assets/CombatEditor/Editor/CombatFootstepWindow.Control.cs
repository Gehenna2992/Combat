using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatFootstepWindow
    {
        internal static readonly string[] TriggerNames = { "自定义移动意图（兼容）", "有移动输入", "移动输入停止", "短时间大角度转向", "来源动画播放结束／指定尾段", "战斗动作结束", "来源状态持续指定时长", "战斗动作被普通移动打断" };
        internal static readonly string[] InputNames = { "不限", "仍有移动输入", "没有移动输入" };
        internal static readonly string[] RoleNames = { "未指定", "待机", "起步", "循环移动", "转身", "停步" };
        internal static readonly string[] SpeedSourceNames = { "旧步态速度（兼容）", "当前状态目标速度", "统一目标速度" };
        internal static readonly string[] MotionSourceNames = { "手动速度", "动画根运动（烘焙）" };
        [SerializeField] string setupIdle, setupWalkStart, setupWalkLoop, setupRunLoop, setupTurn, setupStop, setupSprint;
        [SerializeField] bool setupIncludeRun;
        [SerializeField] string completedActionSearch = "";
        [Serializable] sealed class InspectorFoldoutState
        {
            public string key;
            public bool expanded;
        }
        [SerializeField] List<InspectorFoldoutState> inspectorFoldoutStates = new List<InspectorFoldoutState>();
        // Configuration Undo includes this window; live UI preferences must remain independent of those snapshots.
        readonly Dictionary<string, bool> liveInspectorFoldouts = new Dictionary<string, bool>();

        void SeedInspectorFoldouts()
        {
            if (inspectorFoldoutStates == null) return;
            foreach (var state in inspectorFoldoutStates)
                if (state != null && !string.IsNullOrEmpty(state.key) && !liveInspectorFoldouts.ContainsKey(state.key))
                    liveInspectorFoldouts[state.key] = state.expanded;
        }

        Foldout RememberedFoldout(string text, string key, bool defaultExpanded)
        {
            var fold = new Foldout { text = text, name = key };
            bool hasLive = liveInspectorFoldouts.TryGetValue(key, out bool current);
            bool expanded = hasLive ? current :
                inspectorFoldoutStates?.Find(state => state.key == key)?.expanded ?? defaultExpanded;
            fold.SetValueWithoutNotify(expanded);
            liveInspectorFoldouts[key] = expanded;
            if (!hasLive) SaveInspectorFoldoutState(key, expanded);
            fold.RegisterValueChangedCallback(evt =>
            {
                // Child Toggle and nested Foldout changes also bubble through this element.
                if (evt.target != fold) return;
                liveInspectorFoldouts[key] = evt.newValue;
                SaveInspectorFoldoutState(key, evt.newValue);
            });
            return fold;
        }

        void SaveInspectorFoldoutState(string key, bool expanded)
        {
            inspectorFoldoutStates ??= new List<InspectorFoldoutState>();
            var state = inspectorFoldoutStates.Find(value => value.key == key);
            if (state == null) { state = new InspectorFoldoutState { key = key }; inspectorFoldoutStates.Add(state); }
            state.expanded = expanded;
        }

        List<InspectorFoldoutState> CaptureInspectorFoldouts()
        {
            foreach (var pair in liveInspectorFoldouts) SaveInspectorFoldoutState(pair.Key, pair.Value);
            return inspectorFoldoutStates?.Select(state => new InspectorFoldoutState { key = state.key, expanded = state.expanded }).ToList();
        }

        void RestoreInspectorFoldouts(List<InspectorFoldoutState> states)
        {
            inspectorFoldoutStates = states ?? new List<InspectorFoldoutState>();
            liveInspectorFoldouts.Clear();
            foreach (var state in inspectorFoldoutStates) liveInspectorFoldouts[state.key] = state.expanded;
            ViewRoot.Query<Foldout>().ForEach(fold =>
            {
                if (!string.IsNullOrEmpty(fold.name) && liveInspectorFoldouts.TryGetValue(fold.name, out bool expanded)) fold.SetValueWithoutNotify(expanded);
            });
        }

        internal static string TriggerName(CombatLocomotionTrigger trigger) => TriggerNames[Mathf.Clamp((int)trigger, 0, TriggerNames.Length - 1)];

        static void AdaptInspectorFields(ScrollView view)
        {
            bool narrow = !(view.contentViewport.resolvedStyle.width >= 360);
            view.Query<VisualElement>(className: BaseField<string>.ussClassName).ForEach(field =>
            {
                // Keep checkboxes compact; text, numeric and reference fields need room for their values.
                var label = field.Q<Label>(className: BaseField<string>.labelUssClassName);
                if (label == null) return;
                if (string.IsNullOrEmpty(field.tooltip)) field.tooltip = CombatLocomotionInspectorGUI.Tooltip(label.text);
                label.tooltip = string.IsNullOrEmpty(field.tooltip) ? label.text : field.tooltip;
                if (field is Toggle) return;
                field.style.flexDirection = narrow ? FlexDirection.Column : FlexDirection.Row;
                field.style.marginBottom = narrow ? 6 : new StyleLength(StyleKeyword.Null);
                label.style.width = label.style.minWidth = narrow ? new StyleLength(StyleKeyword.Auto) : new StyleLength(StyleKeyword.Null);
                label.style.whiteSpace = WhiteSpace.Normal;
                label.style.marginRight = narrow ? 0 : new StyleLength(StyleKeyword.Null);
                label.style.marginBottom = narrow ? 2 : new StyleLength(StyleKeyword.Null);
                if (field is PopupField<string> popup && string.IsNullOrEmpty(popup.tooltip)) popup.tooltip = popup.value;
            });
        }

        void AddChoice(VisualElement parent, string label, string[] labels, int value, Action<int> assign, string elementName)
        {
            var field = new PopupField<string>(label, labels.ToList(), Mathf.Clamp(value, 0, labels.Length - 1)) { name = elementName, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) };
            field.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => assign(field.choices.IndexOf(evt.newValue)))); parent.Add(field);
        }

        void AddAutomaticTriggerFields(CombatLocomotionTransitionRule rule, VisualElement parent)
        {
            AddChoice(parent, "触发方式", TriggerNames, (int)rule.trigger, value =>
            {
                if (rule.trigger == CombatLocomotionTrigger.StateEnding && (CombatLocomotionTrigger)value != CombatLocomotionTrigger.StateEnding &&
                    rule.useSourceWindow && rule.windowStart == 1 && rule.windowEnd == 1) rule.useSourceWindow = false;
                rule.trigger = (CombatLocomotionTrigger)value;
                if (rule.trigger == CombatLocomotionTrigger.MovementInput || rule.trigger == CombatLocomotionTrigger.StateDuration) rule.inputRequirement = CombatLocomotionInputRequirement.Moving;
                if (rule.trigger == CombatLocomotionTrigger.MovementStopped) rule.inputRequirement = CombatLocomotionInputRequirement.Stationary;
                if (rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted) rule.inputRequirement = CombatLocomotionInputRequirement.Moving;
                if (rule.trigger == CombatLocomotionTrigger.StateEnding && !rule.useSourceWindow)
                { rule.useSourceWindow = true; rule.windowStart = rule.windowEnd = 1; rule.unavailableMode = CombatLocomotionUnavailableMode.Wait; }
                if (rule.trigger == CombatLocomotionTrigger.StateEnding) sourceCut = DefaultRulePreviewCut(rule);
            }, "移动规则触发方式");
            if (rule.trigger == CombatLocomotionTrigger.Intent)
            {
                var intent = new TextField("移动意图标识") { value = rule.intentId, isDelayed = true, tooltip = CombatLocomotionInspectorGUI.Tooltip("移动意图标识") };
                intent.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动意图标识", () => rule.intentId = evt.newValue)); parent.Add(intent);
            }
            else
            {
                if (rule.trigger == CombatLocomotionTrigger.StateEnding) AddEndingProgressField(parent, rule);
                if (rule.trigger != CombatLocomotionTrigger.MovementInput && rule.trigger != CombatLocomotionTrigger.MovementStopped &&
                    rule.trigger != CombatLocomotionTrigger.ActionMovementInterrupted)
                    AddChoice(parent, "移动输入要求", InputNames, (int)rule.inputRequirement, value => rule.inputRequirement = (CombatLocomotionInputRequirement)value, "移动规则输入要求");
                if (rule.trigger == CombatLocomotionTrigger.StateDuration)
                    ControlFloat(parent, "来源状态持续（秒）", rule.minimumSourceStateSeconds, value => rule.minimumSourceStateSeconds = value);
                if (CombatLocomotionRules.IsActionTrigger(rule.trigger))
                    AddCompletedActionFields(rule, parent);
            }
        }

        float EndingProgress(CombatLocomotionTransitionRule rule) => rule.useSourceWindow ? rule.windowStart :
            CombatLocomotionInspectorGUI.EstimateEndingProgress(profile.Find(rule.sourceId), rule.EffectiveSettings);

        void AddEndingProgressField(VisualElement parent, CombatLocomotionTransitionRule rule)
        {
            var field = new FloatField(CombatLocomotionInspectorGUI.EndingProgressLabel)
            {
                name = "移动规则来源播放进度", value = EndingProgress(rule) * 100, isDelayed = true,
                tooltip = CombatLocomotionInspectorGUI.EndingProgressTooltip(rule.useSourceWindow)
            };
            field.RegisterValueChangedCallback(evt =>
            {
                if (!CombatValidation.Finite(evt.newValue)) { field.SetValueWithoutNotify(evt.previousValue); return; }
                Mutate(profile, "修改来源播放进度", () => SetEndingProgress(rule, Mathf.Clamp01(evt.newValue / 100)));
            });
            parent.Add(field);
        }

        void SetEndingProgress(CombatLocomotionTransitionRule rule, float progress)
        {
            rule.useSourceWindow = true;
            rule.windowStart = progress;
            rule.windowEnd = CombatLocomotionInspectorGUI.EndingWindowEnd(progress, rule.windowEnd);
            PauseWorkspacePlayback();
            sourceCut = DefaultRulePreviewCut(rule);
        }

        void AddEndingWindowFields(VisualElement parent, CombatLocomotionTransitionRule rule)
        {
            AddRuleToggle(CombatLocomotionInspectorGUI.LegacyEndingLabel, !rule.useSourceWindow, legacy =>
            {
                if (!legacy) SetEndingProgress(rule, EndingProgress(rule));
                else
                {
                    rule.useSourceWindow = false;
                    PauseWorkspacePlayback();
                    sourceCut = DefaultRulePreviewCut(rule);
                }
            }, "移动规则沿用旧版尾段", parent);
            if (!rule.useSourceWindow) return;

            var end = new FloatField(CombatLocomotionInspectorGUI.EndingWindowEndLabel)
            {
                name = "移动规则时间窗口结束", value = rule.windowEnd * 100, isDelayed = true,
                tooltip = CombatLocomotionInspectorGUI.Tooltip(CombatLocomotionInspectorGUI.EndingWindowEndLabel)
            };
            end.RegisterValueChangedCallback(evt =>
            {
                if (!CombatValidation.Finite(evt.newValue)) { end.SetValueWithoutNotify(evt.previousValue); return; }
                Mutate(profile, "修改最晚离开进度", () => rule.windowEnd = CombatLocomotionInspectorGUI.EndingWindowEnd(rule.windowStart, evt.newValue / 100));
            });
            parent.Add(end);
        }

        void AddCompletedActionFields(CombatLocomotionTransitionRule rule, VisualElement parent)
        {
            bool interrupted = rule.trigger == CombatLocomotionTrigger.ActionMovementInterrupted;
            var list = RememberedFoldout(interrupted ? "哪些战斗动作被移动打断时触发" : "哪些战斗动作结束后触发", "移动规则结束动作", true); parent.Add(list);
            var actions = profile.actionSet?.actions?.Where(value => value != null).ToList() ?? new List<CombatAction>();
            VisualElement actionList = list;
            ToolbarSearchField search = null;
            Label empty = null;
            if (actions.Count == 0)
                list.Add(Note(profile.actionSet ? "关联动作集还没有可选的战斗动作。" : "请先在“绑定资产设置”指定关联战斗动作集，然后选择冲刺等动作。"));
            else if (actions.Count > 8)
            {
                search = new ToolbarSearchField { name = "移动结束动作搜索", value = completedActionSearch, tooltip = "按名称、搜索别名或标识查找，支持中文、英文和多个关键词。" };
                list.Add(search);
                var scroll = new ScrollView { name = "移动结束动作滚动列表", horizontalScrollerVisibility = ScrollerVisibility.Hidden };
                scroll.style.maxHeight = 180; list.Add(scroll); actionList = scroll;
                empty = Note("没有匹配的战斗动作，请调整搜索词。"); empty.name = "移动结束动作搜索空结果"; scroll.Add(empty);
            }
            var toggles = new List<KeyValuePair<CombatAction, Toggle>>();
            foreach (var action in actions)
            {
                var toggle = new Toggle(action.displayName) { value = rule.completedActionIds?.Contains(action.id) == true, name = "移动结束动作-" + action.id,
                    tooltip = action.aliases + "\n" + action.id };
                toggle.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动规则结束动作", () =>
                { rule.completedActionIds ??= new List<string>(); if (evt.newValue) { if (!rule.completedActionIds.Contains(action.id)) rule.completedActionIds.Add(action.id); } else rule.completedActionIds.Remove(action.id); }));
                actionList.Add(toggle); toggles.Add(new KeyValuePair<CombatAction, Toggle>(action, toggle));
            }
            if (search != null)
            {
                Action filter = () =>
                {
                    int visible = 0;
                    foreach (var pair in toggles)
                    {
                        bool matches = ChineseInspector.MatchesReferenceSearch(pair.Key.displayName + " " + pair.Key.aliases + " " + pair.Key.id, completedActionSearch);
                        pair.Value.style.display = matches ? DisplayStyle.Flex : DisplayStyle.None;
                        if (matches) visible++;
                    }
                    empty.style.display = visible == 0 ? DisplayStyle.Flex : DisplayStyle.None;
                };
                search.RegisterValueChangedCallback(evt => { completedActionSearch = evt.newValue; filter(); }); filter();
            }
            foreach (string id in rule.completedActionIds ?? new List<string>())
                if (!actions.Any(action => action.id == id))
                { var missing = id; list.Add(new Button(() => Mutate(profile, "移除失效结束动作", () => rule.completedActionIds.Remove(missing))) { text = "移除缺失动作：" + id, name = "移除移动结束缺失动作-" + id }); }
            list.tooltip = interrupted
                ? "当动作打断窗口的“衔接到”选择“沿用移动规则”时，用基础移动状态和本规则条件选择目标。如需从前冲的指定时段直接切入目标，请在动作时间轴的打断窗口配置。"
                : "例如选择冲刺，并要求仍有移动输入，目标选跑步循环。速度使用目标状态的设置；这与停步动画自身播放结束是两种触发。";
        }

        void AddDepartureFields(VisualElement parent, CombatLocomotionTransitionRule rule)
        {
            AddChoice(parent, "离开来源的时机", new[] { "立即（条件满足时）", "等待下一脚步标记" }, (int)rule.departureMode,
                value => { rule.departureMode = (CombatLocomotionDepartureMode)value; if (rule.departureMode == CombatLocomotionDepartureMode.NextFootstep) rule.unavailableMode = CombatLocomotionUnavailableMode.Wait; }, "移动规则离开时机");
            if (rule.departureMode == CombatLocomotionDepartureMode.NextFootstep)
            {
                AddChoice(parent, "等待来源事件", new[] { "左脚落地", "左脚离地", "右脚落地", "右脚离地" }, (int)rule.departureEvent, value => rule.departureEvent = (CombatFootstepEvent)value, "移动规则离开事件");
            }
        }

        void AddStateRoleFields(CombatLocomotionStateBinding binding)
        {
            AddChoice(inspector, "状态用途", RoleNames, (int)binding.role, value => binding.role = (CombatLocomotionStateRole)value, "移动状态用途");
            AddChoice(inspector, "位移来源", MotionSourceNames, (int)binding.motionSource,
                value => binding.motionSource = (CombatLocomotionMotionSource)value, "移动状态位移来源");
            if (binding.role == CombatLocomotionStateRole.Idle || binding.role == CombatLocomotionStateRole.Stop)
                AddInheritedSpeed(0, "待机和停步的目标控制速度为零。现有控制速度按减速度降至零。");
            else if (profile.control?.speedSource == CombatLocomotionSpeedSource.StateTarget)
            {
                AddRuleToggle("单独设置目标速度", binding.overrideMovementSpeed, value => binding.overrideMovementSpeed = value, "移动状态独立速度");
                if (binding.overrideMovementSpeed) ControlFloat(inspector, "目标控制速度（米／秒）", binding.movementSpeed, value => binding.movementSpeed = value);
                else AddInheritedSpeed(profile.control.targetSpeed, "使用运行控制的默认目标速度。");
            }
            else if (profile.control?.speedSource == CombatLocomotionSpeedSource.GlobalTarget)
                AddInheritedSpeed(profile.control.targetSpeed, "使用统一目标速度，切换动画不改变速度目标。");
            var rate = RememberedFoldout("动画速度适配（可选）", "移动动画速度适配", false); inspector.Add(rate);
            var rateEnabled = new Toggle("按移动速度适配动画倍率") { value = binding.adaptAnimationRate, name = "移动动画适配启用" };
            rateEnabled.RegisterValueChangedCallback(evt => Mutate(profile, "修改动画速度适配", () => binding.adaptAnimationRate = evt.newValue)); rate.Add(rateEnabled);
            if (binding.adaptAnimationRate)
            {
                ControlFloat(rate, "原倍率对应速度（米／秒）", binding.animationReferenceSpeed, value => binding.animationReferenceSpeed = value);
                ControlFloat(rate, "最小相对倍率", binding.minimumAnimationRate, value => binding.minimumAnimationRate = value);
                ControlFloat(rate, "最大相对倍率", binding.maximumAnimationRate, value => binding.maximumAnimationRate = value);
                
            }
        }

        void AddControlFields()
        {
            var actionSet = new ObjectField("关联战斗动作集") { objectType = typeof(CombatActionSet), allowSceneObjects = false, value = profile.actionSet, name = "移动关联动作集",
                tooltip = "选择动作集后，同时把本移动绑定指定给该动作集的运行配置，无需重复关联。冲刺结束分支从这个动作集选择动作。" };
            actionSet.RegisterValueChangedCallback(evt => Mutate(profile, "修改移动关联动作集", () => CombatLocomotionInspectorGUI.LinkActionSet(profile, evt.newValue as CombatActionSet))); inspector.Add(actionSet);
            var import = new Button(() => ImportControllerStates()) { text = "从 Controller 导入状态", name = "导入移动控制器状态" }; inspector.Add(import);
            import.SetEnabled(profile.controller is AnimatorController);
            import.tooltip = "导入单 AnimationClip 状态的真实路径、层和素材。保留已有绑定与标记；新素材的脚步标记需要自行制作。由移动衔接管理的状态无需在 Controller 中再连自动过渡。";
            profile.control ??= new CombatLocomotionControlSettings(); var control = profile.control;
            var fold = RememberedFoldout("运行控制 · 移动速度与转向", "移动运行控制", true); inspector.Add(fold);
            var enabled = new Toggle("启用自动移动衔接") { value = control.enabled, name = "启用自动移动衔接" };
            enabled.RegisterValueChangedCallback(evt => Mutate(profile, "修改自动移动衔接", () => control.enabled = evt.newValue)); fold.Add(enabled);
            int speedChoiceOffset = control.speedSource == CombatLocomotionSpeedSource.LegacyGait ? 0 : 1;
            AddChoice(fold, "速度来源", SpeedSourceNames.Skip(speedChoiceOffset).ToArray(), (int)control.speedSource - speedChoiceOffset, value =>
            {
                if (!CombatLocomotionSpeed.TryUpgrade(profile, (CombatLocomotionSpeedSource)(value + speedChoiceOffset), out string reason))
                    diagnostics?.SetGroup("locomotion.speed", new[] { CombatDiagnosticEntry.Warning("migration", "移动速度升级", reason, profile) });
                else diagnostics?.ClearGroup("locomotion.speed");
            }, "移动速度来源");
            if (control.speedSource == CombatLocomotionSpeedSource.LegacyGait)
            {
                ControlFloat(fold, "走路速度（米／秒）", control.walkSpeed, value => control.walkSpeed = value);
                ControlFloat(fold, "跑步速度（米／秒）", control.runSpeed, value => control.runSpeed = value);
                
                var reset = new Toggle("回到待机后恢复走路步态") { value = control.resetModeWhenIdle, name = "待机恢复走路步态" };
                reset.RegisterValueChangedCallback(evt => Mutate(profile, "修改待机步态", () => control.resetModeWhenIdle = evt.newValue)); fold.Add(reset);
            }
            else
            {
                ControlFloat(fold, control.speedSource == CombatLocomotionSpeedSource.GlobalTarget ? "目标速度上限（米／秒）" : "默认目标速度（米／秒）", control.targetSpeed, value => control.targetSpeed = value);
                ControlFloat(fold, "加速度（米／秒²）", control.acceleration, value => control.acceleration = value);
                
                
            }
            ControlFloat(fold, "转向速度（度／秒）", control.turnSpeed, value => control.turnSpeed = value);
            ControlFloat(fold, "减速度（米／秒²）", control.deceleration, value => control.deceleration = value);
            ControlFloat(fold, "转向检测时长（秒）", control.quickTurnSeconds, value => control.quickTurnSeconds = value);
            ControlFloat(fold, "转向最小夹角（度）", control.quickTurnMinAngle, value => control.quickTurnMinAngle = value);
            
            AddQuickSetupFields();
        }

        void OpenMovementSettings()
        { selectedBindingId = selectedTransitionId = null; ClearTimelineSelections(); RefreshList(); RefreshInspector(); RefreshNetworkView(); }

        void ControlFloat(VisualElement parent, string label, float value, Action<float> assign)
        { var field = new FloatField(label) { value = value, isDelayed = true, name = label, tooltip = CombatLocomotionInspectorGUI.Tooltip(label) }; field.RegisterValueChangedCallback(evt => Mutate(profile, "修改" + label, () => assign(evt.newValue))); parent.Add(field); }
        void AddInheritedSpeed(float speed, string hint)
        { var field = new FloatField("目标控制速度（米／秒）") { value = speed, tooltip = hint }; field.SetEnabled(false); inspector.Add(field); }
        static Label Note(string text) => new Label(text) { style = { whiteSpace = WhiteSpace.Normal, fontSize = 11, marginBottom = 5 } };

        public int ImportControllerStates()
        {
            if (!profile || !(profile.controller is AnimatorController controller)) return 0;
            int imported = 0, skipped = 0;
            Mutate(profile, "导入移动控制器状态", () =>
            {
                profile.states ??= new List<CombatLocomotionStateBinding>();
                for (int layer = 0; layer < controller.layers.Length; layer++)
                    ImportStateMachine(controller.layers[layer].stateMachine, controller.layers[layer].name, layer, ref imported, ref skipped);
            });
            diagnostics?.SetGroup("locomotion.import", new[] { CombatDiagnosticEntry.Info("imported", "Controller 导入", "新增 " + imported + " 个状态；跳过 " + skipped + " 个非单片段状态。已有绑定和脚步标记已保留。", profile) });
            return imported;
        }

        void ImportStateMachine(AnimatorStateMachine machine, string path, int layer, ref int imported, ref int skipped)
        {
            foreach (var child in machine.states)
            {
                var state = child.state; string fullPath = path + "." + state.name;
                if (profile.states.Any(binding => binding != null && binding.layer == layer && binding.stateFullPath == fullPath)) continue;
                if (!(state.motion is AnimationClip clip)) { skipped++; continue; }
                var material = profile.states.Where(binding => binding != null && binding.footstepProfile).Select(binding => binding.footstepProfile).FirstOrDefault(value => value.clip == clip);
                if (!material)
                {
                    material = CreateInstance<CombatFootstepProfile>(); material.name = state.name + "脚步"; material.displayName = state.name + "脚步";
                    material.clip = clip; material.looping = clip.isLooping;
                    string assetPath = AssetDatabase.GetAssetPath(profile); if (!string.IsNullOrEmpty(assetPath)) AssetDatabase.AddObjectToAsset(material, profile);
                    Undo.RegisterCreatedObjectUndo(material, "导入脚步素材"); EditorUtility.SetDirty(material);
                }
                profile.states.Add(new CombatLocomotionStateBinding
                {
                    displayName = state.name, aliases = state.name, stateFullPath = fullPath, layer = layer,
                    footstepProfile = material, baselineSpeed = state.speed, speedParameter = state.speedParameterActive ? state.speedParameter : "",
                    motionSource = CombatLocomotionMotionSource.BakedRootMotion
                });
                imported++;
            }
            foreach (var child in machine.stateMachines) ImportStateMachine(child.stateMachine, path + "." + child.stateMachine.name, layer, ref imported, ref skipped);
        }

        void AddQuickSetupFields()
        {
            var fold = RememberedFoldout("快速建立移动流程", "快速建立移动流程", false); inspector.Add(fold);
            fold.tooltip = "选择待机、起步、走路循环和停步即可建立走路流程。按下移动键起步，起步播完进入循环；松键后等下一次右脚落地，再进入停步。只在点击生成缺失规则时写入，不覆盖已有规则或生成脚步标记。";
            SetupState(fold, "待机 Idle", setupIdle, value => setupIdle = value, "流程待机");
            SetupState(fold, "走路起步（可选）", setupWalkStart, value => setupWalkStart = value, "流程走路起步");
            SetupState(fold, "走路循环", setupWalkLoop, value => setupWalkLoop = value, "流程走路循环");
            SetupState(fold, "停步", setupStop, value => setupStop = value, "流程停步");
            var includeRun = new Toggle("加入跑步与冲刺分支") { value = setupIncludeRun, name = "流程加入跑步" }; fold.Add(includeRun);
            var runFields = new VisualElement { name = "流程跑步配置" }; runFields.style.display = setupIncludeRun ? DisplayStyle.Flex : DisplayStyle.None; fold.Add(runFields);
            includeRun.RegisterValueChangedCallback(evt => { setupIncludeRun = evt.newValue; runFields.style.display = evt.newValue ? DisplayStyle.Flex : DisplayStyle.None; });
            SetupState(runFields, "跑步循环", setupRunLoop, value => setupRunLoop = value, "流程跑步循环");
            SetupState(runFields, "跑步转身（可选）", setupTurn, value => setupTurn = value, "流程跑步转身");
            var actions = profile.actionSet?.actions?.Where(action => action != null).ToList() ?? new List<CombatAction>();
            var ids = new List<string> { "" }; var names = new List<string> { "不配置冲刺结束分支" };
            foreach (var action in actions) { ids.Add(action.id); names.Add(action.displayName); }
            var sprint = new PopupField<string>("冲刺战斗动作", names, Mathf.Max(0, ids.IndexOf(setupSprint))) { name = "流程冲刺动作" };
            sprint.RegisterValueChangedCallback(evt => setupSprint = ids[names.IndexOf(evt.newValue)]); runFields.Add(sprint);
            fold.Add(new Button(() => CreateStandardMovementRules(setupIdle, setupWalkStart, setupWalkLoop, setupIncludeRun ? setupRunLoop : null,
                setupIncludeRun ? setupTurn : null, setupStop, setupIncludeRun ? setupSprint : null)) { text = "生成缺失规则", name = "生成移动流程规则" });
        }

        void SetupState(VisualElement parent, string label, string selected, Action<string> assign, string elementName)
        {
            var ids = new List<string> { "" }; var names = new List<string> { "未选择" };
            foreach (var binding in profile.states ?? new List<CombatLocomotionStateBinding>()) if (binding != null) { ids.Add(binding.id); names.Add(binding.displayName + " · " + binding.stateFullPath); }
            var picker = new PopupField<string>(label, names, Mathf.Max(0, ids.IndexOf(selected))) { name = elementName };
            picker.RegisterValueChangedCallback(evt => assign(ids[names.IndexOf(evt.newValue)])); parent.Add(picker);
        }

        public int CreateStandardMovementRules(string idleId, string walkStartId, string walkLoopId, string runLoopId, string turnId, string stopId, string sprintActionId)
        {
            if (!profile) return 0;
            var idle = profile.Find(idleId); var walk = profile.Find(walkLoopId); var run = profile.Find(runLoopId); var stop = profile.Find(stopId);
            var start = profile.Find(walkStartId); var turn = profile.Find(turnId);
            var required = new[] { idle, walk, stop };
            var selected = required.Concat(new[] { start, run, turn }).Where(state => state != null).ToArray();
            if (required.Any(state => state == null) || required.Distinct().Count() != required.Length ||
                (!string.IsNullOrEmpty(walkStartId) && start == null) || (!string.IsNullOrEmpty(turnId) && turn == null) ||
                (!string.IsNullOrEmpty(runLoopId) && run == null) || (run == null && (turn != null || !string.IsNullOrEmpty(sprintActionId))) ||
                selected.Distinct().Count() != selected.Length || selected.Any(state => state.layer != idle.layer) ||
                (!string.IsNullOrEmpty(sprintActionId) && profile.actionSet?.actions?.Any(action => action != null && action.id == sprintActionId) != true))
            { diagnostics?.SetGroup("locomotion.setup", new[] { CombatDiagnosticEntry.Error("invalid-selection", "移动流程", "请选择同层且各不相同的待机、走路循环与停步状态。起步可选；配置跑步转身或冲刺分支时还需选择跑步循环。", profile) }); return 0; }
            var existingIdle = profile.states.FirstOrDefault(state => state != null && state != idle && state.role == CombatLocomotionStateRole.Idle);
            if (existingIdle != null)
            {
                diagnostics?.SetGroup("locomotion.setup", new[] { CombatDiagnosticEntry.Error("existing-idle", "移动流程",
                    "已将「" + existingIdle.displayName + "」指定为待机 Idle。请选择它，或先在该状态配置中修改“状态用途”，再生成新流程。现有配置未修改。", profile) });
                return 0;
            }
            int added = 0;
            Mutate(profile, "建立移动流程规则", () =>
            {
                profile.control ??= new CombatLocomotionControlSettings(); profile.control.enabled = true;
                bool legacySpeed = profile.control.speedSource == CombatLocomotionSpeedSource.LegacyGait;
                idle.role = CombatLocomotionStateRole.Idle; idle.gait = CombatLocomotionGait.Any;
                walk.role = CombatLocomotionStateRole.Loop; walk.gait = CombatLocomotionGait.Walk;
                if (run != null) { run.role = CombatLocomotionStateRole.Loop; run.gait = CombatLocomotionGait.Run; }
                stop.role = CombatLocomotionStateRole.Stop; stop.gait = CombatLocomotionGait.Any;
                if (start != null) { start.role = CombatLocomotionStateRole.Start; start.gait = CombatLocomotionGait.Walk; }
                if (turn != null) { turn.role = CombatLocomotionStateRole.Turn; turn.gait = CombatLocomotionGait.Run; }
                if (!legacySpeed)
                    foreach (var binding in selected)
                    {
                        if (!binding.overrideMovementSpeed)
                        { binding.overrideMovementSpeed = true; binding.movementSpeed = binding == run || binding == turn ? profile.control.runSpeed : profile.control.targetSpeed; }
                        binding.gait = CombatLocomotionGait.Any;
                    }
                profile.transitions ??= new List<CombatLocomotionTransitionRule>();
                Action<CombatLocomotionStateBinding, CombatLocomotionStateBinding, CombatLocomotionTrigger, CombatLocomotionGait, CombatLocomotionInputRequirement, bool, string> add = (from, to, trigger, gait, input, nextFoot, completed) =>
                {
                    if (from == null || to == null || from == to) return;
                    if (profile.transitions.Any(rule => rule != null && rule.sourceId == from.id && rule.targetId == to.id && rule.trigger == trigger &&
                        (rule.requiredGait == CombatLocomotionGait.Any || rule.requiredGait == gait) && (rule.inputRequirement == CombatLocomotionInputRequirement.Any || rule.inputRequirement == input) &&
                        (string.IsNullOrEmpty(completed) || rule.completedActionIds?.Contains(completed) == true))) return;
                    var rule = new CombatLocomotionTransitionRule { sourceId = from.id, targetId = to.id, displayName = from.displayName + " → " + to.displayName, trigger = trigger, requiredGait = legacySpeed ? gait : CombatLocomotionGait.Any, inputRequirement = input,
                        departureMode = nextFoot ? CombatLocomotionDepartureMode.NextFootstep : CombatLocomotionDepartureMode.Immediate, departureEvent = CombatFootstepEvent.RightDown,
                        unavailableMode = nextFoot ? CombatLocomotionUnavailableMode.Wait : CombatLocomotionUnavailableMode.Reject,
                        maxWaitSeconds = nextFoot ? Mathf.Max(.5f, (from.footstepProfile?.Duration ?? 0) / Mathf.Max(.01f, from.baselineSpeed)) + .1f : .35f,
                        settings = new CombatLocomotionTransitionSettings { mode = CombatLocomotionTransitionMode.FixedStart, targetStartTime = 0, blendSeconds = .12f, synchronizeRate = false } };
                    if (trigger == CombatLocomotionTrigger.StateEnding) { rule.useSourceWindow = true; rule.windowStart = rule.windowEnd = 1; rule.unavailableMode = CombatLocomotionUnavailableMode.Wait; rule.priority = -1; }
                    if (!string.IsNullOrEmpty(completed)) { rule.completedActionIds.Add(completed); if (legacySpeed) rule.modeAfter = CombatLocomotionModeChange.Run; rule.priority = 10; }
                    if (trigger == CombatLocomotionTrigger.QuickTurn) rule.priority = 5;
                    profile.transitions.Add(rule); added++;
                };
                add(idle, start ?? walk, CombatLocomotionTrigger.MovementInput, CombatLocomotionGait.Walk, CombatLocomotionInputRequirement.Moving, false, null);
                if (legacySpeed) add(idle, run, CombatLocomotionTrigger.MovementInput, CombatLocomotionGait.Run, CombatLocomotionInputRequirement.Moving, false, null);
                // If input is released after the last contact in a non-looping start clip,
                // finish it, then let the loop's stop rule wait for its next real contact.
                add(start, walk, CombatLocomotionTrigger.StateEnding, CombatLocomotionGait.Walk, CombatLocomotionInputRequirement.Any, false, null);
                add(run, turn, CombatLocomotionTrigger.QuickTurn, CombatLocomotionGait.Run, CombatLocomotionInputRequirement.Moving, false, null);
                add(turn, run, CombatLocomotionTrigger.StateEnding, CombatLocomotionGait.Run, CombatLocomotionInputRequirement.Moving, false, null);
                add(walk, stop, CombatLocomotionTrigger.MovementStopped, CombatLocomotionGait.Any, CombatLocomotionInputRequirement.Stationary, true, null);
                add(run, stop, CombatLocomotionTrigger.MovementStopped, CombatLocomotionGait.Any, CombatLocomotionInputRequirement.Stationary, true, null);
                add(start, stop, CombatLocomotionTrigger.MovementStopped, CombatLocomotionGait.Any, CombatLocomotionInputRequirement.Stationary, true, null);
                add(turn, stop, CombatLocomotionTrigger.MovementStopped, CombatLocomotionGait.Any, CombatLocomotionInputRequirement.Stationary, false, null);
                add(stop, idle, CombatLocomotionTrigger.StateEnding, CombatLocomotionGait.Any, CombatLocomotionInputRequirement.Stationary, false, null);
                add(stop, start ?? walk, CombatLocomotionTrigger.MovementInput, CombatLocomotionGait.Walk, CombatLocomotionInputRequirement.Moving, false, null);
                if (legacySpeed) add(stop, run, CombatLocomotionTrigger.MovementInput, CombatLocomotionGait.Run, CombatLocomotionInputRequirement.Moving, false, null);
                if (!string.IsNullOrEmpty(sprintActionId))
                    foreach (var from in new[] { idle, start, walk, stop, turn }) add(from, run, CombatLocomotionTrigger.ActionCompleted, CombatLocomotionGait.Any, CombatLocomotionInputRequirement.Moving, false, sprintActionId);
            });
            diagnostics?.SetGroup("locomotion.setup", new[] { CombatDiagnosticEntry.Info("created", "移动流程", "新增 " + added + " 条规则。请在起步、走路循环" + (run != null ? "和跑步循环" : "") + "素材中制作真实的右脚落地标记，保存并验证后在 Play 模拟中按 WASD 检查。已有规则未覆盖。", profile) }); return added;
        }
    }
}
