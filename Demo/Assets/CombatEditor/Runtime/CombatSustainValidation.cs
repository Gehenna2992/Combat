using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public static class CombatSustainValidation
    {
        public static void Validate(CombatActionSet set, List<CombatAction> definitions, List<string> errors)
        {
            foreach (var action in definitions)
            {
                if (action == null || action.sustain == null || !action.sustain.enabled) continue;
                var value = action.sustain;
                string name = action.displayName + "：持续动作：";
                if (string.IsNullOrWhiteSpace(value.inputKey)) errors.Add(name + "维持输入标识不能为空");
                if (!Enum.IsDefined(typeof(CombatSustainMode), value.mode) || !Enum.IsDefined(typeof(CombatSustainPlayback), value.playback))
                    errors.Add(name + "维持方式或播放方式无效");
                if (!CombatValidation.Finite(value.start) || !CombatValidation.Finite(value.end) || value.start < 0 || value.end <= value.start || value.end > action.duration)
                    errors.Add(name + "维持区间必须在动作内，结束时间大于开始时间");
                if (value.playback == CombatSustainPlayback.Loop &&
                    (!CombatValidation.Finite((value.end - value.start) / action.playbackSpeed) || (value.end - value.start) / action.playbackSpeed <= 0))
                    errors.Add(name + "维持区间与播放速度无法形成有效循环周期");
                if (value.mode == CombatSustainMode.RepeatPress &&
                    (!CombatValidation.Finite(value.initialSeconds) || !CombatValidation.Finite(value.extensionSeconds) || value.initialSeconds <= 0 || value.extensionSeconds <= 0))
                    errors.Add(name + "连点的初始持续时间和每次续时必须是正数");
                if (!CombatValidation.Finite(value.maximumSeconds) || value.maximumSeconds < 0 || !CombatValidation.Finite(value.resourcePerSecond) || value.resourcePerSecond < 0 ||
                    !CombatValidation.Finite(value.exitBlendSeconds) || value.exitBlendSeconds < 0)
                    errors.Add(name + "续时、最大时长、持续消耗或退出混合参数无效");
                foreach (string target in new[] { value.releaseActionId, value.exhaustedActionId, value.maximumActionId })
                    ValidateTarget(target, action, definitions, errors, name);
                if (value.chargeLevels == null) { errors.Add(name + "蓄力等级列表不能为空"); continue; }
                float previous = -1;
                foreach (var level in value.chargeLevels)
                {
                    if (level == null) { errors.Add(name + "蓄力等级为空"); continue; }
                    if (!CombatValidation.Finite(level.minimumSeconds) || level.minimumSeconds < 0 || level.minimumSeconds <= previous)
                        errors.Add(name + "蓄力等级阈值必须为非负数，并按从小到大排列且不重复");
                    previous = level.minimumSeconds;
                    if (value.maximumSeconds > 0 && level.minimumSeconds > value.maximumSeconds)
                        errors.Add(name + "蓄力等级阈值超过最大持续时间");
                    if (string.IsNullOrWhiteSpace(level.actionId)) errors.Add(name + "蓄力等级必须指定释放动作");
                    else ValidateTarget(level.actionId, action, definitions, errors, name);
                }
            }
        }
        static void ValidateTarget(string id, CombatAction action, List<CombatAction> definitions, List<string> errors, string name)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (id == action.id) errors.Add(name + "退出目标不能是当前持续动作，避免重新进入维持阶段");
            else if (!definitions.Any(target => target != null && target.id == id)) errors.Add(name + "退出目标动作不存在：" + id);
        }
    }
}
