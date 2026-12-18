using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool executionNavigationActive;
        CombatSandbox executionLogWorld;
        readonly Dictionary<string, bool> executionGroupExpansion = new Dictionary<string, bool>();

        sealed class ExecutionGroup
        {
            public string Key { get; }
            public long InputSequence { get; }
            public List<CombatRuntimeDiagnostic> Records { get; } = new List<CombatRuntimeDiagnostic>();
            public ExecutionGroup(string key, long input) { Key = key; InputSequence = input; }
        }

        sealed class ExecutionLocation
        {
            public CombatActionSet Owner;
            public CombatAction Action;
            public UnityEngine.Object Asset;
            public CombatTimelineItem Item = CombatTimelineItem.Action;
            public string SelectionId;
            public string BuffBranchId;
            public string Note;
            public int HitPage = -1;
        }

        // Use structured identities. Display text and language never affect correlation.
        static List<ExecutionGroup> GroupExecutionRecords(IEnumerable<CombatRuntimeDiagnostic> records)
        {
            var groups = new Dictionary<string, ExecutionGroup>();
            foreach (var item in records.OrderBy(item => item.Sequence))
            {
                string key = item.InputSequence > 0 ? "input:" + item.InputSequence :
                    item.RequestId > 0 ? "request:" + item.RequestId :
                    item.Serial > 0 ? "instance:" + item.Serial : "record:" + item.Sequence;
                if (!groups.TryGetValue(key, out var group)) groups.Add(key, group = new ExecutionGroup(key, item.InputSequence));
                group.Records.Add(item);
            }
            return groups.Values.OrderByDescending(group => group.Records.Last().Sequence).ToList();
        }

        void DrawExecutionRecords(IEnumerable<CombatRuntimeDiagnostic> records)
        {
            if (executionLogWorld != preview?.World)
            {
                executionLogWorld = preview?.World;
                executionGroupExpansion.Clear();
            }
            var groups = GroupExecutionRecords(records);
            var liveKeys = new HashSet<string>(groups.Select(group => group.Key));
            foreach (string key in executionGroupExpansion.Keys.Where(key => !liveKeys.Contains(key)).ToArray()) executionGroupExpansion.Remove(key);
            if (groups.Count == 0) EditorGUILayout.LabelField("暂时没有执行记录。", EditorStyles.wordWrappedMiniLabel);
            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                var last = group.Records.Last();
                var severity = (CombatRuntimeDiagnosticSeverity)group.Records.Max(item => (int)item.Severity);
                bool expanded = executionGroupExpansion.TryGetValue(group.Key, out var saved) ? saved : index < 3;
                string title = group.InputSequence > 0 ? "输入 #" + group.InputSequence :
                    last.RequestId > 0 ? "动作请求 #" + last.RequestId : last.Serial > 0 ? "动作实例 #" + last.Serial : "执行信息";
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(EditorGUIUtility.IconContent(ExecutionSeverityIcon(severity)), GUILayout.Width(18), GUILayout.Height(18));
                    bool next = EditorGUILayout.Foldout(expanded,
                        new GUIContent(title + " · " + group.Records.Count + " 条 · " + TraceName(last.Kind),
                            "同一输入或动作请求的记录按发生顺序排列。点击具体记录可定位配置；本工具启动的 Play 模拟会暂停并保留现场。"), true);
                    if (next != expanded) executionGroupExpansion[group.Key] = next;
                }
                if (expanded)
                {
                    using (new CombatInspectorIndentScope())
                        foreach (var item in group.Records) DrawExecutionDiagnostic(item);
                }
                EditorGUILayout.Space(3);
            }
        }

        static string ExecutionSeverityIcon(CombatRuntimeDiagnosticSeverity severity)
            => severity == CombatRuntimeDiagnosticSeverity.Error ? "console.erroricon.sml" :
                severity == CombatRuntimeDiagnosticSeverity.Warning ? "console.warnicon.sml" : "console.infoicon.sml";

        void DrawExecutionDiagnostic(CombatRuntimeDiagnostic item)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(EditorGUIUtility.IconContent(ExecutionSeverityIcon(item.Severity)), GUILayout.Width(18), GUILayout.Height(18));
                string tooltip = $"点击定位配置；本工具启动的 Play 模拟会暂停并保留现场，普通 Play 状态保持不变。\n动作标识：{item.ActionId}\n规则标识：{item.TransitionId}\n输入编号：{item.InputSequence}\n请求编号：{item.RequestId}\n动作实例：{item.Serial}";
                var content = new GUIContent($"{item.Time:F3} 秒 · {TraceName(item.Kind)} · {item.Message}", tooltip);
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(item.ActionId) && string.IsNullOrEmpty(item.TransitionId)))
                    if (GUILayout.Button(content, EditorStyles.wordWrappedMiniLabel)) NavigateExecutionDiagnostic(item);
            }
        }

        static List<CombatActionSet> ExecutionOwners(CombatActionSet root)
        {
            var result = new List<CombatActionSet>();
            var visited = new HashSet<CombatActionSet>();
            void Visit(CombatActionSet owner)
            {
                if (!owner || !visited.Add(owner)) return;
                result.Add(owner);
                foreach (var module in owner.modules ?? new List<CombatModule>()) if (module) Visit(module.actionSet);
            }
            Visit(root); return result;
        }

        static string ExecutionSourceAction(CombatRuntimeDiagnostic item, IEnumerable<CombatRuntimeDiagnostic> records, CombatActionInstance current)
        {
            long serial = item.Serial;
            if (item.RequestId > 0 && !string.IsNullOrEmpty(item.TransitionId))
            {
                long sourceSerial = records.LastOrDefault(candidate => candidate.Sequence <= item.Sequence &&
                    candidate.InputSequence == item.InputSequence && candidate.ActionId == item.ActionId &&
                    candidate.TransitionId == item.TransitionId && candidate.Kind == CombatTraceKind.Candidate).Serial;
                if (sourceSerial > 0) serial = sourceSerial;
            }
            if (serial == 0) return null;
            var start = records.LastOrDefault(record => record.Serial == serial && record.Kind == CombatTraceKind.Committed);
            if (!string.IsNullOrEmpty(start.ActionId)) return start.ActionId;
            if (current?.Serial == serial) return current.Definition.id;
            return records.LastOrDefault(record => record.Serial == serial &&
                (record.Kind == CombatTraceKind.Input || record.Kind == CombatTraceKind.Completed || record.Kind == CombatTraceKind.Cancelled)).ActionId;
        }

        static ExecutionLocation ResolveExecutionLocation(CombatActionSet root, CombatRuntimeDiagnostic item,
            IEnumerable<CombatRuntimeDiagnostic> history, CombatActionInstance current)
        {
            var owners = ExecutionOwners(root);
            string sourceId = ExecutionSourceAction(item, history, current);
            var actions = owners.SelectMany(owner => (owner.actions ?? new List<CombatAction>())
                .Where(action => action != null).Select(action => new ExecutionLocation { Owner = owner, Action = action }))
                .OrderBy(location => location.Action.id == sourceId ? 0 : location.Action.id == item.ActionId ? 1 : 2).ToList();
            if (!string.IsNullOrEmpty(item.TransitionId))
            {
                foreach (var location in actions)
                {
                    var action = location.Action;
                    string id = item.TransitionId;
                    if (action.interruptWindows?.Any(window => window != null && window.id == id) == true)
                    { location.Item = CombatTimelineItem.InterruptWindow; location.SelectionId = id; return location; }
                    if (CombatComboRules.EffectiveTransitions(action, CombatComboRules.FindGroup(root, action.comboGroupId)).Any(edge => edge != null && edge.id == id))
                    { location.Item = CombatTimelineItem.Transition; location.SelectionId = id; return location; }
                    foreach (var window in action.windows ?? new List<CombatWindow>())
                    {
                        if (window == null) continue;
                        int page = FindHitRulePage(window, window.id, id);
                        if (window.id == id || page >= 0)
                        {
                            location.Item = CombatTimelineItem.Window; location.SelectionId = window.id; location.HitPage = page;
                            return location;
                        }
                        if (window.buffBranches == null) continue;
                        foreach (var branch in window.buffBranches)
                        {
                            if (branch?.settings == null) continue;
                            page = FindHitRulePage(branch.settings, window.id, id);
                            if (page < 0) continue;
                            location.Item = CombatTimelineItem.Window; location.SelectionId = window.id;
                            location.BuffBranchId = branch.id; location.HitPage = page;
                            return location;
                        }
                    }
                    if (action.buffCues?.Any(cue => cue != null && cue.id == id) == true) location.Item = CombatTimelineItem.Buff;
                    else if (action.audioCues?.Any(cue => cue != null && cue.id == id) == true) location.Item = CombatTimelineItem.Audio;
                    else if (action.effectCues?.Any(cue => cue != null && cue.id == id) == true) location.Item = CombatTimelineItem.Effect;
                    else if (action.syncMarkers?.Any(marker => marker != null && marker.id == id) == true) location.Item = CombatTimelineItem.SyncMarker;
                    // Tracking records already identify their owning action, even after older lifecycle records expire.
                    else if (action.id == item.ActionId && action.trackingWindows?.Find(window => window?.enabled == true && window.id == id) != null)
                        location.Item = CombatTimelineItem.Tracking;
                    else if (id == "tracking" && action.id == item.ActionId && action.HasAttackTracking)
                    { location.Item = CombatTimelineItem.Tracking; return location; }
                    else if (id.StartsWith("combo-resume-", StringComparison.Ordinal) && action.id == sourceId)
                    { location.Item = CombatTimelineItem.ComboResumeWindow; return location; }
                    else continue;
                    location.SelectionId = id; return location;
                }
                foreach (var owner in owners)
                {
                    if (owner.idleTransitions?.Any(edge => edge != null && edge.id == item.TransitionId) == true)
                        return new ExecutionLocation { Owner = owner, Asset = owner, Note = "此记录来自公共输入入口，已打开所属动作集的输入与模组配置。" };
                    var module = owner.modules?.Find(value => value && value.entryTransitions?.Any(edge => edge != null && edge.id == item.TransitionId) == true);
                    if (module) return new ExecutionLocation { Owner = owner, Asset = module, Note = "此记录来自模组输入入口，已定位所属模组资产。" };
                }
            }
            var fallback = actions.FirstOrDefault(location => location.Action.id == item.ActionId);
            if (fallback == null) return null;
            if (!string.IsNullOrEmpty(item.TransitionId))
                fallback.Note = "记录中的规则未在当前配置中找到，已定位关联动作。";
            else if ((item.Category & CombatRuntimeDiagnosticCategory.Sustain) != 0 && fallback.Action.sustain?.enabled == true)
                fallback.Item = CombatTimelineItem.Sustain;
            else if ((item.Category & (CombatRuntimeDiagnosticCategory.Ability | CombatRuntimeDiagnosticCategory.Cooldown)) != 0 && fallback.Action.skill?.enabled == true)
                fallback.Item = CombatTimelineItem.Activation;
            else if (item.Topic == CombatRuntimeTopic.Animation) fallback.Item = CombatTimelineItem.Animation;
            return fallback;
        }

        static int FindHitRulePage(CombatHitSettings settings, string windowId, string ruleId)
        {
            if (settings.effectRules?.Any(rule => rule != null && (rule.id == ruleId || "hit-rule:" + windowId + ":" + rule.id == ruleId)) == true) return 1;
            return settings.damageRules?.Any(rule => rule != null && rule.id == ruleId) == true ? 0 : -1;
        }

        bool NavigateExecutionDiagnostic(CombatRuntimeDiagnostic item)
        {
            var playRunner = ObservedPlayRunner();
            var runner = playRunner ?? (EnemyMode ? preview?.World?.target.runner : preview?.World?.player.runner);
            var location = ResolveExecutionLocation(set, item, runner?.Diagnostics ?? Enumerable.Empty<CombatRuntimeDiagnostic>(), runner?.Current);
            if (location == null)
            {
                SetCombatDiagnostic(DiagnosticGroup("combat.execution-navigation"), CombatDiagnosticEntry.Warning("missing-target", "执行记录定位",
                    "找不到记录对应的动作或规则。配置可能已删除或属于另一套动作集；当前选择与试打现场已保留。", set));
                return false;
            }
            string runtimeNote = PauseExecutionSource(playRunner);
            if (location.Asset)
            {
                if (location.Asset is CombatActionSet) CombatConfigurationWindow.Open(location.Owner);
                Selection.activeObject = location.Asset; EditorGUIUtility.PingObject(location.Asset);
            }
            else
            {
                var window = NavigateActionConfiguration(location);
                if (window != this) location.Note = "已在独立工作台打开模组动作，原试打现场与执行记录已保留。";
            }
            SetCombatDiagnostic(DiagnosticGroup("combat.execution-navigation"), CombatDiagnosticEntry.Info("located", "执行记录定位",
                (location.Note ?? "已定位配置。") + " " + runtimeNote, location.Asset ? location.Asset : location.Owner));
            UpdateStatus(); Repaint(); return true;
        }

        string PauseExecutionSource(CombatActionRunner playRunner)
        {
            if (playRunner != null)
            {
                if (CombatSimulationSession.IsActive && EditorApplication.isPlaying && ReferenceEquals(playRunner, ObservedPlayRunner()))
                {
                    CombatSimulationSession.SetPaused(true);
                    return "Play 模拟已暂停，当前现场与执行记录已保留；修改并保存配置后，在 Play 模拟窗口点击“重置”验证。";
                }
                return "当前 Play 状态保持不变，执行记录已保留；修改并保存配置后重新运行验证。";
            }
            preview?.Pause();
            return preview?.World != null ? "试打已暂停，当前现场与执行记录已保留；修改并保存配置后重新开始试打。" :
                "修改并保存配置后，在 Play 模拟窗口点击“重置”或重新启动验证。";
        }

        List<CombatDiagnosticEntry> ActionValidationErrors(CombatActionSet root, string prefix, string source)
        {
            var locations = new CombatValidationLocations();
            var errors = CombatValidation.Validate(root, null, locations);
            return errors.Select((message, index) => CombatDiagnosticEntry.Error(prefix + index, source, message, root,
                locations.TryGet(index, out var target) ? ValidationLocator(root, target, this) :
                CombatConfigurationWindow.GetAbilityLibraryLocator(root, message))).ToList();
        }

        internal static Action ValidationLocator(CombatActionSet root, CombatValidationTarget target, CombatWorkbench host = null)
        {
            if (target.Action == null)
                return () => CombatAbilityEditor.OpenDiagnostic(root, target);
            if (target.Item is ActionTransition shared && !string.IsNullOrEmpty(shared.inheritedComboGroupId))
                return () =>
                {
                    var group = CombatComboRules.FindGroup(root, shared.inheritedComboGroupId);
                    if (group?.sharedTransitions?.Any(rule => rule != null && rule.id == shared.id) == true)
                        CombatComboGroupWindow.Open(root, group.id, shared.id, target.Field);
                    else if (focusedWindow)
                        focusedWindow.ShowNotification(new GUIContent("该共享跳转已移除，请重新校验。"));
                };
            return () =>
            {
                var action = target.Action;
                var owner = !root ? null : root.actions?.Contains(action) == true ? root :
                    root.modules?.FirstOrDefault(module => module && module.actionSet && module.actionSet.actions?.Contains(action) == true)?.actionSet;
                if (!owner)
                {
                    if (focusedWindow) focusedWindow.ShowNotification(new GUIContent("该动作已移除，请重新校验。"));
                    return;
                }
                var location = new ExecutionLocation { Owner = owner, Action = action };
                switch (target.Item)
                {
                    case CombatWindow window:
                        location.Item = CombatTimelineItem.Window; location.SelectionId = window.id;
                        if (target.Field == nameof(CombatHitSettings.effectRules)) location.HitPage = 1;
                        else if (target.Field == nameof(CombatHitSettings.damageRules)) location.HitPage = 0;
                        break;
                    case CombatHitBuffBranch branch:
                        var parent = action.windows?.Find(window => window?.buffBranches?.Contains(branch) == true);
                        if (parent == null) break;
                        location.Item = CombatTimelineItem.Window; location.SelectionId = parent.id; location.BuffBranchId = branch.id;
                        location.HitPage = target.Field == nameof(CombatHitSettings.effectRules) ? 1 :
                            target.Field == nameof(CombatHitSettings.feedback) ? 2 : 0;
                        break;
                    case ActionTransition edge: location.Item = CombatTimelineItem.Transition; location.SelectionId = edge.id; break;
                    case CombatInterruptWindow interrupt: location.Item = CombatTimelineItem.InterruptWindow; location.SelectionId = interrupt.id; break;
                    case CombatSyncMarker marker: location.Item = CombatTimelineItem.SyncMarker; location.SelectionId = marker.id; break;
                    case CombatBuffCue cue: location.Item = CombatTimelineItem.Buff; location.SelectionId = cue.id; break;
                    case CombatAction _ when target.Field == nameof(action.rootMotion): location.Item = CombatTimelineItem.Animation; break;
                    default:
                        if (target.Item != null && ReferenceEquals(target.Item, action.skill)) location.Item = CombatTimelineItem.Activation;
                        break;
                }
                if (!host)
                {
                    host = GetWindow<CombatWorkbench>();
                    host.titleContent = new GUIContent("战斗工作台");
                    host.Show();
                    if (host.assets == null) host.CreateGUI();
                    if (!host.set) host.ApplyActionSet(owner, action.id);
                }
                if (host.showLocomotion && host.set == owner) host.SetWorkbenchPage(false);
                var destination = host.NavigateActionConfiguration(location);
                destination.HighlightValidationTarget(location, target);
                if (!destination.PreviewSuspended && destination.preview?.World == null) destination.Seek(0);
                else destination.preview?.Pause();
                destination.Focus();
            };
        }

        readonly CombatFieldHighlight controlHighlight = new CombatFieldHighlight();

        void ClearValidationHighlight()
        {
            controlHighlight.Clear();
            highlightedTarget = null;
            highlightedField = null;
            scrollToHighlight = false;
        }

        void HighlightValidationTarget(ExecutionLocation location, CombatValidationTarget target)
        {
            motionMessage = null;
            if (timeline.SelectionKind != location.Item)
            {
                ShowNotification(new GUIContent("该时间轴条目已变化，请重新校验。"));
                return;
            }
            switch (target.Field)
            {
                case nameof(CombatAction.rootMotion):
                    motionExpanded = true;
                    HighlightConfiguration(location.Action, target.Field);
                    break;
                case "start":
                case "time":
                case "end":
                    controlHighlight.Flash(target.Field == "end" ? endField : startField);
                    break;
                case nameof(ActionTransition.targetId):
                    HighlightConfiguration(timeline.SelectedTransitionSource, target.Field);
                    break;
                case null:
                    controlHighlight.Flash(detailTitle);
                    break;
                default:
                    HighlightConfiguration(target.Item, target.Field);
                    break;
            }
        }

        object highlightedTarget;
        string highlightedField;
        bool scrollToHighlight;
        double highlightUntil;

        void HighlightConfiguration(object target, string field)
        {
            highlightedTarget = target;
            highlightedField = field;
            scrollToHighlight = true;
            highlightUntil = EditorApplication.timeSinceStartup + 3;
            detail.MarkDirtyRepaint();
        }

        void HighlightLastControl(object target, string field)
        {
            if (Event.current.type != EventType.Repaint || !ReferenceEquals(highlightedTarget, target) || highlightedField != field) return;
            CombatFieldHighlight.DrawLast(detail, highlightUntil, ref scrollToHighlight, ref inspectorScroll);
        }

        CombatWorkbench NavigateActionConfiguration(ExecutionLocation location)
        {
            var window = this;
            if (location.Owner != set)
            {
                window = CreateInstance<CombatWorkbench>();
                window.titleContent = new GUIContent("战斗动作 · " + location.Owner.displayName);
                window.set = location.Owner; window.selected = location.Owner.actions.IndexOf(location.Action);
                window.Show(); if (window.assets == null) window.CreateGUI();
            }
            window.NavigateLocalExecution(location);
            return window;
        }

        void NavigateLocalExecution(ExecutionLocation location)
        {
            ClearValidationHighlight();
            // Select()/Seek() intentionally rebuild preview state. Evidence navigation only changes authoring selection.
            executionNavigationActive = true;
            try
            {
                transitionViewing = false; transitionToggle?.SetValueWithoutNotify(false); CancelTransitionScrub();
                ClearEnemyDetailContext(); reactionProfileViewing = false;
                selected = set.actions.IndexOf(location.Action); inspectorScroll = Vector2.zero;
                if (!MatchingActionIndices(set, filter).Contains(selected)) { filter = ""; search?.SetValueWithoutNotify(""); }
                timeline?.ClearSelection(); RefreshList(); RefreshSelection(); ShowEditorTab(true);
                if (actionCategoryViews.TryGetValue(ActionCategory(location.Action), out var category)) category.value = true;
                switch (location.Item)
                {
                    case CombatTimelineItem.Window:
                        if (string.IsNullOrEmpty(location.BuffBranchId) ||
                            !timeline.SelectBuffBranch(CombatTimelineItem.Window, location.SelectionId, location.BuffBranchId))
                            timeline.SelectWindow(location.SelectionId);
                        if (location.HitPage >= 0) SetHitInspectorPage(location.HitPage);
                        break;
                    case CombatTimelineItem.Transition: timeline.SelectTransition(location.SelectionId); break;
                    case CombatTimelineItem.InterruptWindow: timeline.SelectInterruptWindow(location.SelectionId); break;
                    case CombatTimelineItem.Buff: timeline.SelectBuff(location.SelectionId); break;
                    case CombatTimelineItem.Audio: timeline.SelectAudio(location.SelectionId); break;
                    case CombatTimelineItem.Effect: timeline.SelectEffect(location.SelectionId); break;
                    case CombatTimelineItem.SyncMarker: timeline.SelectSyncMarker(location.SelectionId); break;
                    case CombatTimelineItem.Sustain: timeline.SelectSustain(); break;
                    case CombatTimelineItem.Tracking: timeline.SelectTracking(location.SelectionId); break;
                    case CombatTimelineItem.Activation: timeline.SelectActivation(); break;
                    case CombatTimelineItem.ComboResumeWindow: timeline.SelectComboResumeWindow(); break;
                    case CombatTimelineItem.Animation: timeline.SelectAnimation(); break;
                }
                UpdateDetails(); timeline.RevealSelection();
                assets?.schedule.Execute(() =>
                {
                    if (Selected != location.Action) return;
                    var row = actionListRows.Find(item => ReferenceEquals(item.action, location.Action)).view;
                    if (row != null) assets.ScrollTo(row);
                });
            }
            finally { executionNavigationActive = false; }
        }

        void DrawEnemyDecisionRecord(CombatRuntimeStateRecord item)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(EditorGUIUtility.IconContent(ExecutionSeverityIcon(item.Severity)), GUILayout.Width(18), GUILayout.Height(18));
                var content = new GUIContent($"{item.Time:F3} 秒 · {item.Message}", item.Detail + "\n点击定位行为节点；本工具启动的 Play 模拟会暂停，普通 Play 状态保持不变。");
                if (string.IsNullOrEmpty(item.SourceId)) EditorGUILayout.LabelField(content, EditorStyles.wordWrappedMiniLabel);
                else if (GUILayout.Button(content, EditorStyles.wordWrappedMiniLabel)) NavigateEnemyDecisionRecord(item);
            }
        }

        bool NavigateEnemyDecisionRecord(CombatRuntimeStateRecord item)
        {
            if (!EnemyMode || enemy?.behaviorTree?.nodes?.Any(node => node != null && node.id == item.SourceId) != true)
            {
                SetCombatDiagnostic("enemy.execution-navigation", CombatDiagnosticEntry.Warning("missing-node", "行为记录定位", "记录对应的行为节点已不存在；当前选择与试打现场已保留。", enemy));
                return false;
            }
            string runtimeNote = PauseExecutionSource(ObservedPlayRunner());
            transitionViewing = false; transitionToggle?.SetValueWithoutNotify(false);
            behaviorTreeView.SelectNode(item.SourceId); ShowEditorTab(false); behaviorTreeView.FocusSelection();
            SetCombatDiagnostic("enemy.execution-navigation", CombatDiagnosticEntry.Info("located-node", "行为记录定位", "已定位行为节点。 " + runtimeNote, enemy.behaviorTree));
            UpdateStatus(); Repaint(); return true;
        }
    }
}
