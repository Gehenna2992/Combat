using System;
using System.Linq;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatRuntimeConsoleSession
    {
        bool PrintScopeSnapshot()
        {
            switch (View)
            {
                case CombatRuntimeConsoleView.Input: PrintInputSnapshot(); return true;
                case CombatRuntimeConsoleView.Combo: PrintComboSnapshot(); return true;
                case CombatRuntimeConsoleView.Ability: ScopeSnapshot(observed.GetAbilityDiagnosticSnapshot()); return true;
                case CombatRuntimeConsoleView.Cooldown: PrintCooldownSnapshot(); return true;
                case CombatRuntimeConsoleView.Hit: ScopeSnapshot(observed.GetHitDiagnosticSnapshot()); return true;
                case CombatRuntimeConsoleView.Defense: ScopeSnapshot(observed.GetDefenseDiagnosticSnapshot()); return true;
                case CombatRuntimeConsoleView.Sustain: ScopeSnapshot(observed.GetSustainDiagnosticSnapshot()); return true;
                case CombatRuntimeConsoleView.Attribute: PrintAttributeSnapshot(); return true;
                case CombatRuntimeConsoleView.Tag: PrintTagSnapshot(); return true;
                case CombatRuntimeConsoleView.Speed: PrintSpeed(true); return true;
                case CombatRuntimeConsoleView.Movement:
                    var driver = selected.animation?.Invoke();
                    var locomotion = selected.locomotion?.Invoke();
                    if (locomotion != null) ScopeSnapshot(locomotion.GetDiagnosticSnapshot());
                    ScopeSnapshot(driver == null ? "移动衔接：动画驱动尚未就绪或未接入。请检查角色Animator。" : driver.GetLocomotionDiagnosticSnapshot(), driver == null);
                    return true;
                case CombatRuntimeConsoleView.Blackboard:
                    ScopeSnapshot(observed.EnemyBrain?.GetBlackboardDiagnosticSnapshot() ?? "黑板：此角色未关联行为树。", observed.EnemyBrain == null);
                    return true;
                case CombatRuntimeConsoleView.Feedback: PrintFeedbackSnapshot(); return true;
                default: return false;
            }
        }

        void ScopeSnapshot(string message, bool warning = false)
            => Add(warning ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information, message, observed.InputTime,
                topic: Topic == CombatRuntimeTopic.All ? CombatRuntimeTopic.Attack : Topic);

        float reportedSpeed = float.NaN;
        double speedReportTime;

        // Use the actor's actual world displacement, including root motion, external movement
        // and collision resolution. The runner's input clock follows scaled gameplay time.
        static void SampleSpeed(Target target)
        {
            var runner = target.runner();
            if (target.position == null || runner == null) { target.speedRunner = null; return; }
            Vector3 position = target.position();
            double now = runner.InputTime;
            if (target.speedRunner != runner || now < target.speedTime)
            {
                target.speedRunner = runner; target.speedPosition = position; target.speedTime = now;
                target.speed = 0; target.speedSampleSeconds = 0; return;
            }
            double elapsed = now - target.speedTime;
            if (elapsed <= .000001) return;
            Vector3 displacement = position - target.speedPosition;
            displacement.y = 0;
            target.speed = displacement.magnitude / (float)elapsed;
            target.speedPosition = position; target.speedTime = now; target.speedSampleSeconds = elapsed;
        }

        void PrintSpeed(bool snapshot)
        {
            if (selected.position == null || selected.speedRunner != observed)
            {
                if (snapshot) ScopeSnapshot("移动速度未接入：角色注册时需提供世界坐标读取接口。CombatActionActor 会自动接入。", true);
                return;
            }
            float speed = selected.speed;
            if (!snapshot)
            {
                if (float.IsNaN(reportedSpeed)) return; // The initial snapshot establishes the baseline.
                bool stopped = speed < .001f && reportedSpeed >= .001f;
                if (!stopped && (Mathf.Abs(speed - reportedSpeed) < .05f || observed.InputTime - speedReportTime < .2)) return;
            }
            Add(CombatRuntimeDiagnosticSeverity.Information, "移动速度 · " + selected.name +
                "\n当前移动速度：" + speed.ToString("F3", System.Globalization.CultureInfo.InvariantCulture) + " 米/秒",
                observed.InputTime, "测量：角色世界坐标水平位移（X/Z）÷执行器时钟间隔；包含根运动及碰撞后的实际位移。" +
                "\n采样间隔：" + selected.speedSampleSeconds.ToString("F3") + " 秒。瞬移也会计入位移。", CombatRuntimeTopic.Animation);
            reportedSpeed = speed; speedReportTime = observed.InputTime;
        }

        void PrintInputSnapshot()
        {
            var history = observed.Inputs;
            var heldKeys = history.PressedKeys.OrderBy(key => key, StringComparer.Ordinal).ToList();
            var held = heldKeys.Take(24).ToList();
            var records = history.Records.Reverse().Take(24).ToList();
            ScopeSnapshot("输入状态 · " + selected.name + "\n当前方向：" + DirectionName(history.Direction) +
                "\n正在按住：" + (held.Count == 0 ? "无" : string.Join("、", held.Select(key => key + "（" + history.GetHeldSeconds(key, observed.InputTime).ToString("F3") + " 秒）"))) +
                (heldKeys.Count > held.Count ? "\n其余 " + (heldKeys.Count - held.Count) + " 个按住键未展开" : "") +
                "\n输入历史保留：" + history.HistorySeconds.ToString("F2") + " 秒　默认缓存：" + history.BufferSeconds.ToString("F3") +
                " 秒　短按时限：" + history.TapLimit.ToString("F3") + " 秒　长按门槛：" + history.HoldThreshold.ToString("F3") + " 秒\n各派生规则可单独覆盖缓存及长按设置。");
            ScopeSnapshot("最近输入（新 → 旧）：" + (records.Count == 0 ? "无" : "\n" + string.Join("\n", records.Select(record =>
                "#" + record.sequence + " · " + record.key + " · " + GestureName(record.gesture) + " · " + DirectionName(record.direction) +
                " · " + (record.consumed ? "已消费" : "未消费") + " · 距今 " + Math.Max(0, observed.InputTime - record.time).ToString("F3") +
                " 秒 · 持续 " + (history.IsPressed(record.key) && record.gesture == InputGesture.Hold ? history.GetHeldSeconds(record.key, observed.InputTime) : record.duration).ToString("F3") + " 秒" +
                (record.modifiers.Count == 0 ? "" : " · 组合键 " + string.Join("+", record.modifiers))))) +
                (history.Records.Count > records.Count ? "\n其余 " + (history.Records.Count - records.Count) + " 条未展开" : ""));
        }

        void PrintComboSnapshot()
        {
            var combo = observed.ComboMemory;
            var action = observed.Current?.Definition;
            ScopeSnapshot("连招状态 · " + selected.name + "\n当前动作：" + (action?.displayName ?? "待机") +
                (action == null || string.IsNullOrEmpty(action.comboGroupId) ? " · 不属于连招组" : " · 连招组 " + action.comboGroupId + " · 第 " + action.comboStage + " 段") +
                "\n连招记忆：" + (combo == null ? "无" : combo.DisplayName + " · 已记录第 " + combo.RecordedStage + " 段 · 下一段 " + combo.NextStage +
                    "（" + combo.NextActionId + "）" + (combo.IsSuspended ? " · 保留剩余 " + combo.RemainingSeconds.ToString("F3") + " 秒" : " · 连招进行中")));
        }

        void PrintCooldownSnapshot()
        {
            var cooldowns = observed.AbilityCooldowns;
            ScopeSnapshot("技能冷却 · " + selected.name + "：" + (cooldowns.Count == 0 ? "没有已配置技能" : "\n" + string.Join("\n", cooldowns.Take(48).Select(item =>
                item.DisplayName + "（" + item.Id + "）：" + (item.Remaining > 0 ? "剩余 " + item.Remaining.ToString("F3") + " 秒" : "冷却结束")))) +
                (cooldowns.Count > 48 ? "\n其余 " + (cooldowns.Count - 48) + " 项未展开" : "") +
                "\n冷却结束不代表一定可释放；消耗、标签、打断权限等需结合技能和攻击记录查看。");
        }

        void PrintAttributeSnapshot()
        {
            var snapshot = observed.Effects.Snapshot;
            ScopeSnapshot("角色属性 · " + selected.name + "（基础值 → 当前有效值）：" + (snapshot.Attributes.Count == 0 ? "无" : "\n" +
                string.Join("\n", snapshot.Attributes.Take(48).Select(item => observed.Effects.GetAttributeDisplayName(item.Key) + "（" + item.Key + "）：" +
                    (snapshot.BaseAttributes.TryGetValue(item.Key, out float value) ? value : item.Value).ToString("G6") + " → " + item.Value.ToString("G6")))) +
                (snapshot.Attributes.Count > 48 ? "\n其余 " + (snapshot.Attributes.Count - 48) + " 项未展开" : ""));
        }

        void PrintTagSnapshot()
        {
            var snapshot = observed.Effects.Snapshot;
            ScopeSnapshot("有效标签 · " + selected.name + "：" + (snapshot.Tags.Count == 0 ? "无" : string.Join("、", snapshot.Tags.Take(64))) +
                (snapshot.Tags.Count > 64 ? "\n其余 " + (snapshot.Tags.Count - 64) + " 项未展开" : ""));
        }

        void PrintFeedbackSnapshot()
        {
            var current = observed.Current;
            ScopeSnapshot("打击表现 · " + selected.name + "\n卡肉剩余：" + observed.FreezeRemaining.ToString("F3") +
                " 秒\n当前动作：" + (current?.Definition.displayName ?? "待机") +
                (current == null ? "" : "\n时间轴音效：" + string.Join("、", current.Definition.audioCues.Take(16).Select(cue => cue.name + " @ " + cue.start.ToString("F3") +
                    " 秒（" + (cue.clip ? cue.clip.name : "未绑定素材") + "）")) +
                    "\n时间轴特效：" + string.Join("、", current.Definition.effectCues.Take(16).Select(cue => cue.name + " @ " + cue.start.ToString("F3") + "～" + cue.end.ToString("F3") +
                    " 秒（" + (cue.prefab ? cue.prefab.name : "未绑定素材") + "）")) +
                    (current.Definition.audioCues.Count > 16 ? "\n其余 " + (current.Definition.audioCues.Count - 16) + " 项音效未展开" : "") +
                    (current.Definition.effectCues.Count > 16 ? "\n其余 " + (current.Definition.effectCues.Count - 16) + " 项特效未展开" : "")) +
                "\n时间轴调度与角色实际播放分别记录；外部表现系统需接入记录接口才能确认实际播放。");
        }

        static string DirectionName(CombatInputDirection direction)
        {
            switch (direction)
            {
                case CombatInputDirection.Forward: return "前";
                case CombatInputDirection.ForwardRight: return "右前";
                case CombatInputDirection.Right: return "右";
                case CombatInputDirection.BackwardRight: return "右后";
                case CombatInputDirection.Backward: return "后";
                case CombatInputDirection.BackwardLeft: return "左后";
                case CombatInputDirection.Left: return "左";
                case CombatInputDirection.ForwardLeft: return "左前";
                case CombatInputDirection.Any: return "任意";
                default: return "无方向";
            }
        }
    }
}
