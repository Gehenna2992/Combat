using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;

namespace CombatEditor.Authoring
{
    /// <summary>Describes authored rules without evaluating conditions or changing the asset.</summary>
    public static class CombatRuleSummary
    {
        static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);
        static string Reference(string name, string id, string kind)
            => !string.IsNullOrWhiteSpace(name) ? name : string.IsNullOrEmpty(id) ? "未指定" + kind : "失效" + kind + "（" + id + "）";

        internal static string DescribeTransitionInput(ActionTransition edge, CombatInputProfile profile)
        {
            if (edge.sequence == null) return "未配置输入";
            string input = string.Join(" → ", edge.sequence.Where(token => token != null).Select(token =>
            {
                if (token.gesture == InputGesture.Automatic) return CombatText.AutomaticTransitionName;
                int gesture = (int)token.gesture;
                string gestureName = gesture >= 0 && gesture < CombatText.GestureNames.Length
                    ? CombatText.GestureNames[gesture] : "无效输入方式";
                return InputName(token.key, profile) + " " + gestureName;
            }));
            return string.IsNullOrEmpty(input) ? "未配置输入" : input;
        }

        static string InputName(string key, CombatInputProfile profile)
        {
            if (string.IsNullOrWhiteSpace(key)) return "未设置输入";
            var binding = profile?.bindings?.Find(item => item != null && item.key == key);
            string name = !string.IsNullOrWhiteSpace(binding?.displayName) ? binding.displayName :
                key == "attack" ? "攻击" : key == "guard" ? "防御" : key == "dodge" ? "闪避" : key == "dash" ? "冲刺" : "自定义输入";
            return name + "（" + key + "）";
        }

        static string Lifetime(CombatEffectDefinition definition, float duration)
        {
            if (!CombatValidation.Finite(duration) || duration < 0 && duration != -1) return "无效持续时间";
            if (definition == null) return "持续方式待确认";
            if (!Enum.IsDefined(typeof(CombatEffectDurationMode), definition.durationMode)) return "无效持续方式";
            if (definition.durationMode == CombatEffectDurationMode.Instant) return duration == 0 ? "立即执行" : "立即效果的时长覆盖无效";
            if (duration == -1) return "直到移除";
            if (duration > 0) return "持续 " + Number(duration) + " 秒（覆盖）";
            if (definition.durationMode == CombatEffectDurationMode.Infinite) return "直到移除";
            return CombatValidation.Finite(definition.duration) && definition.duration > 0 ? "持续 " + Number(definition.duration) + " 秒" : "Buff 定义的持续时间无效";
        }

        public static string DescribeCondition(SerializedProperty condition, CombatAbilityLibrary library, string targetName = "本次接触敌人")
        {
            if (condition == null) return "无效条件";
            var subject = (CombatConditionSubject)condition.FindPropertyRelative("subject").intValue;
            if (!Enum.IsDefined(typeof(CombatConditionSubject), subject)) return "无效条件对象（不会触发）";
            string who = subject == CombatConditionSubject.Self ? "自身" : targetName;
            bool expected = condition.FindPropertyRelative("expected").boolValue;
            string key = condition.FindPropertyRelative("key").stringValue;
            switch ((CombatConditionKind)condition.FindPropertyRelative("kind").intValue)
            {
                case CombatConditionKind.Always: return expected ? "始终成立" : "固定不成立（不会触发）";
                case CombatConditionKind.Effect:
                    return who + (expected ? "持有" : "未持有") + " Buff“" + Reference(library?.FindEffect(key)?.displayName, key, "Buff") + "”";
                case CombatConditionKind.Tag:
                    return who + (expected ? "拥有" : "未拥有") + "标签“" + (string.IsNullOrWhiteSpace(key) ? "未指定标签" : key) + "”";
                case CombatConditionKind.Attribute:
                case CombatConditionKind.EffectStacks:
                    string[] comparisons = { "＝", "≠", "＞", "≥", "＜", "≤" };
                    int comparison = condition.FindPropertyRelative("comparison").intValue;
                    if (comparison < 0 || comparison >= comparisons.Length) return "无效属性比较（不会触发）";
                    if (!CombatValidation.Finite(condition.FindPropertyRelative("value").floatValue)) return "无效属性比较值（不会触发）";
                    var kind = (CombatConditionKind)condition.FindPropertyRelative("kind").intValue;
                    string label = kind == CombatConditionKind.EffectStacks
                        ? "“" + Reference(library?.FindEffect(key)?.displayName, key, "Buff") + "”层数"
                        : "“" + Reference(library?.FindAttribute(key)?.displayName, key, "属性") + "”";
                    string test = who + "的" + label + " " + comparisons[comparison] + " " + Number(condition.FindPropertyRelative("value").floatValue);
                    return expected ? test : "要求“" + test + "”不成立";
                case CombatConditionKind.HitConfirmed: return expected ? "当前动作已确认普通命中" : "当前动作尚未确认普通命中";
                case CombatConditionKind.Probability:
                    float probability = condition.FindPropertyRelative("value").floatValue;
                    if (!CombatConditions.ValidProbability(probability)) return "成功概率无效（不会触发）";
                    return "概率判断通过率 " + Number((expected ? probability : 1 - probability) * 100) + "%";
                case CombatConditionKind.Registered:
                    return "自定义判断“" + (string.IsNullOrWhiteSpace(key) ? "未指定判断" : key) + "”" + (expected ? "成立" : "不成立");
                default: return "无效条件类型";
            }
        }

