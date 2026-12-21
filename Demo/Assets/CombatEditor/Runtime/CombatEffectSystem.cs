using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace CombatEditor
{
    public sealed class CombatEffectSnapshot
    {
        public long Handle { get; }
        public string EffectId { get; }
        public string DisplayName { get; }
        public object Owner { get; }
        public int Stacks { get; }
        public float Remaining { get; }
        public CombatEffectDurationMode DurationMode { get; }
        public IReadOnlyList<string> GrantedTags { get; }
        internal CombatEffectSnapshot(long handle, CombatEffectDefinition definition, object owner, int stacks, float remaining)
        {
            Handle = handle; EffectId = definition.id; DisplayName = definition.displayName;
            Owner = owner; Stacks = stacks; Remaining = remaining;
            DurationMode = remaining < 0 ? CombatEffectDurationMode.Infinite : CombatEffectDurationMode.Duration;
            GrantedTags = new ReadOnlyCollection<string>(new List<string>(definition.grantedTags));
        }
    }

    public sealed class CombatAbilitySystemSnapshot
    {
        public double Time { get; }
        public IReadOnlyDictionary<string, float> Attributes { get; }
        public IReadOnlyDictionary<string, float> BaseAttributes { get; }
        public IReadOnlyList<string> Tags { get; }
        public IReadOnlyList<CombatEffectSnapshot> Effects { get; }
        internal CombatAbilitySystemSnapshot(double time, Dictionary<string, float> attributes,
            Dictionary<string, float> bases, List<string> tags, List<CombatEffectSnapshot> effects)
        {
            Time = time;
            Attributes = new ReadOnlyDictionary<string, float>(attributes);
            BaseAttributes = new ReadOnlyDictionary<string, float>(bases);
            Tags = new ReadOnlyCollection<string>(tags);
            Effects = new ReadOnlyCollection<CombatEffectSnapshot>(effects);
        }
    }

    /// <summary>Owns attributes, tag leases and snapshotted effects without scene or global-time dependencies.</summary>
    public sealed partial class CombatEffectSystem : ICombatConditionSource
    {
        sealed class ActiveEffect
        {
            public long handle;
            public CombatEffectDefinition definition;
            public object owner;
            public ICombatConditionSource source;
            public StateRuleOrigin origin;
            public int stacks;
            public double expiresAt;
            public double firstPeriodAt;
            public long periodsExecuted;
            public double NextPeriod => definition.periodicModifiers.Count == 0
                ? double.PositiveInfinity : firstPeriodAt + periodsExecuted * (double)definition.period;
        }

        sealed class OwnerComparer : IEqualityComparer<object>
        {
            public static readonly OwnerComparer Instance = new OwnerComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }

        readonly Dictionary<string, CombatAttributeDefinition> attributes = new Dictionary<string, CombatAttributeDefinition>(StringComparer.Ordinal);
        readonly Dictionary<string, float> bases = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly Dictionary<string, CombatEffectDefinition> definitions = new Dictionary<string, CombatEffectDefinition>(StringComparer.Ordinal);
        readonly List<ActiveEffect> active = new List<ActiveEffect>();
        readonly List<ActiveEffect> eventEffects = new List<ActiveEffect>();
        readonly List<ActiveEffect> removalEffects = new List<ActiveEffect>();
        readonly Dictionary<string, HashSet<object>> tagOwners = new Dictionary<string, HashSet<object>>(StringComparer.Ordinal);
        readonly object anonymousOwner = new object();
        long nextHandle;
        bool checkingRemovals;
        readonly float poiseRecoveryDelay;
        double spentPoise, poiseRecoveryAt;
        internal float MaximumPoise => TryGetAttribute(CombatAttributeKeys.MaximumPoise, out float value) ? value : 0;
        internal bool RecoveringPoise => poiseRecoveryAt > 0;
        internal float PoiseRecoveryRemaining => (float)Math.Max(0, poiseRecoveryAt - Time);
        float CurrentPoise => RecoveringPoise ? 0 : (float)Math.Max(0, MaximumPoise - spentPoise);
        public double Time { get; private set; }
        public long Version { get; private set; }
        internal bool SimulationHealthLocked { get; set; }
        public int ActiveEffectCount => active.Count;
        public CombatRuntimeRecordBuffer RuntimeDiagnostics { get; } = new CombatRuntimeRecordBuffer();
        public bool HasEffect(string effectId)
        {
            if (string.IsNullOrWhiteSpace(effectId)) return false;
            foreach (var effect in active) if (effect.definition.id == effectId) return true;
            return false;
        }
        public long GetEffectStacks(string effectId)
        {
            long stacks = 0;
            foreach (var effect in active)
                if (effect.definition.id == effectId) stacks += effect.stacks;
            return stacks;
        }

        public CombatAbilitySystemSnapshot Snapshot => GetSnapshot();

        public CombatEffectSystem(CombatAbilityLibrary library) : this(library, null, null) { }

        internal CombatEffectSystem(CombatAbilityLibrary library, float? initialHealth, float? initialPoise, float poiseRecoveryDelay = 0)
        {
            var errors = CombatAbilityValidation.Validate(library);
            if (errors.Count > 0) throw new ArgumentException(string.Join("\n", errors), nameof(library));
            this.poiseRecoveryDelay = poiseRecoveryDelay;
            foreach (var definition in library.AttributeDefinitions) attributes.Add(definition.id, definition.Copy());
            foreach (var definition in library.effects) definitions.Add(definition.id, definition.Copy());
            foreach (var definition in attributes.Values)
                if (definition.id != CombatAttributeKeys.CurrentPoise)
                    bases.Add(definition.id, Clamp(definition.defaultValue, definition));
            if (initialHealth.HasValue && CombatValidation.Finite(initialHealth.Value))
                bases[CombatAttributeKeys.Health] = Clamp(initialHealth.Value, attributes[CombatAttributeKeys.Health]);
            if (initialPoise.HasValue && attributes.TryGetValue(CombatAttributeKeys.MaximumPoise, out var poise))
                bases[CombatAttributeKeys.MaximumPoise] = Clamp(initialPoise.Value, poise);
            InitializeStateRules(library);
        }

        public float GetBase(string attributeId) => attributeId == CombatAttributeKeys.CurrentPoise ? CurrentPoise :
            attributeId != null && bases.TryGetValue(attributeId, out var value) ? value : 0;
        public string GetAttributeDisplayName(string attributeId)
            => attributeId != null && attributes.TryGetValue(attributeId, out var definition) ? definition.displayName : attributeId ?? "未指定属性";

        public bool SetBase(string attributeId, float value) => SetBase(attributeId, value, false);

        internal bool SetSimulationHealth(float value) => SetBase(CombatAttributeKeys.Health, value, true);

        bool SetBase(string attributeId, float value, bool ignoreHealthLock)
        {
            if (!CombatValidation.Finite(value) || attributeId == null || !attributes.TryGetValue(attributeId, out var definition)) return false;
            if (WriteBaseChange(definition, value, "基础属性设置", ignoreHealthLock))
            { Version++; ReconcileRemovals(); }
            return true;
        }

        public bool TryGetAttribute(string key, out float value)
        {
            value = 0;
            if (key == null || !attributes.TryGetValue(key, out var definition)) return false;
            if (key == CombatAttributeKeys.CurrentPoise) { value = CurrentPoise; return true; }
            double addition = 0, multiplication = 1;
            double? replacement = null;
            // Stacking is per owner. Modifiers are recomputed from base values to avoid undo drift.
            foreach (var effect in active)
                foreach (var modifier in effect.definition.modifiers)
                {
                    if (modifier.attributeId != key) continue;
                    switch (modifier.operation)
                    {
                        case CombatAttributeOperation.Add: addition += (double)modifier.magnitude * effect.stacks; break;
                        case CombatAttributeOperation.Multiply: multiplication *= Math.Pow(modifier.magnitude, effect.stacks); break;
                        case CombatAttributeOperation.Override: replacement = modifier.magnitude; break;
                    }
                }
            double calculated = replacement ?? ((double)bases[key] + addition) * multiplication;
            value = Clamp(calculated, definition);
            return true;
        }

        public bool HasTag(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            if (tagOwners.TryGetValue(key, out var owners) && owners.Count > 0) return true;
            return active.Exists(effect => effect.definition.grantedTags.Contains(key));
        }

        /// <summary>Manual tags are leased per owner; releasing one owner preserves all other grants.</summary>
        public bool SetOwnedTag(string key, object owner, bool present = true)
        {
            if (string.IsNullOrWhiteSpace(key)) return false;
            owner = owner ?? anonymousOwner;
            bool changed;
            if (present)
            {
                if (!tagOwners.TryGetValue(key, out var owners))
                    tagOwners.Add(key, owners = new HashSet<object>(OwnerComparer.Instance));
                changed = owners.Add(owner);
            }
            else changed = tagOwners.TryGetValue(key, out var existingOwners) && existingOwners.Remove(owner);
            if (changed)
            {
                if (RuntimeDiagnostics.Enabled)
                    RecordInformation("标签「" + key + "」" + (present ? "新增持有者" : "释放持有者"),
                        "标签标识：" + key + "　持有者：" + OwnerLabel(owner) + "　当前有效：" + (HasTag(key) ? "是" : "否"),
                        CombatRuntimeDiagnosticCategory.Tag);
                Version++; ReconcileRemovals();
            }
            return changed;
        }

        public long Apply(string effectId, object owner, out string reason) => Apply(effectId, owner, 0, null, out reason);

        public bool TryGetEffectDefinition(string id, out CombatEffectDefinition definition)
        {
            definition = null;
            if (id == null || !definitions.TryGetValue(id, out var stored)) return false;
            definition = stored.Copy(); return true;
        }

        /// <param name="durationOverride">Zero uses the definition; minus one holds an effect until explicit removal.</param>
        public long Apply(string effectId, object owner, float durationOverride, ICombatConditionSource source, out string reason)
            => Apply(effectId, owner, durationOverride, source, 1, out reason);

        public long Apply(string effectId, object owner, float durationOverride, ICombatConditionSource source, int stackCount, out string reason)
        {
            reason = "";
            if (effectId == null || !definitions.TryGetValue(effectId, out var definition))
            { reason = "状态效果不存在：" + effectId; RecordRejected(effectId, reason); return 0; }
            return ApplyDefinition(definition, owner, durationOverride, source, stackCount, out reason);
        }

        /// <summary>Applies the source's effect snapshot without registering it in the recipient's library.</summary>
        public long Apply(CombatEffectDefinition definition, object owner, float durationOverride,
            ICombatConditionSource source, out string reason)
            => Apply(definition, owner, durationOverride, source, 1, out reason);

        public long Apply(CombatEffectDefinition definition, object owner, float durationOverride,
            ICombatConditionSource source, int stackCount, out string reason)
        {
            reason = "";
            var snapshot = definition?.Copy();
            var errors = CombatAbilityValidation.ValidateEffectDefinition(snapshot, attributes.Keys);
            if (errors.Count > 0) { reason = string.Join("；", errors); RecordRejected(snapshot?.id, reason); return 0; }
            return ApplyDefinition(snapshot, owner, durationOverride, source, stackCount, out reason);
        }

        long ApplyDefinition(CombatEffectDefinition definition, object owner, float durationOverride,
            ICombatConditionSource source, int stackCount, out string reason)
        {
            using (DeferStateRules(ResolveAppliedStateRuleOrigin(source)))
                return ApplyDefinitionCore(definition, owner, durationOverride, source, stackCount, out reason);
        }

        long ApplyDefinitionCore(CombatEffectDefinition definition, object owner, float durationOverride,
            ICombatConditionSource source, int stackCount, out string reason)
        {
            reason = "";
            if (!CombatValidation.Finite(durationOverride) || durationOverride < 0 && durationOverride != -1)
            { reason = "状态效果持续时间无效"; RecordRejected(definition.id, reason); return 0; }
            if (definition.durationMode == CombatEffectDurationMode.Instant)
            {
                if (durationOverride == -1) { reason = "瞬时效果不能在动作区间内持有"; RecordRejected(definition.id, reason); return 0; }
                if (durationOverride > 0) { reason = "瞬时效果不支持覆盖持续时间"; RecordRejected(definition.id, reason); return 0; }
                long instantHandle = ++nextHandle;
                RecordEffect("瞬时生效", definition, instantHandle, 1, owner, source);
                ApplyToBase(definition.modifiers, 1, definition, false);
                ReconcileRemovals();
                ApplyBuffForm(definition);
                return instantHandle;
            }
            double lifetime = durationOverride == -1 || durationOverride == 0 && definition.durationMode == CombatEffectDurationMode.Infinite
                ? double.PositiveInfinity : durationOverride > 0 ? durationOverride : definition.duration;
            if (lifetime <= 0 || double.IsNaN(lifetime)) { reason = "状态效果持续时间必须大于零"; RecordRejected(definition.id, reason); return 0; }
            int addedStacks = Math.Max(1, stackCount);
            owner = owner ?? anonymousOwner;
            var previous = active.Find(effect => effect.definition.id == definition.id && ReferenceEquals(effect.owner, owner));
            if (previous != null)
            {
                switch (definition.stackPolicy)
                {
                    case CombatEffectStackPolicy.Ignore:
                        RecordEffect("重复施加已忽略（保持原层数与剩余时间）", previous); return previous.handle;
                    case CombatEffectStackPolicy.Refresh:
                        var beforeRefresh = CaptureDiagnosticState();
                        previous.definition = definition; previous.source = source;
                        previous.origin = ResolveAppliedStateRuleOrigin(source);
                        previous.stacks = Math.Min(definition.maxStacks, previous.stacks);
                        previous.expiresAt = Time + lifetime;
                        if (beforeRefresh != null) RecordDiagnosticChanges(beforeRefresh, "Buff「" + definition.displayName + "」刷新");
                        RecordEffect("刷新", previous);
                        Version++; ReconcileRemovals();
                        ApplyBuffForm(definition);
                        return previous.handle;
                    case CombatEffectStackPolicy.Stack:
                        var beforeStack = CaptureDiagnosticState();
                        previous.definition = definition; previous.source = source;
                        previous.origin = ResolveAppliedStateRuleOrigin(source);
                        previous.stacks = (int)Math.Min(definition.maxStacks, (long)previous.stacks + addedStacks);
                        previous.expiresAt = Time + lifetime;
                        if (beforeStack != null) RecordDiagnosticChanges(beforeStack, "Buff「" + definition.displayName + "」叠层并刷新");
                        RecordEffect("叠层并刷新", previous);
                        Version++; ReconcileRemovals();
                        ApplyBuffForm(definition);
                        return previous.handle;
                    case CombatEffectStackPolicy.Replace:
                        var beforeReplace = CaptureDiagnosticState();
                        active.Remove(previous);
                        if (beforeReplace != null) RecordDiagnosticChanges(beforeReplace, "Buff「" + previous.definition.displayName + "」被新效果替换");
                        RecordEffect("被新效果替换", previous); Version++; break;
                }
            }
            var effect = new ActiveEffect
            {
                handle = ++nextHandle, definition = definition, owner = owner, source = source,
                origin = ResolveAppliedStateRuleOrigin(source),
                stacks = Math.Min(definition.maxStacks, addedStacks),
                expiresAt = Time + lifetime, firstPeriodAt = Time + definition.period
            };
            var beforeApply = CaptureDiagnosticState();
            active.Add(effect);
            if (beforeApply != null) RecordDiagnosticChanges(beforeApply, "Buff「" + definition.displayName + "」施加");
            RecordEffect("施加", effect); Version++; ReconcileRemovals();
            ApplyBuffForm(definition);
            return effect.handle;
        }

        void ApplyBuffForm(CombatEffectDefinition definition)
        {
            if (definition.formChange?.enabled == true)
                ActionRunner?.ApplyFormChange(definition.formChange, definition.id, definition.displayName);
        }

        public bool Remove(long handle)
        {
            int index = active.FindIndex(effect => effect.handle == handle);
            if (index < 0) return false;
            var before = CaptureDiagnosticState();
            var effect = active[index]; active.RemoveAt(index);
            if (before != null) RecordDiagnosticChanges(before, "Buff「" + effect.definition.displayName + "」主动移除");
            RecordEffect("主动移除", effect);
            Version++; ReconcileRemovals(); return true;
        }

        public int RemoveEffects(string effectId)
        {
            return string.IsNullOrWhiteSpace(effectId) ? 0 : RemoveMatchingEffects(effect => effect.definition.id == effectId, "主动移除");
        }

        public int ReduceEffectStacks(string effectId, int stackCount)
        {
            if (stackCount <= 0 || !HasEffect(effectId)) return 0;
            var before = CaptureDiagnosticState();
            int remaining = stackCount;
            // Active effects are stored in application order, so older instances are reduced first.
            active.RemoveAll(effect =>
            {
                if (remaining == 0 || effect.definition.id != effectId) return false;
                int removed = Math.Min(remaining, effect.stacks);
                effect.stacks -= removed;
                remaining -= removed;
                if (RuntimeDiagnostics.Enabled)
                    RecordEffect("减少 " + removed + " 层，剩余", effect);
                return effect.stacks == 0;
            });
            if (before != null) RecordDiagnosticChanges(before, "Buff 减少层数");
            Version++;
            ReconcileRemovals();
            return stackCount - remaining;
        }

        internal void ClearEffectsOnConfirmedHit() => RemoveMatchingEffects(effect => effect.definition.clearOnConfirmedHit, "受击移除");

        int RemoveMatchingEffects(Predicate<ActiveEffect> matches, string reason)
        {
            if (!active.Exists(matches)) return 0;
            var before = CaptureDiagnosticState();
            int removed = active.RemoveAll(effect =>
            {
                if (!matches(effect)) return false;
                RecordEffect(reason, effect);
                return true;
            });
            if (before != null) RecordDiagnosticChanges(before, reason);
            Version++;
            ReconcileRemovals();
            return removed;
        }

        public int ReleaseOwner(object owner)
        {
            owner = owner ?? anonymousOwner;
            var before = CaptureDiagnosticState();
            int count = active.RemoveAll(effect =>
            {
                if (!ReferenceEquals(effect.owner, owner)) return false;
                RecordEffect("持有者释放", effect); return true;
            });
            foreach (var pair in tagOwners)
                if (pair.Value.Remove(owner))
                {
                    count++;
                    if (RuntimeDiagnostics.Enabled)
                        RecordInformation("标签「" + pair.Key + "」释放持有者", "标签标识：" + pair.Key + "　持有者：" + OwnerLabel(owner) +
                            "　当前有效：" + (HasTag(pair.Key) ? "是" : "否"),
                            CombatRuntimeDiagnosticCategory.Tag);
                }
            if (before != null) RecordDiagnosticChanges(before, "持有者释放");
            if (count > 0) { Version++; ReconcileRemovals(); }
            return count;
        }

        /// <summary>Fees use base balances, including the live balance for current poise.</summary>
        public bool CanSpend(IReadOnlyList<CombatAbilityCost> costs, out string reason)
            => CollectCosts(costs, out _, out reason);

        public bool TrySpend(IReadOnlyList<CombatAbilityCost> costs, out string reason)
        {
            if (!CollectCosts(costs, out var totals, out reason)) return false;
            // Settle the balance before any fee that changes its cap.
            bool changed = totals.TryGetValue(CombatAttributeKeys.CurrentPoise, out double poiseCost) &&
                WriteBaseChange(attributes[CombatAttributeKeys.CurrentPoise], CurrentPoise - poiseCost, "技能消耗");
            foreach (var pair in totals)
            {
                if (pair.Key == CombatAttributeKeys.CurrentPoise) continue;
                changed |= WriteBaseChange(attributes[pair.Key], (double)GetBase(pair.Key) - pair.Value, "技能消耗");
            }
            if (changed) { Version++; ReconcileRemovals(); }
            return true;
        }

        bool CollectCosts(IReadOnlyList<CombatAbilityCost> costs, out Dictionary<string, double> totals, out string reason)
        {
            totals = new Dictionary<string, double>(StringComparer.Ordinal); reason = "";
            if (costs == null) { reason = "技能消耗列表不能为空"; return false; }
            foreach (var cost in costs)
            {
                if (cost == null || string.IsNullOrWhiteSpace(cost.attributeId) || !CombatValidation.Finite(cost.amount) || cost.amount < 0)
                { reason = "技能消耗配置无效"; return false; }
                if (!attributes.ContainsKey(cost.attributeId)) { reason = "消耗属性不存在：" + cost.attributeId; return false; }
                totals.TryGetValue(cost.attributeId, out var total); totals[cost.attributeId] = total + cost.amount;
            }
            foreach (var pair in totals)
                if ((double)GetBase(pair.Key) - pair.Value < attributes[pair.Key].minimum)
                { reason = "属性余额不足：" + attributes[pair.Key].displayName; return false; }
            return true;
        }

        public void Tick(float delta)
        {
            if (!CombatValidation.Finite(delta) || delta < 0) return;
            if (checkingStateRules)
            {
                if (RuntimeDiagnostics.Enabled) RuntimeDiagnostics.Record(Time, CombatRuntimeDiagnosticSeverity.Warning,
                    "状态规则通知中不能推进状态时钟", "请在通知结束后推进状态系统，避免递归执行或时钟倒退。");
                return;
            }
            double destination = Time + delta;
            ReleaseInitialStateRules();
            ReconcileRemovals();
            while (true)
            {
                double next = NextStateRuleTime();
                if (RecoveringPoise) next = Math.Min(next, poiseRecoveryAt);
                foreach (var effect in active) next = Math.Min(next, Math.Min(effect.expiresAt, effect.NextPeriod));
                if (double.IsPositiveInfinity(next) || !Due(next, destination)) break;
                double eventTime = Math.Min(next, destination);
                if (eventTime > Time) { Time = eventTime; Version++; }
                if (RecoveringPoise && Due(poiseRecoveryAt, eventTime)) ResetPoise();
                // Periods at the exact expiration instant execute before expiry. Every due event is
                // processed chronologically, so one long tick matches many short ticks.
                eventEffects.Clear(); eventEffects.AddRange(active);
                for (int eventIndex = 0; eventIndex < eventEffects.Count; eventIndex++)
                {
                    var effect = eventEffects[eventIndex];
                    if (!active.Contains(effect) || !Due(effect.NextPeriod, eventTime) || !Due(effect.NextPeriod, effect.expiresAt)) continue;
                    effect.periodsExecuted++; Version++;
                    if (RuntimeDiagnostics.Enabled) RecordEffect("周期执行（第 " + effect.periodsExecuted + " 次）", effect);
                    using (DeferStateRules(effect.origin))
                    {
                        ApplyToBase(effect.definition.periodicModifiers, effect.stacks, effect.definition, true);
                        ReconcileRemovals();
                    }
                }
                eventEffects.Clear();
                var beforeExpiry = CaptureDiagnosticState();
                var expired = RuntimeDiagnostics.Enabled ? active.Where(effect => Due(effect.expiresAt, eventTime)).ToList() : null;
                int removed = active.RemoveAll(effect => Due(effect.expiresAt, eventTime));
                if (beforeExpiry != null) RecordDiagnosticChanges(beforeExpiry, "Buff 到期失效");
                if (expired != null) foreach (var effect in expired) RecordEffect("到期失效", effect);
                if (removed > 0) { Version++; ReconcileRemovals(); }
                ReconcileStateRules();
            }
            if (Time != destination) { Time = destination; Version++; }
            ReconcileStateRules();
        }

        public void Clear()
        {
            if (active.Count == 0 && tagOwners.Values.All(owners => owners.Count == 0))
            { ResetStateRuleEdges(); return; }
            var before = CaptureDiagnosticState();
            if (RuntimeDiagnostics.Enabled)
            {
                foreach (var effect in active) RecordEffect("清空移除", effect);
                foreach (var pair in tagOwners)
                    if (pair.Value.Count > 0) RecordInformation("标签「" + pair.Key + "」清空持有者", "标签标识：" + pair.Key,
                        CombatRuntimeDiagnosticCategory.Tag);
            }
            active.Clear(); tagOwners.Clear(); eventEffects.Clear(); removalEffects.Clear(); Version++;
            if (before != null) RecordDiagnosticChanges(before, "状态系统清空");
            ResetStateRuleEdges();
        }

        public CombatAbilitySystemSnapshot GetSnapshot()
        {
            var state = ReadCurrentState();
            var effects = active.ConvertAll(effect => new CombatEffectSnapshot(effect.handle, effect.definition,
                ReferenceEquals(effect.owner, anonymousOwner) ? null : effect.owner, effect.stacks,
                double.IsPositiveInfinity(effect.expiresAt) ? -1 : (float)Math.Max(0, effect.expiresAt - Time)));
            var baseValues = new Dictionary<string, float>(bases, StringComparer.Ordinal);
            baseValues[CombatAttributeKeys.CurrentPoise] = state.attributes[CombatAttributeKeys.CurrentPoise];
            return new CombatAbilitySystemSnapshot(Time, state.attributes, baseValues,
                state.tags.OrderBy(tag => tag, StringComparer.Ordinal).ToList(), effects);
        }

        void ApplyToBase(List<CombatAttributeModifier> modifiers, int stacks, CombatEffectDefinition cause, bool periodic)
        {
            bool changed = false;
            // Instant and periodic modifiers use authored order and clamp each resulting base value.
            foreach (var modifier in modifiers)
            {
                double current = GetBase(modifier.attributeId), result;
                switch (modifier.operation)
                {
                    case CombatAttributeOperation.Add: result = current + (double)modifier.magnitude * stacks; break;
                    case CombatAttributeOperation.Multiply: result = current * Math.Pow(modifier.magnitude, stacks); break;
                    default: result = modifier.magnitude; break;
                }
                changed |= WriteBaseChange(attributes[modifier.attributeId], result,
                    RuntimeDiagnostics.Enabled ? (periodic ? "周期" : "瞬时") + " Buff「" + cause.displayName + "」" : null);
            }
            if (changed) Version++;
        }

        void ReconcileRemovals()
        {
            if (checkingRemovals) return;
            CheckPoiseCapBreak();
            if (!active.Exists(effect => effect.definition.removalConditions.Count > 0))
            { ReconcileStateRules(); return; }
            checkingRemovals = true;
            try
            {
                bool removed;
                do
                {
                    removed = false;
                    removalEffects.Clear(); removalEffects.AddRange(active);
                    foreach (var effect in removalEffects)
                    {
                        if (effect.definition.removalConditions.Count == 0) continue;
                        var context = new CombatConditionContext(effect.source, this, GetBase(CombatAttributeKeys.Resource));
                        if (!CombatConditions.Evaluate(effect.definition.removalConditions, context, null, out _)) continue;
                        var before = CaptureDiagnosticState();
                        active.Remove(effect);
                        if (before != null) RecordDiagnosticChanges(before, "Buff「" + effect.definition.displayName + "」移除条件成立");
                        RecordEffect("移除条件成立，已失效", effect); Version++; removed = true;
                    }
                } while (removed);
            }
            finally { removalEffects.Clear(); checkingRemovals = false; }
            CheckPoiseCapBreak();
            ReconcileStateRules();
        }

        void RecordRejected(string id, string reason)
        {
            if (!RuntimeDiagnostics.Enabled) return;
            RuntimeDiagnostics.Record(Time, CombatRuntimeDiagnosticSeverity.Warning,
                "Buff「" + (id ?? "未指定") + "」施加失败：" + reason, "Buff 标识：" + (id ?? "无"));
        }

        void RecordInformation(string message, string detail = "", CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None)
        {
            if (RuntimeDiagnostics.Enabled) RuntimeDiagnostics.Record(Time, CombatRuntimeDiagnosticSeverity.Information, message, detail, category);
        }

        void RecordAttribute(string key, float previous, float value, string cause)
        {
            if (!RuntimeDiagnostics.Enabled) return;
            string name = attributes.TryGetValue(key, out var definition) ? definition.displayName : key;
            RecordInformation("属性「" + name + "」：" + previous.ToString("G6") + " → " + value.ToString("G6") + "（" + cause + "）",
                "属性标识：" + key + "　记录值：基础值" +
                (TryGetAttribute(key, out float effective) ? "　当前有效值：" + effective.ToString("G6") : ""),
                CombatRuntimeDiagnosticCategory.Attribute);
        }

        sealed class DiagnosticState
        {
            internal Dictionary<string, float> attributes;
            internal HashSet<string> tags;
        }

        DiagnosticState CaptureDiagnosticState() => RuntimeDiagnostics.Enabled ? ReadCurrentState() : null;

        DiagnosticState ReadCurrentState()
        {
            var values = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var key in attributes.Keys) { TryGetAttribute(key, out float value); values[key] = value; }
            var tags = new HashSet<string>(tagOwners.Where(pair => pair.Value.Count > 0).Select(pair => pair.Key), StringComparer.Ordinal);
            foreach (var effect in active) tags.UnionWith(effect.definition.grantedTags);
            return new DiagnosticState { attributes = values, tags = tags };
        }

        void RecordDiagnosticChanges(DiagnosticState before, string cause)
        {
            if (before == null || !RuntimeDiagnostics.Enabled) return;
            var after = CaptureDiagnosticState();
            foreach (var pair in after.attributes)
                if (!before.attributes.TryGetValue(pair.Key, out float previous) || previous != pair.Value)
                    RecordInformation("有效属性「" + GetAttributeDisplayName(pair.Key) + "」：" + previous.ToString("G6") + " → " + pair.Value.ToString("G6"),
                        "属性标识：" + pair.Key + "　记录值：当前有效值\n原因：" + cause, CombatRuntimeDiagnosticCategory.Attribute);
            foreach (var tag in after.tags.Where(tag => !before.tags.Contains(tag)).OrderBy(tag => tag, StringComparer.Ordinal))
                RecordInformation("有效标签「" + tag + "」已获得", "标签标识：" + tag + "\n原因：" + cause, CombatRuntimeDiagnosticCategory.Tag);
            foreach (var tag in before.tags.Where(tag => !after.tags.Contains(tag)).OrderBy(tag => tag, StringComparer.Ordinal))
                RecordInformation("有效标签「" + tag + "」已失去", "标签标识：" + tag + "\n原因：" + cause, CombatRuntimeDiagnosticCategory.Tag);
        }

        void RecordEffect(string operation, ActiveEffect effect)
            => RecordEffect(operation, effect.definition, effect.handle, effect.stacks, effect.owner, effect.source, effect.expiresAt);

        void RecordEffect(string operation, CombatEffectDefinition definition, long handle, int stacks,
            object owner, ICombatConditionSource source, double expiresAt = double.NaN)
        {
            if (!RuntimeDiagnostics.Enabled) return;
            string duration = double.IsNaN(expiresAt) ? "瞬时" : double.IsPositiveInfinity(expiresAt)
                ? "持续持有" : "剩余 " + Math.Max(0, expiresAt - Time).ToString("F3") + " 秒";
            string detail = "Buff 标识：" + definition.id + "　实例编号：" + handle + "　层数：" + stacks +
                "　持有者：" + OwnerLabel(owner) + "　来源：" + OwnerLabel(source) +
                "\n授予标签：" + (definition.grantedTags.Count == 0 ? "无" : string.Join("、", definition.grantedTags)) +
                "\n属性修正：" + (definition.modifiers.Count == 0 ? "无" : string.Join("、", definition.modifiers.Select(ModifierLabel))) +
                "\n周期修正：" + (definition.periodicModifiers.Count == 0 ? "无" : string.Join("、", definition.periodicModifiers.Select(ModifierLabel)));
            RecordInformation("Buff「" + definition.displayName + "」" + operation + " · " + stacks + " 层 · " + duration, detail);
        }

        static string ModifierLabel(CombatAttributeModifier modifier)
            => modifier.attributeId + " " + (modifier.operation == CombatAttributeOperation.Add ? "增加 " :
                modifier.operation == CombatAttributeOperation.Multiply ? "乘以 " : "设为 ") + modifier.magnitude.ToString("G6");

        string OwnerLabel(object owner)
        {
            if (owner == null || ReferenceEquals(owner, anonymousOwner)) return "未指定";
            if (owner is CombatActionInstance action) return "动作「" + (action.Definition?.displayName ?? "未指定动作") + "」#" + action.Serial;
            if (owner is CombatEffectSystem effectSystem) return ReferenceEquals(effectSystem, this) ? "自身状态系统" : "其他角色状态系统";
            if (owner is UnityEngine.Object unityObject) return unityObject ? unityObject.name : "已销毁对象";
            return "外部持有者 #" + RuntimeHelpers.GetHashCode(owner);
        }

        bool WriteBaseChange(CombatAttributeDefinition definition, double requested, string cause, bool ignoreHealthLock = false)
        {
            string id = definition.id;
            if (SimulationHealthLocked && id == CombatAttributeKeys.Health && !ignoreHealthLock) return false;
            float previous = GetBase(id);
            float value = Clamp(requested, definition);
            if (id == CombatAttributeKeys.CurrentPoise)
                return WritePoise(previous, Math.Min(value, MaximumPoise), cause);
            if (previous == value) return false;
            bases[id] = value;
            RecordAttribute(id, previous, value, cause);
            return true;
        }

        bool WritePoise(float previous, float value, string cause)
        {
            if (previous == value) return false;
            if (value == 0) StartPoiseRecovery(true);
            else
            {
                // Preserve already-spent poise when a separate effect changes the cap.
                spentPoise = (double)MaximumPoise - value;
                poiseRecoveryAt = 0;
            }
            RecordAttribute(CombatAttributeKeys.CurrentPoise, previous, value, cause);
            return true;
        }

        internal void CommitPoiseHit(float damage, bool resolvedBreak)
        {
            if (RecoveringPoise || damage <= 0 && !resolvedBreak) return;
            float cap = MaximumPoise;
            if (cap <= 0) return;
            float previous = (float)Math.Max(0, cap - spentPoise);
            bool broken = damage >= previous;
            if (broken) StartPoiseRecovery(previous > 0);
            else spentPoise += damage;
            Version++;
            RecordAttribute(CombatAttributeKeys.CurrentPoise, previous, broken ? 0 : CurrentPoise, "命中削韧");
            ReconcileRemovals();
        }

        void CheckPoiseCapBreak()
        {
            if (spentPoise <= 0 || RecoveringPoise || ActionRunner?.HasPoiseBreakReaction != true) return;
            float cap = MaximumPoise;
            if (cap <= 0 || spentPoise < cap) return;
            StartPoiseRecovery(true);
            Version++;
            RecordInformation("韧性上限变化导致破韧", category: CombatRuntimeDiagnosticCategory.Attribute);
        }

        void StartPoiseRecovery(bool depleted)
        {
            spentPoise = 0;
            poiseRecoveryAt = poiseRecoveryDelay > 0 ? Time + poiseRecoveryDelay : 0;
            if (depleted) ActionRunner?.QueuePoiseBreakReaction();
        }

        internal void ResetPoise()
        {
            if (spentPoise == 0 && !RecoveringPoise) return;
            float previous = CurrentPoise;
            spentPoise = 0;
            poiseRecoveryAt = 0;
            Version++;
            RecordAttribute(CombatAttributeKeys.CurrentPoise, previous, CurrentPoise, "韧性恢复");
            ReconcileRemovals();
        }

        static float Clamp(double value, CombatAttributeDefinition definition)
        {
            // Avoid emitting non-finite condition values, including overflow in stacked multipliers.
            if (double.IsNaN(value)) value = definition.minimum;
            return (float)Math.Max(definition.minimum, Math.Min(definition.maximum, value));
        }

        // Serialized float seconds (for example .1f) drift slightly from integer boundaries.
        // The tolerance prevents losing the final periodic event when a duration ends there.
        static bool Due(double scheduled, double now) => scheduled <= now || scheduled - now <= .000001;
    }
}
