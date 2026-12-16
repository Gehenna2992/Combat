using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public enum CombatConditionKind { Always, Attribute, Tag, HitConfirmed, Registered, Effect, EffectStacks, InputPress, Probability }
    public enum CombatConditionSubject { Self, Target }
    public enum CombatAttributeComparison { Equal, NotEqual, Greater, GreaterOrEqual, Less, LessOrEqual }

    /// <summary>Small common contract for actions, module admission and future abilities / AI.</summary>
    public interface ICombatConditionSource
    {
        bool TryGetAttribute(string key, out float value);
        bool HasTag(string key);
    }

    public class CombatConditionValues : ICombatConditionSource
    {
        readonly Dictionary<string, float> attributes = new Dictionary<string, float>(StringComparer.Ordinal);
        readonly HashSet<string> tags = new HashSet<string>(StringComparer.Ordinal);
        public virtual void SetAttribute(string key, float value)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("属性标识不能为空", nameof(key));
            if (!CombatValidation.Finite(value)) throw new ArgumentException("属性值必须为有限数值", nameof(value));
            attributes[key] = value;
        }
        public virtual bool RemoveAttribute(string key) => key != null && attributes.Remove(key);
        public virtual void SetTag(string key, bool present = true)
        {
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("标签标识不能为空", nameof(key));
            if (present) tags.Add(key); else tags.Remove(key);
        }
        public virtual bool TryGetAttribute(string key, out float value)
        {
            value = 0;
            return key != null && attributes.TryGetValue(key, out value);
        }
        public virtual bool HasTag(string key) => key != null && tags.Contains(key);
    }

    public sealed class CombatConditionContext
    {
        ICombatConditionSource self = new CombatConditionValues();
        ICombatConditionSource target;
        public CombatConditionContext() { }
        // A read-only resource snapshot lets authoring tools evaluate admission conditions
        // without exposing the runner-owned balance as a public mutable property.
        public CombatConditionContext(ICombatConditionSource self, ICombatConditionSource target, float resource)
        {
            if (!CombatValidation.Finite(resource)) throw new ArgumentException("资源值必须为有限数值", nameof(resource));
            this.self = self; this.target = target; Resource = resource;
        }
        public ICombatConditionSource Self { get => Resolve(self); set => self = value; }
        public ICombatConditionSource Target { get => Resolve(target); set => target = value; }
        public CombatActionInstance CurrentAction { get; internal set; }
        public double InputTime { get; internal set; }
        public float Resource { get; internal set; }
        public string ActiveModuleId { get; internal set; }
        internal string PressedInputKey { get; set; }
        internal CombatProbabilityRolls ProbabilityRolls { get; set; }
        public object UserData { get; set; }
        // Interface references retain destroyed Unity objects; resolve at read time so requests
        // and registered predicates also see a missing source before the next scene Update.
        static ICombatConditionSource Resolve(ICombatConditionSource source)
            => source is UnityEngine.Object unitySource && !unitySource ? null : source;
    }

    public readonly struct CombatConditionResult
    {
        public readonly bool Allowed;
        public readonly string Reason;
        public CombatConditionResult(bool allowed, string reason = null) { Allowed = allowed; Reason = reason ?? ""; }
        public static CombatConditionResult Allow() => new CombatConditionResult(true);
        public static CombatConditionResult Deny(string reason) => new CombatConditionResult(false, reason);
    }

    [Serializable]
    public sealed class CombatCondition
    {
        public CombatConditionKind kind = CombatConditionKind.Tag;
        public CombatConditionSubject subject;
        public string key = "";
        public CombatAttributeComparison comparison = CombatAttributeComparison.GreaterOrEqual;
        public float value;
        public bool expected = true;
        public bool useStackRange;
        public int minimumStacks;
        public int maximumStacks;
        public CombatCondition Copy() => (CombatCondition)MemberwiseClone();
    }

    // A request may be checked again after Ended callbacks, or retried with the same buffered input.
    // Only the random outcome is stable. Other conditions must still observe the latest state.
    internal sealed class CombatProbabilityRolls
    {
        internal static readonly CombatProbabilityRolls Probe = new CombatProbabilityRolls();
        Dictionary<CombatCondition, bool> results;

        internal static bool Passes(CombatCondition condition, CombatProbabilityRolls rolls)
        {
            if (condition.value == 0) return !condition.expected;
            if (condition.value == 1) return condition.expected;
            // Availability queries only ask whether success is possible.
            if (rolls == Probe) return true;
            if (rolls?.results != null && rolls.results.TryGetValue(condition, out bool cached))
                return cached == condition.expected;

            bool success = UnityEngine.Random.value < condition.value;
            if (rolls != null)
            {
                rolls.results ??= new Dictionary<CombatCondition, bool>();
                rolls.results.Add(condition, success);
            }
            return success == condition.expected;
        }
    }

    public static class CombatConditions
    {
        public static bool ValidProbability(float value) => value >= 0 && value <= 1;

        public static bool Evaluate(IReadOnlyList<CombatCondition> conditions, CombatConditionContext context,
            IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> registered, out string reason)
        {
            reason = "";
            if (conditions == null) return true;
            foreach (var condition in conditions)
            {
                if (condition == null) { reason = "条件为空"; return false; }
                if (!Evaluate(condition, context, registered, out reason)) return false;
            }
            return true;
        }

        internal static bool Evaluate(CombatCondition condition, CombatConditionContext context,
            IReadOnlyDictionary<string, Func<CombatConditionContext, CombatConditionResult>> registered, out string reason)
        {
            reason = "";
            if (condition == null) { reason = "条件为空"; return false; }
            if (context == null) { reason = "条件上下文不存在"; return false; }
            if (!Enum.IsDefined(typeof(CombatConditionSubject), condition.subject)) { reason = "条件对象无效"; return false; }
            var source = condition.subject == CombatConditionSubject.Self ? context.Self : context.Target;
            switch (condition.kind)
            {
                case CombatConditionKind.Always:
                    if (condition.expected) return true;
                    reason = "固定条件未满足";
                    return false;
                case CombatConditionKind.Attribute:
                    float value = 0;
                    // Resource is runner-owned, so external providers cannot accidentally report a stale cost balance.
                    bool found = condition.subject == CombatConditionSubject.Self && condition.key == "resource"
                        ? Assign(context.Resource, out value) : source != null && source.TryGetAttribute(condition.key, out value);
                    if (!found) { reason = "属性不存在：" + SubjectName(condition.subject) + "／" + condition.key; return false; }
                    if (!CombatValidation.Finite(value) || !CombatValidation.Finite(condition.value))
                    { reason = "属性条件包含无效数值：" + condition.key; return false; }
                    if (!Enum.IsDefined(typeof(CombatAttributeComparison), condition.comparison))
                    { reason = "属性比较方式无效"; return false; }
                    if (Compare(value, condition.value, condition.comparison) == condition.expected) return true;
                    reason = "属性条件未满足：" + SubjectName(condition.subject) + "／" + condition.key;
                    return false;
                case CombatConditionKind.Tag:
                    if (source == null) { reason = SubjectName(condition.subject) + "条件来源不存在"; return false; }
                    if (string.IsNullOrWhiteSpace(condition.key)) { reason = "标签标识不能为空"; return false; }
                    if (source.HasTag(condition.key) == condition.expected) return true;
                    reason = "标签条件未满足：" + SubjectName(condition.subject) + "／" + condition.key;
                    return false;
                case CombatConditionKind.HitConfirmed:
                    if ((context.CurrentAction != null && context.CurrentAction.ConfirmedHit) == condition.expected) return true;
                    reason = "命中确认条件未满足";
                    return false;
                case CombatConditionKind.InputPress:
                    if (!string.IsNullOrWhiteSpace(context.PressedInputKey) && context.PressedInputKey == condition.key) return true;
                    reason = "未按下指定按键：" + condition.key;
                    return false;
                case CombatConditionKind.Effect:
                case CombatConditionKind.EffectStacks:
                    var effects = source is ICombatEffectTarget effectTarget ? effectTarget.Effects : source as CombatEffectSystem;
                    if (effects == null) { reason = SubjectName(condition.subject) + "不能查询 Buff"; return false; }
                    if (string.IsNullOrWhiteSpace(condition.key)) { reason = "Buff 标识不能为空"; return false; }
                    bool matches;
                    if (condition.kind == CombatConditionKind.Effect) matches = effects.HasEffect(condition.key);
                    else
                    {
                        if (!ValidStackComparison(condition))
                        { reason = "Buff 层数需要有效的比较方式与非负整数，范围上限须大于或等于下限"; return false; }
                        long stacks = effects.GetEffectStacks(condition.key);
                        matches = condition.useStackRange
                            ? stacks >= condition.minimumStacks && stacks <= condition.maximumStacks
                            : Compare(stacks, condition.value, condition.comparison);
                    }
                    if (matches == condition.expected) return true;
                    reason = "Buff 条件未满足：" + SubjectName(condition.subject) + "／" + condition.key;
                    return false;
                case CombatConditionKind.Probability:
                    if (!ValidProbability(condition.value))
                    { reason = "成功概率必须在 0～1 之间"; return false; }
                    if (CombatProbabilityRolls.Passes(condition, context.ProbabilityRolls)) return true;
                    reason = "概率判断未通过";
                    return false;
                case CombatConditionKind.Registered:
                    if (string.IsNullOrWhiteSpace(condition.key) || registered == null ||
                        !registered.TryGetValue(condition.key, out var predicate) || predicate == null)
                    { reason = "条件未注册：" + condition.key; return false; }
                    CombatConditionResult result;
                    try { result = predicate(context); }
                    catch (Exception) { reason = "自定义条件执行失败：" + condition.key; return false; }
                    if (result.Allowed == condition.expected) return true;
                    reason = string.IsNullOrWhiteSpace(result.Reason) ? "自定义条件未满足：" + condition.key : result.Reason;
                    return false;
                default:
                    reason = "条件类型无效";
                    return false;
            }
        }
        internal static bool IsBuffCondition(CombatCondition condition)
            => condition?.kind == CombatConditionKind.Effect || condition?.kind == CombatConditionKind.EffectStacks;

        internal static bool ValidStackComparison(CombatCondition condition)
            => condition.useStackRange
                ? condition.minimumStacks >= 0 && condition.maximumStacks >= condition.minimumStacks
                : CombatValidation.Finite(condition.value) && condition.value >= 0 && condition.value == Math.Truncate(condition.value) &&
                    Enum.IsDefined(typeof(CombatAttributeComparison), condition.comparison);

        static bool Compare(double left, double right, CombatAttributeComparison comparison)
        {
            switch (comparison)
            {
                case CombatAttributeComparison.Equal: return left == right;
                case CombatAttributeComparison.NotEqual: return left != right;
                case CombatAttributeComparison.Greater: return left > right;
                case CombatAttributeComparison.GreaterOrEqual: return left >= right;
                case CombatAttributeComparison.Less: return left < right;
                default: return left <= right;
            }
        }

        static bool Assign(float value, out float assigned) { assigned = value; return true; }
        static string SubjectName(CombatConditionSubject subject) => subject == CombatConditionSubject.Self ? "自身" : "目标";
    }
}