        public static string DescribeHitRule(SerializedProperty rule, CombatAbilityLibrary library)
        {
            if (rule == null) return "无效命中规则";
            int trigger = rule.FindPropertyRelative("trigger").intValue;
            string result = trigger >= 0 && trigger < CombatWorkbench.HitTriggerNames.Length ? CombatWorkbench.HitTriggerNames[trigger] : "无效触发结果";
            var conditions = rule.FindPropertyRelative("conditions"); var tests = new List<string>();
            for (int i = 0; i < conditions.arraySize; i++) tests.Add(DescribeCondition(conditions.GetArrayElementAtIndex(i), library,
                trigger == (int)CombatHitEffectTrigger.Miss ? "无效条件对象：未命中没有本次敌人" : "本次接触敌人"));
            int frequency = rule.FindPropertyRelative("frequency").intValue;
            string[] frequencies = { "本动作最多一次", "对每个接触敌人最多一次", "每次符合结果都执行" };
            string count = frequency >= 0 && frequency < frequencies.Length ? frequencies[frequency] : "无效施加次数";
            var applications = rule.FindPropertyRelative("applications"); var effects = new List<string>();
            for (int i = 0; i < applications.arraySize; i++)
            {
                var application = applications.GetArrayElementAtIndex(i); string id = application.FindPropertyRelative("effectId").stringValue;
                var definition = library?.FindEffect(id); int target = application.FindPropertyRelative("target").intValue;
                string who = target == (int)CombatEffectTarget.Self ? "自身" : target == (int)CombatEffectTarget.Target ? "本次接触敌人" : "无效对象";
                if (trigger == (int)CombatHitEffectTrigger.Miss && target == (int)CombatEffectTarget.Target) who = "无效对象：未命中没有本次敌人";
                int stacks = Math.Max(1, application.FindPropertyRelative("stackCount").intValue);
                string buff = "“" + Reference(definition?.displayName, id, "Buff") + "”";
                var operation = (CombatBuffCueResult)application.FindPropertyRelative("buffOperation").intValue;
                if (operation == CombatBuffCueResult.Reduce)
                {
                    effects.Add(who + "的" + buff + "减少 " + stacks + " 层");
                    continue;
                }
                if (operation == CombatBuffCueResult.Clear)
                {
                    effects.Add("移除" + who + "的" + buff + "（全部层数）");
                    continue;
                }
                float duration = application.FindPropertyRelative("durationOverride").floatValue;
                string lifetime = Lifetime(definition, duration);
                string amount = definition?.durationMode == CombatEffectDurationMode.Instant ? "" : stacks + " 层";
                effects.Add("给" + who + "施加" + amount + buff + "（" + lifetime + "）");
            }
            var changes=rule.FindPropertyRelative("attributeChanges");
            for(int i=0;changes!=null&&i<changes.arraySize;i++)
            {
                var change=changes.GetArrayElementAtIndex(i);string id=change.FindPropertyRelative("attributeId").stringValue;
                int target=change.FindPropertyRelative("target").intValue,operation=change.FindPropertyRelative("operation").intValue;
                string who=target==(int)CombatEffectTarget.Self?"自身":target==(int)CombatEffectTarget.Target?"本次接触敌人":"无效对象";
                if(trigger==(int)CombatHitEffectTrigger.Miss&&target==(int)CombatEffectTarget.Target)who="无效对象：未命中没有本次敌人";
                float amount=change.FindPropertyRelative("magnitude").floatValue;
                string value=operation==(int)CombatAttributeOperation.Add?(amount<0?"减少 ":"增加 ")+Number(Math.Abs(amount)):
                    operation==(int)CombatAttributeOperation.Multiply?"乘以 "+Number(amount):operation==(int)CombatAttributeOperation.Override?"设为 "+Number(amount):"无效运算";
                effects.Add(who+"的“"+Reference(library?.FindAttribute(id)?.displayName,id,"属性")+"”"+value);
            }
            var opportunities=rule.FindPropertyRelative("opportunities");
            for(int i=0;opportunities!=null&&i<opportunities.arraySize;i++)
            {
                var opportunity=opportunities.GetArrayElementAtIndex(i);
                string name=opportunity.FindPropertyRelative("displayName").stringValue;
                effects.Add("开放“"+(string.IsNullOrWhiteSpace(name)?"未命名动作机会":name)+"”（"+Number(opportunity.FindPropertyRelative("duration").floatValue)+" 秒，最多 "+
                    opportunity.FindPropertyRelative("executions").intValue+" 次，"+opportunity.FindPropertyRelative("choices").arraySize+" 个候选）");
            }
            string summary = result + "时，" + (tests.Count == 0 ? "无额外条件" : "全部满足：" + string.Join("；", tests)) +
                " → " + (effects.Count == 0 ? "未配置执行结果" : string.Join("；", effects)) + "；" + count;
            string abilityId = rule.FindPropertyRelative("requiredAbilityId").stringValue;
            if (!string.IsNullOrEmpty(abilityId)) summary += "；仅限技能链“" + Reference(library?.FindAbility(abilityId)?.displayName, abilityId, "技能") + "”";
            return summary;
        }
    }
}
