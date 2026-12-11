using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    /// <summary>A detached view of the remembered, successfully recorded combo progress.</summary>
    public sealed class CombatComboMemorySnapshot
    {
        public string GroupId { get; internal set; }
        public string DisplayName { get; internal set; }
        public int RecordedStage { get; internal set; }
        public int NextStage { get; internal set; }
        public string NextActionId { get; internal set; }
        public string ModuleId { get; internal set; }
        public bool IsSuspended { get; internal set; }
        public double ExpiresAt { get; internal set; }
        public float RemainingSeconds { get; internal set; }
    }

    public sealed partial class CombatActionRunner
    {
        readonly Dictionary<string, CombatComboGroup> comboGroups = new Dictionary<string, CombatComboGroup>(StringComparer.Ordinal);
        readonly Dictionary<string, Dictionary<int, CombatAction>> comboStages = new Dictionary<string, Dictionary<int, CombatAction>>(StringComparer.Ordinal);
        string rememberedComboId;
        string rememberedComboModule;
        int rememberedComboStage;
        bool comboSuspended;
        double comboExpiresAt;
        long comboRecordedSerial;

        public CombatComboMemorySnapshot ComboMemory
        {
            get
            {
                if (!TryRememberedCombo(out var group, out var next)) return null;
                return new CombatComboMemorySnapshot
                {
                    GroupId = group.id, DisplayName = group.displayName,
                    RecordedStage = rememberedComboStage, NextStage = rememberedComboStage + 1,
                    NextActionId = next.id, ModuleId = rememberedComboModule, IsSuspended = comboSuspended,
                    ExpiresAt = comboSuspended ? comboExpiresAt : double.PositiveInfinity,
                    RemainingSeconds = comboSuspended ? (float)Math.Max(0, comboExpiresAt - InputTime) : group.memorySeconds
                };
            }
        }

        void InitializeCombo(CombatActionSet set)
        {
            var all = new List<CombatAction>(definitions.Values);
            foreach (var group in CombatComboValidation.CollectGroups(set, all, new List<string>()))
            {
                var copy = group.Copy();
                comboGroups.Add(copy.id, copy);
                comboStages.Add(copy.id, new Dictionary<int, CombatAction>());
            }
            foreach (var action in definitions.Values)
                if (!string.IsNullOrEmpty(action.comboGroupId) && comboStages.TryGetValue(action.comboGroupId, out var stages))
                {
                    stages.Add(action.comboStage, action);
                    action.transitions = CombatComboRules.EffectiveTransitions(action, comboGroups[action.comboGroupId]);
                }
        }

        bool TryRememberedCombo(out CombatComboGroup group, out CombatAction next)
        {
            group = null; next = null;
            return rememberedComboId != null && comboGroups.TryGetValue(rememberedComboId, out group) &&
                comboStages[group.id].TryGetValue(rememberedComboStage + 1, out next) &&
                (!comboSuspended || InputTime < comboExpiresAt);
        }

        public void ClearComboMemory(string reason = "手动清空连招记忆")
        {
            if (evaluatingConditions > 0) { conditionMutationAttempted = true; return; }
            if (rememberedComboId == null) return;
            mutationVersion++;
            ClearRememberedCombo(reason);
        }

        void ClearRememberedCombo(string reason)
        {
            if (rememberedComboId == null) return;
            string name = comboGroups.TryGetValue(rememberedComboId, out var group) ? group.displayName : rememberedComboId;
            rememberedComboId = null; rememberedComboModule = null; rememberedComboStage = 0;
            comboSuspended = false; comboExpiresAt = 0;
            // Hooks execute inside action commits. Queue diagnostics without dispatching reentrant callbacks.
            AddTrace(CombatTraceKind.Completed, Current?.Definition.id, null, 0, Current?.Serial ?? 0,
                "连招记忆清空：" + name + "，" + reason, false, category: CombatRuntimeDiagnosticCategory.Combo);
        }

        void AdvanceComboClock()
        {
            if (rememberedComboId != null && comboSuspended && InputTime >= comboExpiresAt)
                ClearRememberedCombo("记忆时限已到");
        }

        void OnComboModuleChanged(string oldModuleId)
        {
            if (oldModuleId != ActiveModuleId && rememberedComboId != null &&
                comboGroups.TryGetValue(rememberedComboId, out var group) && group.resetOnModuleChange)
                ClearRememberedCombo("战斗模组已切换");
        }

        void OnComboActionStarted(CombatActionInstance instance, string oldModuleId)
        {
            AdvanceComboClock();
            OnComboModuleChanged(oldModuleId);
            var action = instance.Definition;
            if (!string.IsNullOrEmpty(action.comboGroupId) && comboGroups.ContainsKey(action.comboGroupId))
            {
                if (rememberedComboId != null && rememberedComboId != action.comboGroupId)
                    ClearRememberedCombo("进入其他连招组");
                if (rememberedComboId == action.comboGroupId) comboSuspended = false;
                if (action.comboRecordMode == CombatComboRecordMode.Started) RecordComboStage(instance);
                return;
            }
            comboGroups.TryGetValue(rememberedComboId ?? "", out var rememberedGroup);
            if (CombatComboRules.ResolveMemoryPolicy(action, rememberedGroup) == CombatComboMemoryPolicy.Clear)
                ClearRememberedCombo("动作“" + action.displayName + "”清空连招");
        }

        void OnComboActionFinished(CombatActionInstance instance, bool completed)
        {
            // Motion and hit callbacks may synchronously replace the sampled action.
            // Preserve milestones already reached before the replacement can apply its memory policy.
            UpdateComboProgress(instance, instance.Time, instance.Time);
            if (completed && instance.Definition.comboRecordMode == CombatComboRecordMode.Completed)
                RecordComboStage(instance);
            if (rememberedComboId == instance.Definition.comboGroupId && rememberedComboId != null)
            {
                comboSuspended = true;
                comboExpiresAt = InputTime + comboGroups[rememberedComboId].memorySeconds;
            }
        }

        void UpdateComboProgress(CombatActionInstance instance, float oldTime, float nextTime)
        {
            if (instance == null || instance.Serial == comboRecordedSerial || string.IsNullOrEmpty(instance.Definition.comboGroupId)) return;
            var action = instance.Definition;
            if (action.comboRecordMode == CombatComboRecordMode.HitConfirmed && instance.ConfirmedHit ||
                action.comboRecordMode == CombatComboRecordMode.TimelinePoint && nextTime >= action.comboRecordTime)
                RecordComboStage(instance);
        }

        void RecordComboStage(CombatActionInstance instance)
        {
            if (instance.ModuleId != ActiveModuleId || instance.Serial == comboRecordedSerial ||
                string.IsNullOrEmpty(instance.Definition.comboGroupId) ||
                !comboGroups.TryGetValue(instance.Definition.comboGroupId, out var group)) return;
            comboRecordedSerial = instance.Serial;
            int stage = instance.Definition.comboStage;
            if (!comboStages[group.id].ContainsKey(stage + 1))
            {
                ClearRememberedCombo("连招最后一段已记录");
                return;
            }
            rememberedComboId = group.id; rememberedComboStage = stage; rememberedComboModule = instance.ModuleId;
            comboSuspended = false; comboExpiresAt = 0;
            AddTrace(CombatTraceKind.Committed, instance.Definition.id, null, instance.RequestId, instance.Serial,
                "连招进度：" + group.displayName + "，已记录第 " + stage + " 段，下次恢复第 " + (stage + 1) + " 段", false,
                category: CombatRuntimeDiagnosticCategory.Combo);
        }

        bool TryGetComboResume(out ActionTransition edge, out CombatInputHistory.Record record)
        {
            edge = null; record = null;
            if (!TryRememberedCombo(out var group, out var next) || !IsActionAvailable(next.id, ActiveModuleId)) return false;
            var current = Current;
            var resumeRange = new Vector2(0, next.duration);
            if (current != null)
            {
                var action = current.Definition;
                // Ordinary combo edges still own their cancel windows and hit-confirmation requirements.
                if (action.comboGroupId == group.id) return false;
                bool hasWindow = CombatComboRules.TryGetResumeWindow(action, group, out resumeRange);
                if (!hasWindow || current.Time < resumeRange.x || current.Time > resumeRange.y)
                {
                    if (DetailedDiagnosticsEnabled)
                    {
                        var blocked = ComboResumeEdge(group, next, resumeRange);
                        if (Inputs.Match(blocked, InputTime, current.StartedAt, out var blockedRecord))
                            RecordRuleSkipped(blocked, current, blockedRecord?.sequence ?? 0,
                                hasWindow ? "combo-resume-window-closed" : "combo-resume-not-allowed",
                                hasWindow ? "连招记忆仍有效，但当前动作的连招恢复窗口尚未开放或已经结束" :
                                "连招记忆仍有效，但当前动作没有允许连招恢复的窗口");
                    }
                    return false;
                }
            }
            edge = ComboResumeEdge(group, next, resumeRange);
            if (MatchInput(edge, current?.StartedAt ?? InputTime, current, out record)) return true;
            edge = null;
            return false;
        }

        ActionTransition ComboResumeEdge(CombatComboGroup group, CombatAction next, Vector2 resumeRange)
            => new ActionTransition
            {
                id = "combo-resume-" + group.id,
                displayName = "恢复“" + group.displayName + "”第 " + (rememberedComboStage + 1) + " 段",
                targetId = next.id, priority = group.priority, bufferSeconds = group.bufferSeconds,
                blendSeconds = group.blendSeconds,
                start = resumeRange.x,
                end = resumeRange.y,
                sequence = new List<InputToken> { group.resumeInput.Copy() }
            };
    }
}
