using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public sealed partial class CombatRuntimeConsoleSession
    {
        sealed class DomainBinding
        {
            internal CombatRuntimeRecordBuffer buffer;
            internal bool previous;
            internal long cursor;
            internal CombatRuntimeTopic topic;
        }
        readonly DomainBinding buffs = new DomainBinding { topic = CombatRuntimeTopic.Buff };
        readonly DomainBinding animations = new DomainBinding { topic = CombatRuntimeTopic.Animation };
        readonly DomainBinding enemies = new DomainBinding { topic = CombatRuntimeTopic.EnemyAI };

        readonly struct PendingRecord
        {
            internal readonly long order;
            internal readonly double time;
            internal readonly CombatRuntimeDiagnosticSeverity severity;
            internal readonly CombatRuntimeTopic topic;
            internal readonly string message, detail;
            internal PendingRecord(long order, double time, CombatRuntimeDiagnosticSeverity severity, CombatRuntimeTopic topic, string message, string detail)
            { this.order = order; this.time = time; this.severity = severity; this.topic = topic; this.message = message; this.detail = detail; }
        }

        bool Includes(CombatRuntimeTopic topic) => Topic == CombatRuntimeTopic.All || Topic == topic;
        void ConfigureRunnerDiagnostics()
        {
            if (observed == null) return;
            observed.DetailedDiagnosticsEnabled = previousDetailed || View == CombatRuntimeConsoleView.All ||
                View == CombatRuntimeConsoleView.Attack || View == CombatRuntimeConsoleView.Input ||
                View == CombatRuntimeConsoleView.Combo || View == CombatRuntimeConsoleView.Ability || View == CombatRuntimeConsoleView.Sustain;
            observed.EnabledDiagnosticCategories = previousCategories | (Includes(CombatRuntimeTopic.Attack) ? ViewCategory(View) : CombatRuntimeDiagnosticCategory.None);
        }

        void RefreshDomains()
        {
            BindDomain(buffs, observed?.Effects.RuntimeDiagnostics);
            BindDomain(animations, selected?.animation?.Invoke()?.RuntimeDiagnostics);
            BindDomain(enemies, observed?.EnemyBrain?.RuntimeDiagnostics);
        }
        void BindDomain(DomainBinding binding, CombatRuntimeRecordBuffer buffer)
        {
            if (binding.buffer != buffer)
            {
                if (binding.buffer != null) binding.buffer.Enabled = binding.previous;
                binding.buffer = buffer;
                binding.cursor = 0;
                binding.previous = buffer != null && buffer.Enabled;
            }
            if (buffer != null) buffer.Enabled = binding.previous || (View != CombatRuntimeConsoleView.Speed && Includes(binding.topic));
        }
        void RestoreDomains()
        {
            BindDomain(buffs, null);
            BindDomain(animations, null);
            BindDomain(enemies, null);
        }
        void ClearDomainCursors()
        {
            foreach (var binding in new[] { buffs, animations, enemies })
                if (binding.buffer != null) binding.cursor = binding.buffer.Sequence;
        }
        void CollectDomains(List<PendingRecord> destination)
        {
            foreach (var binding in new[] { buffs, animations, enemies })
            {
                if (binding.buffer == null || binding.cursor == binding.buffer.Sequence) continue;
                bool first = true;
                foreach (var record in binding.buffer.Records)
                {
                    if (record.Sequence <= binding.cursor) continue;
                    if (Includes(binding.topic))
                    {
                        if (first && record.Sequence > binding.cursor + 1)
                            destination.Add(new PendingRecord(record.Order - 1, record.Time, CombatRuntimeDiagnosticSeverity.Warning, binding.topic,
                                "记录量较大，较早的 " + (record.Sequence - binding.cursor - 1) + " 条记录已被覆盖。", ""));
                        if (IncludesRecord(binding.topic, record.Category))
                            destination.Add(new PendingRecord(record.Order, record.Time, record.Severity, binding.topic, record.Message,
                                record.Detail + "\n来源时钟：" + TopicName(binding.topic) + "　记录编号：" + record.Sequence));
                    }
                    first = false; binding.cursor = record.Sequence;
                }
            }
        }

        public static string TopicName(CombatRuntimeTopic topic)
        {
            switch (topic)
            {
                case CombatRuntimeTopic.Attack: return "攻击与连招";
                case CombatRuntimeTopic.Buff: return "Buff与属性";
                case CombatRuntimeTopic.Animation: return "动画";
                case CombatRuntimeTopic.EnemyAI: return "敌人行为树";
                default: return "全部信息";
            }
        }
        void PrintAttackSnapshot()
        {
            var current = observed.Current;
            Add(CombatRuntimeDiagnosticSeverity.Information,
                "攻击状态 · " + selected.name + "\n当前动作：" + (current == null ? "待机" :
                current.Definition.displayName + "（" + current.Definition.id + "） · " + current.Time.ToString("F3") + "／" + current.Definition.duration.ToString("F3") + " 秒 · " + Phase(current.Phase) +
                "\n请求编号：" + current.RequestId + "　动作执行编号：" + current.Serial + "　已确认命中：" + (current.ConfirmedHit ? "是" : "否") +
                "\n持续维持：" + current.SustainTime.ToString("F3") + " 秒 · " + current.SustainLoops + " 次循环　蓄力：" + current.ChargeSeconds.ToString("F3") + " 秒／" + current.ChargeLevel + " 级") +
                "\n战斗模组：" + (string.IsNullOrEmpty(observed.ActiveModuleId) ? "基础动作集" : observed.ActiveModuleId) +
                "　资源：" + observed.Resource.ToString("F1") + "　卡肉：" + observed.FreezeRemaining.ToString("F3") + " 秒　受击硬直：" + observed.ResponseLockRemaining.ToString("F3") + " 秒",
                observed.InputTime, topic: CombatRuntimeTopic.Attack);
            var combo = observed.ComboMemory;
            Add(CombatRuntimeDiagnosticSeverity.Information, combo == null ? "连招记忆：无" : "连招记忆：" + combo.DisplayName +
                " · 已记录第 " + combo.RecordedStage + " 段 · 下一段 " + combo.NextStage + "（" + combo.NextActionId + "）" +
                (combo.IsSuspended ? " · 剩余 " + combo.RemainingSeconds.ToString("F2") + " 秒" : " · 连招进行中"), observed.InputTime, topic: CombatRuntimeTopic.Attack);
            var windows = new List<string>();
            foreach (CombatWindowKind kind in Enum.GetValues(typeof(CombatWindowKind)))
                if (observed.States.Has(kind)) windows.Add(WindowName(kind));
            Add(CombatRuntimeDiagnosticSeverity.Information, "活动判定窗口：" + (windows.Count == 0 ? "无" : string.Join("、", windows)), observed.InputTime, topic: CombatRuntimeTopic.Attack);
            var inputs = observed.Inputs.Records.Where(item => !item.consumed).Reverse().Take(12).ToList();
            Add(CombatRuntimeDiagnosticSeverity.Information, "最近未消费输入（是否有效取决于目标规则的缓存设置）：" + (inputs.Count == 0 ? "无" : "\n" + string.Join("\n", inputs.Select(item =>
                "#" + item.sequence + " · " + item.key + " · " + GestureName(item.gesture) + " · 距今 " + Math.Max(0, observed.InputTime - item.time).ToString("F3") + " 秒"))), observed.InputTime, topic: CombatRuntimeTopic.Attack);
            var cooldowns = observed.AbilityCooldowns.Where(item => item.Remaining > 0).Take(32).ToList();
            Add(CombatRuntimeDiagnosticSeverity.Information, "技能冷却：" + (cooldowns.Count == 0 ? "无" : "\n" + string.Join("\n", cooldowns.Select(item => item.DisplayName + "（" + item.Id + "） · " + item.Remaining.ToString("F2") + " 秒"))) +
                (string.IsNullOrEmpty(observed.LastAbilityFailure) ? "" : "\n最近技能启动失败：" + observed.LastAbilityFailure), observed.InputTime, topic: CombatRuntimeTopic.Attack);
            Add(CombatRuntimeDiagnosticSeverity.Information, observed.GetOpportunityDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.Attack);
            var actor = observed.Context.Self as CombatActionActor;
            if (actor && actor.Team)
                Add(CombatRuntimeDiagnosticSeverity.Information, "队伍控制角色：" + actor.Team.ActiveActor?.name +
                    "（" + actor.Team.ActiveMemberId + "） · 此角色" + (actor.IsDeployed ? "在场" : "在后台"), observed.InputTime, topic: CombatRuntimeTopic.Attack);
        }
        static string GestureName(InputGesture gesture)
        {
            switch (gesture)
            {
                case InputGesture.Press: return "按下";
                case InputGesture.Release: return "松开";
                case InputGesture.Hold: return "按住";
                case InputGesture.Tap: return "点按";
                default: return "输入";
            }
        }
        void PrintBuffSnapshot()
        {
            var snapshot = observed.Effects.Snapshot;
            Add(CombatRuntimeDiagnosticSeverity.Information, snapshot.Effects.Count == 0 ? "当前 Buff：无" : "当前 Buff：\n" +
                string.Join("\n", snapshot.Effects.Take(32).Select(item => item.DisplayName + "（" + item.EffectId + "） · 实例 #" + item.Handle + " · " + item.Stacks + " 层 · " +
                    (item.DurationMode == CombatEffectDurationMode.Infinite ? "持续持有" : "剩余 " + item.Remaining.ToString("F2") + " 秒"))) +
                (snapshot.Effects.Count > 32 ? "\n其余 " + (snapshot.Effects.Count - 32) + " 项未展开" : ""), observed.InputTime, topic: CombatRuntimeTopic.Buff);
            Add(CombatRuntimeDiagnosticSeverity.Information, "有效标签：" + (snapshot.Tags.Count == 0 ? "无" : string.Join("、", snapshot.Tags.Take(64))) +
                (snapshot.Tags.Count > 64 ? "（其余 " + (snapshot.Tags.Count - 64) + " 项未展开）" : ""), observed.InputTime, topic: CombatRuntimeTopic.Buff);
            Add(CombatRuntimeDiagnosticSeverity.Information, "角色属性（基础值 → 当前有效值）：\n" + string.Join("\n", snapshot.Attributes.Take(48).Select(item =>
                observed.Effects.GetAttributeDisplayName(item.Key) + "（" + item.Key + "）：" + (snapshot.BaseAttributes.TryGetValue(item.Key, out float value) ? value : 0).ToString("F2") + " → " + item.Value.ToString("F2"))) +
                (snapshot.Attributes.Count > 48 ? "\n其余 " + (snapshot.Attributes.Count - 48) + " 项未展开" : ""), observed.InputTime, topic: CombatRuntimeTopic.Buff);
        }
        void PrintAnimationSnapshot()
        {
            var driver = selected.animation?.Invoke();
            Add(driver == null ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information,
                driver == null ? "动画驱动尚未就绪或未接入。请检查角色 Animator；动画驱动在角色首次更新后建立。" : driver.GetDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.Animation);
        }
        void PrintEnemySnapshot()
        {
            var brain = observed.EnemyBrain;
            Add(CombatRuntimeDiagnosticSeverity.Information, brain == null ? "敌人行为树：此角色未关联行为树。" : brain.GetDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.EnemyAI);
        }
    }
}
