using System;
using System.Collections.Generic;
using System.Threading;

namespace CombatEditor
{
    public enum CombatRuntimeTopic { All, Attack, Buff, Animation, EnemyAI }

    [Flags]
    public enum CombatRuntimeDiagnosticCategory
    {
        None = 0, Input = 1, Combo = 2, Ability = 4, Cooldown = 8,
        Hit = 16, Defense = 32, Attribute = 64, Tag = 128,
        Movement = 256, Blackboard = 512, Feedback = 1024, Sustain = 2048,
        All = 4095
    }

    public readonly struct CombatRuntimeStateRecord
    {
        public long Sequence { get; }
        public long Order { get; }
        public double Time { get; }
        public CombatRuntimeDiagnosticSeverity Severity { get; }
        public string Message { get; }
        public string Detail { get; }
        public string SourceId { get; }
        public CombatRuntimeDiagnosticCategory Category { get; }
        internal CombatRuntimeStateRecord(long sequence, double time, CombatRuntimeDiagnosticSeverity severity, string message, string detail,
            CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None, string sourceId = "")
        { Sequence = sequence; Order = CombatRuntimeRecordOrder.Next(); Time = time; Severity = severity; Message = message ?? ""; Detail = detail ?? ""; Category = category; SourceId = sourceId ?? ""; }
    }

    internal static class CombatRuntimeRecordOrder
    {
        static long order;
        internal static long Next() => Interlocked.Increment(ref order);
    }

    /// <summary>Bounded, opt-in observations. Recording never invokes gameplay callbacks.</summary>
    public sealed class CombatRuntimeRecordBuffer
    {
        readonly Queue<CombatRuntimeStateRecord> records = new Queue<CombatRuntimeStateRecord>();
        const int Capacity = 256;
        public bool Enabled { get; set; }
        public long Sequence { get; private set; }
        public IEnumerable<CombatRuntimeStateRecord> Records => records;
        internal void Record(double time, CombatRuntimeDiagnosticSeverity severity, string message, string detail = "",
            CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None, string sourceId = "")
        {
            if (!Enabled) return;
            records.Enqueue(new CombatRuntimeStateRecord(++Sequence, time, severity, Bound(message), Bound(detail), category, Bound(sourceId)));
            while (records.Count > Capacity) records.Dequeue();
        }
        static string Bound(string text) => text == null ? "" : text.Length <= 4096 ? text : text.Substring(0, 4096) + "…（内容已截断）";
    }
}
