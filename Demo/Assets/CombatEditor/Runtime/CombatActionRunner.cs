using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatStateLeases
    {
        readonly Dictionary<CombatWindowKind, HashSet<long>> owners = new Dictionary<CombatWindowKind, HashSet<long>>();
        readonly Dictionary<CombatWindowKind, SortedDictionary<long, CombatWindow>> windows = new Dictionary<CombatWindowKind, SortedDictionary<long, CombatWindow>>();
        public void Acquire(CombatWindowKind kind, long token)
            => Acquire(kind, token, null);
        public void Acquire(CombatWindowKind kind, long token, CombatWindow window)
        {
            if (!owners.TryGetValue(kind, out var set)) owners.Add(kind, set = new HashSet<long>());
            bool added = set.Add(token);
            if (kind == CombatWindowKind.SuperArmor && added)
                armor.Add(token, new ArmorWindow(token, window));
            if (!windows.TryGetValue(kind, out var entries)) windows.Add(kind, entries = new SortedDictionary<long, CombatWindow>());
            entries[token] = window;
        }
        public void Release(CombatWindowKind kind, long token)
        {
            if (owners.TryGetValue(kind, out var set)) set.Remove(token);
            if (windows.TryGetValue(kind, out var entries)) entries.Remove(token);
            if (kind == CombatWindowKind.SuperArmor) armor.Remove(token);
        }
        public bool Has(CombatWindowKind kind) => owners.TryGetValue(kind, out var set) && set.Count > 0;
        public IEnumerable<CombatWindow> Windows(CombatWindowKind kind)
            => windows.TryGetValue(kind, out var entries) ? entries.Reverse().Select(pair => pair.Value) : Enumerable.Empty<CombatWindow>();
        public void Clear() { owners.Clear(); windows.Clear(); armor.Clear(); }
    }

    public sealed class CombatActionInstance
    {
        public CombatAction Definition { get; internal set; }
        public long Serial { get; internal set; }
        public float Time { get; internal set; }
        public double StartedAt { get; internal set; }
        internal long preInputBaseline;
        public bool ConfirmedHit { get; internal set; }
        uint attackOutcomes;
        internal bool HitWindowsSettled { get; set; }
        internal bool HasAttackContact => attackOutcomes != 0 || ConfirmedHit;
        internal bool BlockSucceeded { get; private set; }
        internal bool ParrySucceeded { get; private set; }
        public long RequestId { get; internal set; }
        public CombatActionRequestSource Source { get; internal set; }
        public int Priority { get; internal set; }
        public string ModuleId { get; internal set; }
        public CombatActionPhase Phase { get; internal set; }
        public float Elapsed { get; internal set; }
        public float SustainTime { get; internal set; }
        public int SustainLoops { get; internal set; }
        public float ChargeSeconds { get; internal set; }
        public int ChargeLevel { get; internal set; }
        public float? InterruptedBlendSeconds { get; internal set; }
        public bool InterruptedByMovement { get; internal set; }
        public CombatInterruptWindow MovementInterruptWindow { get; internal set; }
        public CombatAbilityDefinition Ability { get; internal set; }
        public bool IsReaction { get; internal set; }
        internal float sustainDeadline;
        internal long sustainInputSequence;
        internal HashSet<string> attemptedAutomaticTransitions;
        internal readonly Dictionary<string, CombatWindow> resolvedHitWindows = new Dictionary<string, CombatWindow>();
        internal readonly HashSet<string> activeWindows = new HashSet<string>();
        internal readonly Dictionary<string, HashSet<int>> hitTargets = new Dictionary<string, HashSet<int>>();
        readonly Dictionary<string, Dictionary<int, float>> repeatedHitTimes = new Dictionary<string, Dictionary<int, float>>();
        readonly Dictionary<string, Dictionary<int, int>> hitIndices = new Dictionary<string, Dictionary<int, int>>();
        public void ConfirmHit() => ConfirmedHit = true;
        internal void RecordAttackOutcome(HitOutcome outcome)
        {
            attackOutcomes |= 1u << (int)outcome;
            if (CombatHitResolver.IsConfirmedHit(outcome)) ConfirmHit();
        }
        internal bool HasAttackOutcome(HitOutcome outcome) => (attackOutcomes & (1u << (int)outcome)) != 0;
        internal void RecordDefenseOutcome(HitOutcome outcome)
        {
            if (outcome == HitOutcome.Blocked) BlockSucceeded = true;
            else if (outcome == HitOutcome.Parried) ParrySucceeded = true;
        }

        public bool RegisterHit(string windowId, int target)
        {
            if (!hitTargets.TryGetValue(windowId, out var targets)) hitTargets.Add(windowId, targets = new HashSet<int>());
            return targets.Add(target);
        }
        public bool RegisterHit(string windowId, int target, float repeatInterval)
        {
            if (repeatInterval <= 0 || !CombatValidation.Finite(repeatInterval)) return RegisterHit(windowId, target);
            if (!repeatedHitTimes.TryGetValue(windowId, out var times)) repeatedHitTimes.Add(windowId, times = new Dictionary<int, float>());
            if (times.TryGetValue(target, out float previous) && Elapsed - previous < repeatInterval - .00001f) return false;
            times[target] = Elapsed;
            RegisterHit(windowId, target);
            if (!hitIndices.TryGetValue(windowId, out var indices)) hitIndices.Add(windowId, indices = new Dictionary<int, int>());
            indices.TryGetValue(target, out int index); indices[target] = index + 1;
            return true;
        }
        public int HitIndex(string windowId, int target)
            => hitIndices.TryGetValue(windowId, out var indices) && indices.TryGetValue(target, out int index) ? index : 0;
    }

    public readonly struct CombatActionStart
    {
        public readonly CombatActionInstance instance;
        public readonly float blendSeconds;
        public readonly AnimationCurve blendCurve;
        public CombatActionStart(CombatActionInstance instance, float blendSeconds, AnimationCurve blendCurve = null)
        { this.instance = instance; this.blendSeconds = blendSeconds; this.blendCurve = CombatBlend.Copy(blendCurve); }
    }

    // No scene, Animator or global time dependency: the same executor runs in game and editor simulation.
    public sealed partial class CombatActionRunner
    {
        readonly Dictionary<string, CombatAction> definitions;
        readonly ActionTransition[] baseEntries;
        Dictionary<(ActionTransition, CombatInterruptWindow), CombatProbabilityRolls> automaticEntryRolls;
        readonly Queue<string> logs = new Queue<string>();
        readonly Queue<CombatExecutionTrace> trace = new Queue<CombatExecutionTrace>();
        readonly Dictionary<string, CombatModuleSnapshot> modules = new Dictionary<string, CombatModuleSnapshot>();
        readonly Dictionary<string, ActionTransition[]> moduleEntries = new Dictionary<string, ActionTransition[]>();
        readonly Dictionary<string, HashSet<string>> moduleMembers = new Dictionary<string, HashSet<string>>();
        readonly HashSet<string> assignedActions = new HashSet<string>();
        readonly Dictionary<string, Func<CombatConditionContext, CombatConditionResult>> predicates = new Dictionary<string, Func<CombatConditionContext, CombatConditionResult>>(StringComparer.Ordinal);
        long serial;
        long nextRequest;
        long mutationVersion;
        long tracedInput;
        string completedActionId;
        bool ticking;
        bool backgroundTicking;
        int evaluatingConditions;
        bool conditionMutationAttempted;
        float freezeRemaining;
        public CombatInputHistory Inputs { get; } = new CombatInputHistory();
        public CombatStateLeases States { get; } = new CombatStateLeases();
        public CombatActionInstance Current { get; private set; }
        public CombatConditionContext Context { get; } = new CombatConditionContext();
        internal IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> LocomotionPredicates => predicates;
        /// <summary>是否评估输入入口和动作派生。关闭后仍推进当前动作、Buff、命中和受击响应。</summary>
        public bool ActionInputEnabled { get; set; } = true;
        public string ActiveModuleId { get; private set; } = "";
        public double InputTime { get; private set; }
        public float LastActionDelta { get; private set; }
        /// <summary>角色启用时的生命基准，用于行为树的生命比例条件。</summary>
        public float InitialHealth { get; }
        public float Resource => Effects.GetBase(CombatAttributeKeys.Resource);
        public float FreezeRemaining => freezeRemaining;
        public float MotionSampleStart { get; private set; }
        public float MotionSampleDelta { get; private set; }
        public IEnumerable<string> Logs => logs;
        public IEnumerable<CombatExecutionTrace> Trace => trace;
        public event Action<CombatActionRequestResult> RequestChanged;
        public event Action<CombatActionStart> Started;
        public event Action<CombatActionInstance, string> Ended;
        public event Action<CombatActionInstance, CombatWindow> SampleHit;
        internal Func<CombatFormChange, string> ApplyFormPresentation { get; set; }
        public event Action<CombatActionInstance, Vector3, float> Motion;
        public event Action<string> Logged;
        public CombatActionRunner(CombatActionSet set) : this(set, null) { }

        public CombatActionRunner(CombatActionSet set, float? initialHealth)
        {
            var errors = CombatValidation.Validate(set);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors));
            definitions = set.actions.ToDictionary(action => action.id, action => action.Copy());
            Inputs.Configure(set.inputProfile);
            baseEntries = set.idleTransitions.Select(edge => edge.Copy()).OrderByDescending(edge => edge.priority).ToArray();
            foreach (var module in set.modules)
            {
                var snapshot = module.Compile(set);
                modules.Add(snapshot.id, snapshot);
                var explicitEntries = baseEntries.Concat(snapshot.entryTransitions).OrderByDescending(edge => edge.priority).ToArray();
                moduleEntries.Add(snapshot.id, explicitEntries);
                var members = snapshot.actionIds.Count == 0
                    ? new HashSet<string>(snapshot.actionSet.actions.Select(action => action.id))
                    : new HashSet<string>(snapshot.actionIds);
                moduleMembers.Add(snapshot.id, members);
                foreach (var action in snapshot.actionSet.actions)
                    if (action != null && members.Contains(action.id) && !definitions.ContainsKey(action.id)) definitions.Add(action.id, action.Copy());
                assignedActions.UnionWith(members);
            }
            foreach (var action in definitions.Values)
                action.transitions = action.transitions.OrderByDescending(edge => edge.priority).ToList();
            ActiveModuleId = set.initialModuleId ?? "";
            Responses = new CombatReactionSnapshot(set.reactionProfile);
            InitializeAbilities(set, initialHealth);
            InitialHealth = Effects.GetBase(CombatAttributeKeys.Health);
            InitializePresentationDefinitions();
            InitializeCombo(set);
            RefreshContext();
        }
        public void SetResource(float value)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (!CombatValidation.Finite(value)) return;
            Effects.SetBase(CombatAttributeKeys.Resource, Mathf.Max(0, value));
            mutationVersion++;
            RefreshContext();
        }
        public void RegisterCondition(string key, Func<CombatConditionContext, CombatConditionResult> predicate)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("条件标识不能为空", nameof(key));
            if (predicate == null) throw new ArgumentNullException(nameof(predicate));
            predicates[key] = predicate;
        }
        public bool UnregisterCondition(string key) => key != null && predicates.Remove(key);
        public bool Request(string id, out string reason, float blend = .12f, float start = 0)
        {
            var result = Request(new CombatActionRequest { actionId = id, blendSeconds = blend, targetStart = start });
            reason = result.Reason;
            return result.Accepted;
        }
        public CombatActionRequestResult Request(CombatActionRequest request)
            => RequestInternal(request, null);

        internal CombatActionRequestResult Request(CombatActionRequest request, CombatInputHistory.Record inputRecord)
            => RequestInternal(request, null, inputRecord: inputRecord);

        CombatProbabilityRolls RequestRolls(CombatInputHistory.Record input, ActionTransition edge, CombatInterruptWindow interrupt)
        {
            if (input != null) return input.ProbabilityRolls;
            // Automatic idle entries are polled throughout idle or an interrupt window.
            // A point transition on the current action is already attempted only once.
            if (edge?.IsAutomatic != true || Current != null && interrupt == null) return new CombatProbabilityRolls();
            automaticEntryRolls ??= new Dictionary<(ActionTransition, CombatInterruptWindow), CombatProbabilityRolls>();
            var key = (edge, interrupt);
            if (!automaticEntryRolls.TryGetValue(key, out var rolls))
                automaticEntryRolls.Add(key, rolls = new CombatProbabilityRolls());
            return rolls;
        }

        CombatActionRequestResult RequestInternal(CombatActionRequest source, ActionTransition edge,
            CombatInterruptWindow interrupt = null, bool forcedReaction = false,
            CombatInputHistory.Record inputRecord = null, bool traversedInputWindow = false)
        {
            var request = source?.Copy() ?? new CombatActionRequest();
            long requestId = ++nextRequest;
            int inputGeneration = Inputs.Generation;
            bool ValidWindowInput(bool allowConsumed = false) => !traversedInputWindow ||
                inputGeneration == Inputs.Generation && Inputs.BufferedInputValid(inputRecord, edge.minimumHold, InputTime, allowConsumed);
            if (request.source == CombatActionRequestSource.Input && edge != null)
                RememberDiagnosticRequest(requestId, edge, inputRecord, interrupt);
            if (evaluatingConditions > 0 || backgroundTicking)
            {
                if (evaluatingConditions > 0) conditionMutationAttempted = true;
                // Do not dispatch callbacks from this guard: an impure predicate must not recurse through diagnostics.
                var rejected = new CombatActionRequestResult(requestId, 0, request.actionId, ActiveModuleId,
                    request.source, CombatActionRequestState.Rejected, backgroundTicking ? "后台队员状态更新期间不能启动动作" : "条件判断期间不能提交动作请求");
                AddTrace(CombatTraceKind.Rejected, request.actionId, interrupt?.id ?? edge?.id, requestId, 0, rejected.Reason, false);
                return rejected;
            }
            long expected = mutationVersion;
            long effectVersion = Effects.Version;
            Publish(new CombatActionRequestResult(requestId, 0, request.actionId, ActiveModuleId,
                request.source, CombatActionRequestState.Requested, "收到动作请求"));
            AddTrace(CombatTraceKind.Requested, request.actionId, interrupt?.id ?? edge?.id, requestId, 0,
                "请求：" + DiagnosticActionName(request.actionId) + "，来源：" + DiagnosticSourceName(request.source));
            if (mutationVersion != expected || Effects.Version != effectVersion) return Reject(request, requestId, edge, "请求回调已改变执行状态", interrupt);
            if (!ValidWindowInput()) return Reject(request, requestId, edge, "预输入已清空、消费或松开", interrupt);
            var conditionAction = Current;
            if (request.policy == CombatActionRequestPolicy.RespectInterruptWindows && conditionAction != null)
            {
                interrupt = interrupt ?? FindInterruptWindow(conditionAction, request.actionId);
                if (interrupt != null) request.blendSeconds = interrupt.blendSeconds;
            }
            // Resolve once while the source still exists. The second admission check follows Ended callbacks,
            // so it must reuse this time rather than resynchronize against a now-empty Current.
            if (edge != null)
            {
                definitions.TryGetValue(request.actionId ?? "", out var timingTarget);
                if (!CombatTransitionTiming.TryResolve(conditionAction?.Definition, timingTarget, edge, conditionAction?.Time ?? 0,
                    out request.targetStart, out var timingReason)) return Reject(request, requestId, edge, timingReason, interrupt);
            }
            string targetModule = string.IsNullOrEmpty(request.targetModuleId) ? ActiveModuleId : request.targetModuleId;
            var rolls = RequestRolls(inputRecord, edge, interrupt);
            if (!ValidateRequest(request, edge, interrupt, targetModule, conditionAction, requestId, rolls, out var action, out var reason, forcedReaction, traversedInputWindow))
                return Reject(request, requestId, edge, reason, interrupt);
            if (mutationVersion != expected) return Reject(request, requestId, edge, "条件回调已改变执行状态", interrupt);
            if (!ValidWindowInput()) return Reject(request, requestId, edge, "预输入已清空、消费或松开", interrupt);

            // End callbacks may submit their own action. That submission wins and this request never pays a cost.
            if (Current != null)
            {
                expected = mutationVersion + 1;
                if (interrupt != null) Current.InterruptedBlendSeconds = interrupt.blendSeconds;
                bool completed = interrupt == null && edge?.IsAutomatic == true &&
                    edge.start == Current.Definition.duration && Current.Time >= Current.Definition.duration &&
                    Current.Phase != CombatActionPhase.Sustain;
                if (completed) Finish("自然结束", true);
                else Stop(forcedReaction ? "被受击响应强制打断" : interrupt == null ? "被新动作替换" : "被允许的动作打断");
                if (mutationVersion != expected || Current != null)
                    return Reject(request, requestId, edge, "结束回调已提交其他动作或改变执行状态", interrupt);
                // End notifications are extension points: recheck affordability and conditions before committing.
                if (!ValidateRequest(request, edge, interrupt, targetModule, conditionAction, requestId, rolls, out action, out reason, forcedReaction, traversedInputWindow))
                    return Reject(request, requestId, edge, reason, interrupt);
                if (mutationVersion != expected) return Reject(request, requestId, edge, "条件回调已改变执行状态", interrupt);
                // Finish consumed the owned input; only clearing it or releasing a required hold cancels admission now.
                if (!ValidWindowInput(true)) return Reject(request, requestId, edge, "预输入已清空或松开", interrupt);
            }
            string oldModule = ActiveModuleId;
            ActiveModuleId = targetModule;
            var instance = new CombatActionInstance
            {
                Definition = action, RequestId = requestId, Source = request.source,
                Priority = request.priority, ModuleId = targetModule, Time = request.targetStart, StartedAt = InputTime,
                preInputBaseline = Inputs.LastSequence,
                Ability = forcedReaction ? null : EnteringAbility(action, conditionAction, edge), IsReaction = forcedReaction
            };
            // Cost thresholds notify after the new instance exists. A callback may then
            // cancel or replace this instance without being silently overwritten.
            using (Effects.DeferStateRules(this))
            {
                if (!forcedReaction) CommitAbility(action, requestId);
                instance.Serial = ++serial;
                mutationVersion++;
                completedActionId = null;
                Current = instance;
                automaticEntryRolls?.Clear();
                InitializeSustain(instance, conditionAction);
                SynchronizeWindows(instance, request.targetStart);
                OnComboActionStarted(instance, oldModule);
            }
            if (Current != instance) return new CombatActionRequestResult(requestId, instance.Serial, action.id, targetModule, request.source, CombatActionRequestState.Cancelled, "动作在消耗结果回调中被取消或替换");
            InitializeBuffs(instance);
            if (Current != instance) return new CombatActionRequestResult(requestId, instance.Serial, action.id, targetModule, request.source, CombatActionRequestState.Cancelled, "动作在时间轴效果回调中被取消");
            RefreshContext();
            var result = new CombatActionRequestResult(requestId, instance.Serial, action.id, targetModule,
                request.source, CombatActionRequestState.Started, "动作已启动");
            string moduleMessage = oldModule != targetModule ? AddTrace(CombatTraceKind.ModuleChanged, action.id, interrupt?.id ?? edge?.id, requestId, instance.Serial, "切换模组：" + ModuleName(targetModule), false) : null;
            string commitMessage = AddTrace(CombatTraceKind.Committed, action.id, interrupt?.id ?? edge?.id, requestId, instance.Serial, "启动：" + action.displayName, false);
            Publish(result);
            if (Current == instance) Started?.Invoke(new CombatActionStart(instance, request.blendSeconds, request.blendCurve));
            if (Current == instance) InitializePresentation(instance);
            if (moduleMessage != null) Logged?.Invoke(moduleMessage);
            Logged?.Invoke(commitMessage);
            return result;
        }

        bool ValidateRequest(CombatActionRequest request, ActionTransition edge, CombatInterruptWindow interrupt,
            string targetModule, CombatActionInstance conditionAction, long requestId, CombatProbabilityRolls rolls,
            out CombatAction action, out string reason, bool forcedReaction = false, bool traversedInputWindow = false)
        {
            action = null;
            reason = "";
            if (!Enum.IsDefined(typeof(CombatActionRequestSource), request.source) || !Enum.IsDefined(typeof(CombatActionRequestPolicy), request.policy))
            { reason = "请求来源或替换策略无效"; return false; }
            if (!definitions.TryGetValue(request.actionId ?? "", out action)) { reason = "目标动作不存在"; return false; }
            if (Effects.GetBase(CombatAttributeKeys.Health) <= 0) { reason = "生命耗尽，无法启动动作"; return false; }
            if (!CombatValidation.Finite(request.targetStart) || request.targetStart < 0 || request.targetStart >= action.duration ||
                !CombatValidation.Finite(request.blendSeconds) || request.blendSeconds < 0)
            { reason = "起播或混合参数无效"; return false; }
            if (!CombatBlend.IsValid(request.blendCurve, out reason)) return false;
            if (forcedReaction) return true;
            if (ResponseLockRemaining > 0) { reason = "受击硬直中，暂时无法主动启动动作"; return false; }
            if (Current != null && request.policy == CombatActionRequestPolicy.IdleOnly)
            { reason = "当前动作尚未结束"; return false; }
            if (Current != null && request.policy == CombatActionRequestPolicy.RespectPriority && request.priority < Current.Priority)
            { reason = "请求优先级低于当前动作"; return false; }
            if (request.policy == CombatActionRequestPolicy.RespectInterruptWindows && conditionAction != null &&
                (interrupt == null || !InterruptAllows(conditionAction, interrupt, request.actionId, traversedInputWindow)))
            { reason = "当前动作未在允许打断区间内开放该动作"; return false; }
            string ruleId = interrupt?.id ?? edge?.id;
            if (!ValidateModuleSwitch(targetModule, conditionAction, out reason, request.actionId, ruleId, requestId, rolls)) return false;
            if (!IsActionAvailable(action.id, targetModule)) { reason = "目标动作不属于当前战斗模组"; return false; }
            if (!ValidateAbility(action, conditionAction, edge, requestId, rolls, out reason)) return false;
            if (edge != null)
            {
                if (edge.requiresHit && (conditionAction == null || !conditionAction.ConfirmedHit))
                {
                    reason = interrupt == null ? "派生需要命中确认" : "打断需要命中确认";
                    AddTrace(CombatTraceKind.ConditionFailed, action.id, ruleId, requestId, conditionAction?.Serial ?? 0, reason);
                    return false;
                }
                if (!Evaluate(edge.conditions, conditionAction, out reason, action.id, ruleId, requestId, rolls)) return false;
            }
            return true;
        }

        bool IsActionAvailable(string actionId, string moduleId)
            => !assignedActions.Contains(actionId) || (!string.IsNullOrEmpty(moduleId) && moduleMembers.TryGetValue(moduleId, out var members) && members.Contains(actionId));

        bool ValidateModuleSwitch(string targetModule, CombatActionInstance conditionAction, out string reason,
            string actionId = null, string edgeId = null, long requestId = 0, CombatProbabilityRolls rolls = null, bool allowBase = false)
        {
            reason = "";
            if (targetModule == ActiveModuleId) return true;
            modules.TryGetValue(targetModule ?? "", out var target);
            if (target == null && (!allowBase || !string.IsNullOrEmpty(targetModule)))
            { reason = "目标战斗模组不存在"; return false; }
            if (modules.TryGetValue(ActiveModuleId, out var old))
            {
                if (!string.IsNullOrEmpty(old.exitActionId) && conditionAction?.Definition.id != old.exitActionId && completedActionId != old.exitActionId)
                { reason = "需要先执行模组退出动作：" + old.exitActionId; return false; }
                if (!Evaluate(old.exitConditions, conditionAction, out reason, actionId, edgeId, requestId, rolls)) return false;
            }
            return target == null || Evaluate(target.entryConditions, conditionAction, out reason, actionId, edgeId, requestId, rolls);
        }

        public bool TrySwitchModule(string id, out string reason, bool startEntry = true)
        {
            reason = "战斗模组已切换";
            if (evaluatingConditions > 0)
            {
                conditionMutationAttempted = true;
                reason = "条件判断期间不能切换战斗模组";
                return false;
            }
            if (id == ActiveModuleId) { reason = "当前已是该战斗模组"; return true; }
            if (ResponseLockRemaining > 0) { reason = "受击硬直中，暂时无法主动切换战斗模组"; return false; }
            if (!modules.TryGetValue(id ?? "", out var target)) { reason = "目标战斗模组不存在"; return false; }
            if (startEntry && !string.IsNullOrEmpty(target.entryActionId))
            {
                var result = Request(new CombatActionRequest { actionId = target.entryActionId, targetModuleId = id });
                reason = result.Reason;
                return result.Accepted;
            }
            long expected = mutationVersion;
            var conditionAction = Current;
            var rolls = new CombatProbabilityRolls();
            if (!ValidateModuleSwitch(id, conditionAction, out reason, rolls: rolls)) return false;
            if (mutationVersion != expected) { reason = "条件回调已改变执行状态"; return false; }
            if (Current != null)
            {
                expected++;
                Stop("战斗模组切换");
                if (mutationVersion != expected) { reason = "结束回调已改变执行状态"; return false; }
                if (!ValidateModuleSwitch(id, conditionAction, out reason, rolls: rolls)) return false;
                if (mutationVersion != expected) { reason = "条件回调已改变执行状态"; return false; }
            }
            string oldModuleId = ActiveModuleId;
            ActiveModuleId = id;
            automaticEntryRolls?.Clear();
            OnComboModuleChanged(oldModuleId);
            completedActionId = null;
            mutationVersion++;
            RefreshContext();
            AddTrace(CombatTraceKind.ModuleChanged, null, null, 0, 0, "切换模组：" + target.displayName);
            reason = "战斗模组已切换";
            return true;
        }

        internal void ApplyFormChange(CombatFormChange change, string originId, string originName)
        {
            var instance = Current;
            string actionId = instance?.Definition.id;
            long requestId = instance?.RequestId ?? 0;
            string target = change.switchModule ? change.moduleId ?? "" : ActiveModuleId;
            if (!ValidateModuleSwitch(target, instance, out var reason, actionId, originId, requestId, allowBase: true))
            {
                Log(originName + "切换形态失败：" + reason);
                return;
            }
            if (Current != instance) return;

            if (change.locomotion || !string.IsNullOrWhiteSpace(change.weaponMountPath))
            {
                reason = ApplyFormPresentation != null
                    ? ApplyFormPresentation(change)
                    : "此执行环境未绑定角色移动和挂点";
                if (!string.IsNullOrEmpty(reason))
                {
                    Log(originName + "切换形态失败：" + reason);
                    return;
                }
            }

            if (target == ActiveModuleId) { Log(originName + "已切换形态"); return; }
            string oldModule = ActiveModuleId;
            ActiveModuleId = target;
            automaticEntryRolls?.Clear();
            OnComboModuleChanged(oldModule);
            ClearPreInputs(instance, "战斗模组已切换");
            completedActionId = null;
            mutationVersion++;
            RefreshContext();
            AddTrace(CombatTraceKind.ModuleChanged, actionId, originId, requestId,
                instance?.Serial ?? 0, "切换模组：" + ModuleName(target));
        }

        bool Evaluate(List<CombatCondition> conditions, CombatActionInstance conditionAction, out string reason,
            string actionId, string edgeId, long requestId, CombatProbabilityRolls rolls)
        {
            RefreshContext();
            var evaluation = new CombatConditionContext
            {
                Self = Context.Self, Target = Context.Target, UserData = Context.UserData, ProbabilityRolls = rolls,
                CurrentAction = conditionAction, InputTime = InputTime, Resource = Resource, ActiveModuleId = ActiveModuleId
            };
            bool allowed;
            long effectVersion = Effects.Version;
            long runnerVersion = mutationVersion;
            var selfSource = Context.Self; var contextTarget = Context.Target;
            var targetEffects = ResolveEffects(Context.Target);
            long targetVersion = targetEffects?.Version ?? 0;
            var owner = ReferenceEquals(opportunityAdmissionOwner, this) ? null : opportunityAdmissionOwner;
            long ownerVersion = owner?.mutationVersion ?? 0, ownerEffectsVersion = owner?.Effects.Version ?? 0;
            var ownerSelf = owner?.Context.Self; var ownerTarget = owner?.Context.Target;
            if (owner != null) { owner.conditionMutationAttempted = false; owner.evaluatingConditions++; }
            conditionMutationAttempted = false;
            evaluatingConditions++;
            try { allowed = CombatConditions.Evaluate(conditions, evaluation, predicates, out reason); }
            finally { evaluatingConditions--; if (owner != null) owner.evaluatingConditions--; }
            if (conditionMutationAttempted || Effects.Version != effectVersion || (targetEffects?.Version ?? 0) != targetVersion ||
                runnerVersion != mutationVersion || !ReferenceEquals(selfSource, Context.Self) || !ReferenceEquals(contextTarget, Context.Target) ||
                !ReferenceEquals(selfSource, evaluation.Self) || !ReferenceEquals(contextTarget, evaluation.Target) ||
                owner != null && (owner.conditionMutationAttempted || ownerVersion != owner.mutationVersion || ownerEffectsVersion != owner.Effects.Version ||
                    !ReferenceEquals(ownerSelf, owner.Context.Self) || !ReferenceEquals(ownerTarget, owner.Context.Target)))
            { reason = "条件判断不能修改战斗状态"; allowed = false; }
            if (!allowed) AddTrace(CombatTraceKind.ConditionFailed, actionId ?? conditionAction?.Definition.id, edgeId, requestId,
                conditionAction?.Serial ?? 0, "条件拒绝：" + reason);
            return allowed;
        }
        void RefreshContext()
        {
            Context.CurrentAction = Current;
            Context.InputTime = InputTime;
            Context.Resource = Resource;
            Context.ActiveModuleId = ActiveModuleId;
            if (Context.Self is CombatConditionValues values) values.SetAttribute("resource", Resource);
        }
        string ModuleName(string id) => modules.TryGetValue(id ?? "", out var module) ? module.displayName : "基础动作集";
        CombatActionRequestResult Reject(CombatActionRequest request, long id, ActionTransition edge, string reason, CombatInterruptWindow interrupt = null)
        {
            if (IsDiagnosticAbility(request.actionId)) LastAbilityFailure = reason;
            var result = new CombatActionRequestResult(id, 0, request.actionId, ActiveModuleId, request.source, CombatActionRequestState.Rejected, reason);
            Publish(result);
            AddTrace(CombatTraceKind.Rejected, request.actionId, interrupt?.id ?? edge?.id, id, 0, "拒绝：" + reason);
            return result;
        }
        void Publish(CombatActionRequestResult result) => RequestChanged?.Invoke(result);
        string AddTrace(CombatTraceKind kind, string actionId, string edgeId, long requestId, long instanceSerial,
            string reason, bool notify = true, string diagnosticAttempt = null,
            CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None, long inputSequence = 0)
        {
            if (admissionProbe > 0) return null;
            trace.Enqueue(new CombatExecutionTrace(InputTime, kind, actionId, edgeId, requestId, instanceSerial, reason));
            while (trace.Count > 200) trace.Dequeue();
            RecordDiagnostic(kind, actionId, edgeId, requestId, instanceSerial, reason, diagnosticAttempt, category: category, inputSequence: inputSequence);
            string message = EnqueueLog(reason);
            if (notify) Logged?.Invoke(message);
            return message;
        }
        public void Stop(string reason = "手动停止")
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            Finish(reason, false);
        }

        void Finish(string reason, bool completed)
        {
            var old = Current;
            if (old == null) return;
            ClearPreInputs(old, reason);
            Current = null;
            automaticEntryRolls?.Clear();
            mutationVersion++;
            completedActionId = completed ? old.Definition.id : null;
            foreach (var window in old.Definition.windows) States.Release(window.kind, WindowToken(old, window));
            old.activeWindows.Clear();
            buffPlayback.Remove(old);
            ReleasePresentation(old);
            OnComboActionFinished(old, completed);
            RefreshContext();
            string endedMessage = AddTrace(completed ? CombatTraceKind.Completed : CombatTraceKind.Cancelled, old.Definition.id, null,
                old.RequestId, old.Serial, (completed ? "结束：" : "取消：") + old.Definition.displayName + "，" + reason, false);
            Ended?.Invoke(old, reason);
            Publish(new CombatActionRequestResult(old.RequestId, old.Serial, old.Definition.id, old.ModuleId, old.Source,
                completed ? CombatActionRequestState.Completed : CombatActionRequestState.Cancelled, reason));
            Logged?.Invoke(endedMessage);
        }
        CombatWindow ResolveHitWindow(CombatActionInstance instance, CombatWindow source)
        {
            if (source.buffBranches == null || source.buffBranches.Count == 0) return source.requireBuffBranch ? null : source;
            if (instance.resolvedHitWindows.TryGetValue(source.id, out var resolved)) return resolved;
            var branch = SelectBuffBranch(source.buffBranches);
            resolved = branch != null ? source.ApplyBranch(branch) : source.requireBuffBranch ? null : source;
            instance.resolvedHitWindows.Add(source.id, resolved);
            if (branch != null && instance.activeWindows.Contains(source.id))
                States.Acquire(source.kind, WindowToken(instance, source), resolved);
            return resolved;
        }

        void SampleHitWindow(CombatActionInstance instance, CombatWindow window, float previous, float time)
        {
            var resolved = ResolveHitWindow(instance, window);
            if (resolved == null) return;
            if (window.requireBuffBranch && IsWindowActive(instance, window, time) && instance.activeWindows.Add(window.id))
                States.Acquire(window.kind, WindowToken(instance, window), resolved);
            BeginHitWindowSample(instance, window, previous, time);
            SampleHit?.Invoke(instance, resolved);
        }

        T SelectBuffBranch<T>(List<T> branches) where T : CombatBuffBranch
        {
            if (branches == null || branches.Count == 0) return null;
            RefreshContext();
            T selected = null;
            foreach (var branch in branches)
                if (branch?.enabled == true && (selected == null || branch.priority > selected.priority) && MatchesBuffBranch(branch))
                    selected = branch;
            return selected;
        }

        bool MatchesBuffBranch(CombatBuffBranch branch)
        {
            if (!Matches(branch.condition)) return false;
            if (branch.additionalConditions != null)
                foreach (var condition in branch.additionalConditions)
                    if (!Matches(condition)) return false;
            return true;

            bool Matches(CombatCondition condition) => CombatConditions.IsBuffCondition(condition) &&
                CombatConditions.Evaluate(condition, Context, null, out _);
        }

        public void Hitstop(float seconds)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (CombatValidation.Finite(seconds)) freezeRemaining = Mathf.Max(freezeRemaining, Mathf.Max(0, seconds));
        }

        float ConsumeHitstop(float realDelta)
        {
            float remainingAtStart = freezeRemaining;
            freezeRemaining = Mathf.Max(0, remainingAtStart - realDelta);
            return remainingAtStart;
        }

        void TickStep(float realDelta)
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (ticking || !CombatValidation.Finite(realDelta) || realDelta < 0) return;
            ticking = true;
            try
            {
                LastActionDelta = 0;
                MotionSampleDelta = 0;
                double previousInputTime = InputTime;
                InputTime += realDelta;
                AdvanceAbilityCooldownDiagnostics(previousInputTime);
                float responseFreeze = ResponseLockRemaining;
                AdvanceResponses(realDelta);
                Effects.Tick(realDelta);
                AdvanceOpportunities();
                TryStartPoiseBreakReaction();
                if (Effects.GetBase(CombatAttributeKeys.Health) <= 0)
                {
                    // A lethal hit can still apply hitstop. Let it expire and advance the animation fade.
                    LastActionDelta = Mathf.Max(0, realDelta - ConsumeHitstop(realDelta));
                    Stop("生命耗尽");
                    return;
                }
                Inputs.Advance(InputTime);
                AdvanceComboClock();
                if (Inputs.Records.Count > 0 && Inputs.Records[Inputs.Records.Count - 1].sequence > tracedInput)
                {
                    foreach (var record in Inputs.Records.ToArray())
                    {
                        if (record.sequence <= tracedInput) continue;
                        tracedInput = record.sequence;
                        AddTrace(CombatTraceKind.Input, Current?.Definition.id, null, 0, Current?.Serial ?? 0,
                            "输入 #" + record.sequence + "：" + record.key + "／" + GestureName(record.gesture) +
                            "，方向：" + DiagnosticDirectionName(record.direction) +
                            (record.modifiers.Count > 0 ? "，组合键：" + string.Join("、", record.modifiers) : ""), inputSequence: record.sequence);
                    }
                }
                RefreshContext();
                if (ActionInputEnabled && TryOpportunityInput()) return;
                // An Ended callback may replace a parried attack. Its regular action remains frozen for
                // the stun duration; authored reaction animations can continue while input is locked.
                if (Current != null && !Current.IsReaction) responseFreeze = Mathf.Max(responseFreeze, ResponseLockRemaining);
                else responseFreeze = 0;
                float actionFreeze = Mathf.Max(ConsumeHitstop(realDelta), responseFreeze);
                bool fullyFrozen = actionFreeze > 0 && realDelta <= actionFreeze;
                LastActionDelta = Mathf.Max(0, realDelta - actionFreeze);
                if (Current == null)
                {
                    if (ResponseLockRemaining <= 0 && ActionInputEnabled) TryEntry();
                    else RecordResponseLock(null);
                    return;
                }
                var instance = Current;
                BeginPreInputFrame(instance, previousInputTime, Mathf.Min(realDelta, actionFreeze));
                if (!AdvanceAction(instance, LastActionDelta, fullyFrozen)) return;
                UpdateHitWindowSettlement(instance);
                if (ResponseLockRemaining > 0)
                {
                    RecordResponseLock(Current);
                    if (Current == instance && instance.Time >= instance.Definition.duration && instance.Phase != CombatActionPhase.Sustain) Finish("自然结束", true);
                    return;
                }
                if (ActionInputEnabled)
                {
                    SampleInputBuffs(instance, InputTime);
                    if (Current != instance) return;
                    TryGetComboResume(out var comboEdge, out var comboRecord);
                    long comboCandidateVersion = mutationVersion;
                    if (TryActionCandidates(instance, comboEdge, comboRecord, comboCandidateVersion)) return;
                }
                else ClearPreInputs(instance, "战斗输入已禁用");
                if (Current == instance && instance.Time >= instance.Definition.duration && instance.Phase != CombatActionPhase.Sustain) Finish("自然结束", true);
            }
            finally { ticking = false; }
        }
        ActionTransition[] GetActiveEntries()
            => moduleEntries.TryGetValue(ActiveModuleId, out var module) ? module : baseEntries;

        void TryEntry()
        {
            var entries = GetActiveEntries();
            TryGetComboResume(out var comboEdge, out var comboRecord);
            long comboCandidateVersion = mutationVersion;
            int entryIndex = 0;
            bool hasCombo = comboEdge != null;
            while (entryIndex < entries.Length || hasCombo)
            {
                // Explicit entries win equal-priority ties, matching their original stable sort order.
                bool isCombo = hasCombo && (entryIndex == entries.Length || comboEdge.priority > entries[entryIndex].priority);
                var binding = isCombo ? comboEdge : entries[entryIndex++];
                if (isCombo) hasCombo = false;
                if (isCombo && mutationVersion != comboCandidateVersion) return;
                CombatInputHistory.Record idleRecord;
                if (isCombo) idleRecord = comboRecord;
                else if (!MatchInput(binding, InputTime, null, out idleRecord)) continue;
                AddTrace(CombatTraceKind.Candidate, binding.targetId, binding.id, 0, 0,
                    "候选入口：" + binding.displayName + DiagnosticInputLabel(idleRecord),
                    diagnosticAttempt: DiagnosticAttemptKey(binding, idleRecord, null), inputSequence: idleRecord?.sequence ?? 0);
                if (Current != null) return;
                if (isCombo && mutationVersion != comboCandidateVersion) return;
                var result = RequestInternal(new CombatActionRequest
                {
                    actionId = binding.targetId, targetModuleId = binding.targetModuleId, source = CombatActionRequestSource.Input,
                    priority = binding.priority, blendSeconds = binding.blendSeconds, blendCurve = binding.blendCurve, targetStart = binding.targetStart
                }, binding, inputRecord: idleRecord);
                if (result.Accepted) { Inputs.Consume(idleRecord); return; }
                if (Current != null) return;
            }
        }
        static string GestureName(InputGesture gesture)
        {
            switch (gesture)
            {
                case InputGesture.Tap: return "短按";
                case InputGesture.Hold: return "长按候选";
                case InputGesture.Release: return "松开";
                case InputGesture.Automatic: return CombatText.AutomaticTransitionName;
                default: return "按下";
            }
        }
        static long WindowToken(CombatActionInstance instance, CombatWindow window) => (instance.Serial << 32) | (uint)instance.Definition.windows.IndexOf(window);
        static bool IsWindowActive(CombatActionInstance instance, CombatWindow window, float time)
        {
            var sustain = instance.Definition.sustain;
            if (sustain?.enabled == true && instance.Phase == CombatActionPhase.Sustain)
            {
                if (window.end <= sustain.start) return false;
                if (window.start <= sustain.start && window.end >= sustain.end) return true;
            }
            return time >= window.start && time < window.end;
        }

        void SynchronizeWindows(CombatActionInstance instance, float time)
        {
            SampleBuffs(instance, time, time);
            if (Current != instance) return;
            foreach (var window in instance.Definition.windows)
            {
                bool active = IsWindowActive(instance, window, time);
                var currentWindow = window;
                if (window.kind == CombatWindowKind.Hit)
                {
                    // Resolve on the first hit sample, after Buff cues and input at this time have been applied.
                    if (instance.resolvedHitWindows.TryGetValue(window.id, out var resolved))
                    {
                        currentWindow = resolved;
                        active = active && resolved != null;
                    }
                    else if (window.requireBuffBranch) active = false;
                }
                if (active && instance.activeWindows.Add(window.id)) States.Acquire(window.kind, WindowToken(instance, window), currentWindow);
                if (!active && instance.activeWindows.Remove(window.id)) States.Release(window.kind, WindowToken(instance, window));
            }
        }
        public void Log(string text)
            => Log(text, CombatRuntimeTopic.Attack);
        void Log(string text, CombatRuntimeTopic topic)
        {
            string message = EnqueueLog(text);
            RecordDiagnostic(CombatTraceKind.Diagnostic, Current?.Definition.id, null, Current?.RequestId ?? 0, Current?.Serial ?? 0, text,
                topic: topic, severityOverride: topic == CombatRuntimeTopic.Buff ? (CombatRuntimeDiagnosticSeverity?)CombatRuntimeDiagnosticSeverity.Warning : null);
            Logged?.Invoke(message);
        }
        string EnqueueLog(string text)
        {
            string message = InputTime.ToString("F3") + "秒｜" + text;
            logs.Enqueue(message);
            while (logs.Count > 200) logs.Dequeue();
            return message;
        }
    }
}
