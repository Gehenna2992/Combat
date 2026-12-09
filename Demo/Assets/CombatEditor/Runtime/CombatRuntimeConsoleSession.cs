using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace CombatEditor
{
    public readonly struct CombatRuntimeConsoleLine
    {
        public double Time { get; }
        public CombatRuntimeDiagnosticSeverity Severity { get; }
        public string Message { get; }
        public string Detail { get; }
        public CombatRuntimeTopic Topic { get; }
        public string DisplayMessage => Topic == CombatRuntimeTopic.All ? Message : "【" + CombatRuntimeConsoleSession.TopicName(Topic) + "】" + Message;
        public CombatRuntimeConsoleLine(double time, CombatRuntimeDiagnosticSeverity severity, string message, string detail = "", CombatRuntimeTopic topic = CombatRuntimeTopic.All)
        { Time = time; Severity = severity; Message = message; Detail = detail; Topic = topic; }
    }

    /// <summary>Read-only command and bounded diagnostic collection, independent of the game UI.</summary>
    public sealed partial class CombatRuntimeConsoleSession : IDisposable
    {
        sealed class Target
        {
            public int id;
            public string name;
            public bool player;
            public Func<CombatActionRunner> runner;
            public Func<CombatAnimationDriver> animation;
            public Func<CombatLocomotionController> locomotion;
            public Func<Vector3> position;
            public CombatActionRunner speedRunner;
            public Vector3 speedPosition;
            public double speedTime, speedSampleSeconds;
            public float speed;
        }

        const int MaximumMessageLength = 4096;
        readonly Dictionary<int, Target> targets = new Dictionary<int, Target>();
        readonly List<CombatRuntimeConsoleLine> lines = new List<CombatRuntimeConsoleLine>();
        readonly int capacity;
        Target selected;
        CombatActionRunner observed;
        bool previousDetailed;
        CombatRuntimeDiagnosticCategory previousCategories;
        long lastSequence;
        double lastObservedTime;
        bool disposed;
        public IReadOnlyList<CombatRuntimeConsoleLine> Lines => lines;
        public int Revision { get; private set; }
        public int ClearRevision { get; private set; }
        public int? SelectedTargetId => selected?.id;
        public bool IsTracking => selected != null;
        public CombatRuntimeTopic Topic { get; private set; }
        public string TargetSummary
        {
            get
            {
                if (selected == null) return "尚未跟踪角色，输入 \\CharactorInfo 开始";
                var runner = selected.runner();
                return selected.name + "（编号 " + selected.id + "） · " + ViewName(View) + " · " +
                    (runner == null ? "执行器尚未就绪" : "当前动作：" + (runner.Current?.Definition.displayName ?? "待机"));
            }
        }

        public CombatRuntimeConsoleSession(int capacity = 500)
        { this.capacity = Math.Max(8, Math.Min(5000, capacity)); }

        public void Register(int id, string name, bool playerInput, Func<CombatActionRunner> getRunner, Func<CombatAnimationDriver> getAnimation = null,
            Func<CombatLocomotionController> getLocomotion = null, Func<Vector3> getPosition = null)
        {
            if (disposed || getRunner == null) return;
            if (!targets.TryGetValue(id, out var target)) targets.Add(id, target = new Target { id = id });
            target.name = string.IsNullOrWhiteSpace(name) ? "未命名角色" : name;
            if (target.name.Length > 256) target.name = target.name.Substring(0, 256) + "…";
            target.player = playerInput;
            target.runner = getRunner;
            target.animation = getAnimation;
            target.locomotion = getLocomotion;
            target.position = getPosition;
            SampleSpeed(target);
        }

        public void Unregister(int id)
        {
            if (!targets.TryGetValue(id, out var target)) return;
            if (selected == target)
            {
                Add(CombatRuntimeDiagnosticSeverity.Warning, "跟踪角色「" + target.name + "」已离开场景或被禁用，已停止跟踪。请重新选择角色。", observed?.InputTime ?? 0);
                StopTracking();
            }
            targets.Remove(id);
        }

        public void Execute(string command)
        {
            if (disposed || string.IsNullOrWhiteSpace(command)) return;
            Poll();
            string text = command.Trim();
            Add(CombatRuntimeDiagnosticSeverity.Information, "> " + text);
            text = text.TrimStart('\\', '/');
            int split = 0;
            while (split < text.Length && !char.IsWhiteSpace(text[split])) split++;
            string key = text.Substring(0, split).ToLowerInvariant();
            string argument = text.Substring(split).Trim();
            if (argument.Length >= 2 && argument[0] == '"' && argument[argument.Length - 1] == '"')
                argument = argument.Substring(1, argument.Length - 2);
            var definition = FindCommand(key);
            if (definition?.view != null)
            { Select(argument, definition.view.Value); return; }
            switch (definition?.name)
            {
                case "Snapshot":
                    if (selected == null) Add(CombatRuntimeDiagnosticSeverity.Warning, "尚未跟踪角色，请先使用查看命令选择角色。");
                    else { Poll(); PrintSnapshot(); }
                    break;
                case "Off":
                    StopTracking(); Add(CombatRuntimeDiagnosticSeverity.Information, "已停止角色跟踪，并恢复原有诊断设置。"); break;
                case "Characters":
                    ListTargets(); break;
                case "Help":
                    PrintHelp(argument);
                    break;
                case "Clear": Clear(); break;
                case "Close": CloseRequested = true; break;
                default:
                    Add(CombatRuntimeDiagnosticSeverity.Warning, "未知命令「" + key + "」。输入 \\Help 查看可用命令。"); break;
            }
        }

        public bool CloseRequested { get; private set; }
        public void AcknowledgeClose() => CloseRequested = false;

        void Select(string argument, CombatRuntimeConsoleView view)
        {
            var topic = ViewTopic(view);
            if (string.Equals(argument, "off", StringComparison.OrdinalIgnoreCase) || argument == "停止")
            { StopTracking(); Add(CombatRuntimeDiagnosticSeverity.Information, "已停止角色跟踪，并恢复原有诊断设置。"); return; }
            Target target;
            if (argument.Length == 0)
            {
                target = selected;
                if (view == CombatRuntimeConsoleView.Speed && target?.player != true) target = null;
                if (RequiresBrain(view) && target?.runner()?.EnemyBrain == null) target = null;
                if (target == null)
                {
                    var available = targets.Values.Where(item => item.runner() != null).OrderBy(item => item.id).ToList();
                    var players = available.Where(item => item.player).ToList();
                    var candidates = RequiresBrain(view) ? available.Where(item => item.runner().EnemyBrain != null).ToList() :
                        view == CombatRuntimeConsoleView.Speed || players.Count > 0 ? players : available;
                    if (candidates.Count != 1)
                    {
                        Add(CombatRuntimeDiagnosticSeverity.Warning, candidates.Count == 0
                            ? topic == CombatRuntimeTopic.EnemyAI ? "场景中没有已关联行为树的战斗角色。敌人行为树创建后会自动关联其执行器。" :
                                view == CombatRuntimeConsoleView.Speed ? "场景中没有已启用的玩家角色。可使用 /Speed 编号 查看指定角色。" : "场景中没有已启用且已配置动作集的战斗角色。"
                            : "存在多个候选角色，请使用 \\" + ViewCommand(view) + " 编号 选择跟踪对象。");
                        ListTargets(); return;
                    }
                    target = candidates[0];
                }
            }
            else if (int.TryParse(argument, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && targets.TryGetValue(id, out var byId)) target = byId;
            else
            {
                var named = targets.Values.Where(item => string.Equals(item.name, argument, StringComparison.OrdinalIgnoreCase)).ToList();
                if (named.Count != 1)
                {
                    Add(CombatRuntimeDiagnosticSeverity.Warning, named.Count == 0
                        ? "找不到角色「" + argument + "」，请查看角色列表。"
                        : "角色名称「" + argument + "」重复，请使用编号选择。");
                    ListTargets(); return;
                }
                target = named[0];
            }
            if (target.runner() == null)
            { Add(CombatRuntimeDiagnosticSeverity.Warning, "角色「" + target.name + "」执行器尚未就绪，请检查动作集配置。仍保留当前跟踪对象。"); return; }
            if (RequiresBrain(view) && target.runner().EnemyBrain == null)
            { Add(CombatRuntimeDiagnosticSeverity.Warning, "角色「" + target.name + "」未关联行为树，仍保留当前跟踪对象。可用 \\EnemyAI 自动选择有行为树的角色。"); return; }
            if (selected != target)
            {
                StopTracking(); selected = target; Topic = topic; View = view;
                Bind(target.runner());
                Add(CombatRuntimeDiagnosticSeverity.Information, "开始跟踪「" + target.name + "」（编号 " + target.id + "） · " + ViewName(View) + "。关闭窗口后仍会在后台记录；使用 off 停止跟踪。", observed.InputTime);
            }
            else
            {
                Poll();
                if (View != view)
                {
                    Topic = topic; View = view;
                    lastSequence = observed?.DiagnosticSequence ?? 0;
                    ConfigureRunnerDiagnostics();
                    RefreshDomains();
                    Add(CombatRuntimeDiagnosticSeverity.Information, "查看范围已切换为「" + ViewName(View) + "」。已有记录保留，后续只收集此范围的新记录。");
                }
            }
            Poll();
            PrintSnapshot();
        }

        void ListTargets()
        {
            if (targets.Count == 0)
            { Add(CombatRuntimeDiagnosticSeverity.Information, "当前场景没有已注册的战斗角色。"); return; }
            foreach (var target in targets.Values.OrderBy(item => item.id))
                Add(CombatRuntimeDiagnosticSeverity.Information, "编号 " + target.id + " · " + target.name +
                    (target.player ? " · 玩家输入" : " · 非玩家输入") + (target.runner()?.EnemyBrain != null ? " · 已关联行为树" : "") + (target.runner() == null ? " · 执行器未就绪" : ""));
        }

        void Bind(CombatActionRunner runner)
        {
            Restore();
            observed = runner;
            reportedSpeed = float.NaN;
            lastSequence = 0;
            if (observed == null) return;
            previousDetailed = observed.DetailedDiagnosticsEnabled;
            previousCategories = observed.EnabledDiagnosticCategories;
            ConfigureRunnerDiagnostics();
            lastObservedTime = observed.InputTime;
            RefreshDomains();
        }

        void Restore()
        {
            RestoreDomains();
            if (observed != null)
            { lastObservedTime = observed.InputTime; observed.DetailedDiagnosticsEnabled = previousDetailed; observed.EnabledDiagnosticCategories = previousCategories; }
            observed = null;
        }

        public void StopTracking()
        { Poll(); Restore(); selected = null; lastSequence = 0; }

        public void Poll()
        {
            if (disposed) return;
            foreach (var target in targets.Values) SampleSpeed(target);
            if (selected == null) return;
            var collected = new List<PendingRecord>();
            CollectRunner(collected);
            CollectDomains(collected);
            var runner = selected.runner();
            if (runner != observed)
            {
                Bind(runner);
                Add(runner == null ? CombatRuntimeDiagnosticSeverity.Warning : CombatRuntimeDiagnosticSeverity.Information,
                    runner == null ? "角色执行器暂不可用，等待恢复。" : "角色执行器已重建，继续跟踪新的执行记录。", runner?.InputTime ?? 0);
                if (View == CombatRuntimeConsoleView.Speed && runner != null) PrintSpeed(true);
            }
            RefreshDomains();
            CollectRunner(collected);
            CollectDomains(collected);
            foreach (var item in collected.OrderBy(item => item.order)) Add(item.severity, item.message, item.time, item.detail, item.topic);
            if (View == CombatRuntimeConsoleView.Speed && observed != null) PrintSpeed(false);
        }

        void CollectRunner(List<PendingRecord> collected)
        {
            if (observed == null) return;
            bool first = true;
            foreach (var item in observed.Diagnostics)
            {
                if (item.Sequence <= lastSequence) continue;
                if ((Includes(CombatRuntimeTopic.Attack) || Includes(CombatRuntimeTopic.Buff)) && first && item.Sequence > lastSequence + 1)
                    collected.Add(new PendingRecord(item.Order - 1, item.Time, CombatRuntimeDiagnosticSeverity.Warning, Topic,
                        "运行记录量较大，较早的 " + (item.Sequence - lastSequence - 1) + " 条记录已被覆盖。", ""));
                first = false;
                if (IncludesRecord(item.Topic, item.Category))
                {
                    string detail = "动作标识：" + (string.IsNullOrEmpty(item.ActionId) ? "无" : item.ActionId) +
                        "　动作执行编号：" + item.Serial + "　请求编号：" + item.RequestId +
                        "\n关联配置标识：" + (string.IsNullOrEmpty(item.TransitionId) ? "无" : item.TransitionId) + "　记录编号：" + item.Sequence +
                        "\n来源时钟：执行器输入时钟";
                    collected.Add(new PendingRecord(item.Order, item.Time, item.Severity, item.Topic, item.Message, detail));
                }
                lastSequence = item.Sequence;
            }
        }

        void PrintSnapshot()
        {
            if (observed == null) return;
            if (PrintScopeSnapshot()) return;
            if (Topic == CombatRuntimeTopic.All) PrintOverview();
            if (Includes(CombatRuntimeTopic.Attack)) PrintAttackSnapshot();
            if (Includes(CombatRuntimeTopic.Buff)) PrintBuffSnapshot();
            if (Includes(CombatRuntimeTopic.Animation)) PrintAnimationSnapshot();
            if (Includes(CombatRuntimeTopic.EnemyAI)) PrintEnemySnapshot();
            if (View == CombatRuntimeConsoleView.All)
            {
                Add(CombatRuntimeDiagnosticSeverity.Information, observed.GetAbilityDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.Attack);
                Add(CombatRuntimeDiagnosticSeverity.Information, observed.GetHitDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.Attack);
                Add(CombatRuntimeDiagnosticSeverity.Information, observed.GetDefenseDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.Attack);
                Add(CombatRuntimeDiagnosticSeverity.Information, observed.GetSustainDiagnosticSnapshot(), observed.InputTime, topic: CombatRuntimeTopic.Attack);
                PrintFeedbackSnapshot();
            }
        }

        void PrintOverview()
        {
            var current = observed.Current;
            Add(CombatRuntimeDiagnosticSeverity.Information, "角色状态 · " + selected.name +
                "\n当前动作：" + (current == null ? "待机" : current.Definition.displayName + "（" + current.Definition.id + "） · " + current.Time.ToString("F3") + " 秒 · " + Phase(current.Phase)) +
                "\n战斗模组：" + (string.IsNullOrEmpty(observed.ActiveModuleId) ? "基础动作集" : observed.ActiveModuleId) +
                "　生命：" + observed.Effects.GetBase(CombatAttributeKeys.Health).ToString("F1") + "　资源：" + observed.Resource.ToString("F1") +
                "　卡肉剩余：" + observed.FreezeRemaining.ToString("F3") + " 秒", observed.InputTime);
        }

        static string WindowName(CombatWindowKind kind)
        {
            switch (kind)
            {
                case CombatWindowKind.Hit: return "命中";
                case CombatWindowKind.Invulnerable: return "无敌";
                case CombatWindowKind.Block: return "格挡";
                case CombatWindowKind.Parry: return "弹反";
                case CombatWindowKind.PerfectDodge: return "完美闪避";
                default: return "其他判定";
            }
        }

        static string Phase(CombatActionPhase phase)
        {
            switch (phase)
            {
                case CombatActionPhase.Sustain: return "持续维持";
                case CombatActionPhase.Exit: return "退出阶段";
                default: return "进入阶段";
            }
        }

        public void Report(CombatRuntimeDiagnosticSeverity severity, string message, string detail = "")
        { if (!disposed) Add(severity, message, double.NaN, detail); }

        void Add(CombatRuntimeDiagnosticSeverity severity, string message, double time = double.NaN, string detail = "", CombatRuntimeTopic topic = CombatRuntimeTopic.All)
        {
            if (double.IsNaN(time)) time = observed?.InputTime ?? lastObservedTime;
            if (message == null) message = "";
            if (message.Length > MaximumMessageLength) message = message.Substring(0, MaximumMessageLength) + "…（内容已截断）";
            if (detail == null) detail = "";
            if (detail.Length > MaximumMessageLength) detail = detail.Substring(0, MaximumMessageLength) + "…（内容已截断）";
            if (lines.Count >= capacity) lines.RemoveAt(0);
            lines.Add(new CombatRuntimeConsoleLine(time, severity, message, detail, topic));
            Revision++;
        }

        public void Clear()
        {
            Poll();
            lines.Clear();
            if (observed != null) lastSequence = observed.DiagnosticSequence;
            ClearDomainCursors();
            ClearRevision++;
            Revision++;
        }

        public string CopyText()
        {
            var builder = new StringBuilder();
            foreach (var line in lines)
                builder.Append('[').Append(line.Time.ToString("F3", CultureInfo.InvariantCulture)).Append("秒] ")
                    .Append(SeverityName(line.Severity)).Append(" · ").AppendLine(line.DisplayMessage)
                    .AppendLine(string.IsNullOrEmpty(line.Detail) ? "" : line.Detail);
            return builder.ToString();
        }

        public static string SeverityName(CombatRuntimeDiagnosticSeverity severity)
        {
            switch (severity)
            {
                case CombatRuntimeDiagnosticSeverity.Warning: return "警告";
                case CombatRuntimeDiagnosticSeverity.Error: return "错误";
                default: return "信息";
            }
        }

        public void Dispose()
        { if (disposed) return; StopTracking(); targets.Clear(); disposed = true; }
    }
}
