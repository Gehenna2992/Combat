using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatActionActor
    {
        CombatTargetSelectionSettings selectionSnapshot;
        bool targetingAvailable;
        CombatActionActor selectedCombatTarget;
        readonly CombatTrackingSession trackingSession = new CombatTrackingSession();
        CombatActionInstance trackingInstance;
        (string Id, string Reason) trackingDiagnostic;
        readonly List<CombatTargetCandidate> targetCandidates = new List<CombatTargetCandidate>();
        readonly Dictionary<int, CombatActionActor> targetActors = new Dictionary<int, CombatActionActor>();
        readonly RaycastHit[] targetOcclusionHits = new RaycastHit[64];
        bool hasWorldTargetDirection;
        Vector3 worldTargetDirection;
        public CombatActionActor CurrentCombatTarget => ValidCombatTarget(selectedCombatTarget) ? selectedCombatTarget : null;
        public string TargetSelectionReason { get; private set; } = "自动选敌未启用";
        public string TrackingReason => trackingSession.Reason;
        public float TrackingCorrectionUsed => trackingSession.UsedCorrection;

        void InitializeTargeting()
        {
            selectionSnapshot = actionSet.targetSelection?.Copy() ?? new CombatTargetSelectionSettings();
            targetingAvailable = selectionSnapshot.enabled;
        }
        void ClearTargeting()
        {
            selectedCombatTarget = null; trackingInstance = null; trackingSession.Reset();
            targetCandidates.Clear(); targetActors.Clear(); hasWorldTargetDirection = false;
            TargetSelectionReason = "角色已退出，选敌状态已清理";
        }
        static bool ValidCombatTarget(CombatActionActor actor) => actor && actor.isActiveAndEnabled && actor.IsDeployed && actor.Runner != null && actor.health > 0;
        internal bool IsFollowPlayer(CombatActionActor candidate) => candidate != this && ValidCombatTarget(candidate) &&
            candidate.playerInput && candidate.gameObject.scene == gameObject.scene && CombatOpponent(candidate);

        internal CombatActionActor FindFollowPlayer(CombatFollowTarget mode)
        {
            CombatActionActor best = null;
            float bestHealth = float.PositiveInfinity, bestDistance = float.PositiveInfinity;
            foreach (var candidate in activeActors)
            {
                if (!IsFollowPlayer(candidate)) continue;
                var offset = candidate.transform.position - transform.position;
                offset.y = 0;
                float distance = offset.sqrMagnitude;
                float ratio = mode == CombatFollowTarget.LowestHealthPlayer
                    ? candidate.health / Mathf.Max(.001f, candidate.Runner.InitialHealth) : 0;
                if (best && (ratio > bestHealth || ratio == bestHealth && (distance > bestDistance ||
                    distance == bestDistance && candidate.GetInstanceID() >= best.GetInstanceID()))) continue;
                best = candidate;
                bestHealth = ratio;
                bestDistance = distance;
            }
            return best;
        }
        ICombatConditionSource ValidManualTarget()
        {
            // Conditions may read a living object even when it is inactive, dead or has no runner.
            // Tracking has a stricter eligibility check; do not apply it to explicit condition sources.
            return conditionTarget is Object unityTarget && !unityTarget ? null : conditionTarget;
        }
        bool TryResolveBoundTarget(out ICombatConditionSource target)
        {
            target = exactConditionTarget ? ValidManualTarget() : enemyTargetDriver ? enemyTargetDriver.ResolveTarget() : null;
            return exactConditionTarget || enemyTargetDriver;
        }
        // The project's movement controller may supply camera-relative world input here.
        public void SetTargetInputDirection(Vector3 direction)
        { if (CombatTargeting.Finite(direction)) { hasWorldTargetDirection = true; direction.y = 0; worldTargetDirection = direction.normalized; } }
        public void ClearTargetInputDirection() { hasWorldTargetDirection = false; worldTargetDirection = Vector3.zero; }
        Vector3 TargetDirection() => playerInput && gameplayInputSuspended ? Vector3.zero : hasWorldTargetDirection ? worldTargetDirection :
            movementReference ? ResolveWorldMovementInput() :
            transform.rotation * CombatTargeting.Direction(Runner?.Inputs.Direction ?? CombatInputDirection.Neutral);

        public void RefreshAutomaticTarget()
        {
            if (Runner == null || !IsDeployed || !targetingAvailable || Runner.Current != null) return;
            SelectCombatTarget();
            Runner.Context.Target = ResolveConditionTarget();
        }
        void SelectCombatTarget()
        {
            if (selectionSnapshot == null) return;
            targetCandidates.Clear(); targetActors.Clear();
            if (selectionSnapshot.requireLineOfSight) Physics.SyncTransforms();
            if (TryResolveBoundTarget(out var boundTarget))
            {
                selectedCombatTarget = null;
                if (boundTarget is CombatActionActor explicitActor && explicitActor != this && ValidCombatTarget(explicitActor) && CombatOpponent(explicitActor))
                {
                    var candidate = new CombatTargetCandidate(explicitActor.GetInstanceID(), explicitActor.transform.position, true, HasTargetSight(explicitActor));
                    if (CombatTargeting.Eligible(selectionSnapshot, transform.position, transform.rotation, TargetDirection(), candidate, out var rejection))
                    { selectedCombatTarget = explicitActor; TargetSelectionReason = "使用显式指定的有效目标"; }
                    else TargetSelectionReason = "指定目标不可追踪：" + rejection;
                }
                else TargetSelectionReason = exactConditionTarget && conditionTarget == null
                    ? "动作机会没有指定目标，保持原动作轨迹" : "指定目标没有有效角色位置，保持原动作轨迹";
                return;
            }
            if (!selectionSnapshot.enabled)
            { selectedCombatTarget = null; TargetSelectionReason = "自动选敌未启用，请由游戏逻辑指定目标"; return; }
            foreach (var actor in activeActors)
            {
                if (actor == this || !ValidCombatTarget(actor) || !CombatOpponent(actor) || (hitLayers.value & (1 << actor.gameObject.layer)) == 0) continue;
                int id = actor.GetInstanceID(); targetActors[id] = actor;
                targetCandidates.Add(new CombatTargetCandidate(id, actor.transform.position, true, HasTargetSight(actor)));
            }
            int currentId = ValidManualTarget() is CombatActionActor manual && manual != this ? manual.GetInstanceID() :
                CurrentCombatTarget ? CurrentCombatTarget.GetInstanceID() : 0;
            var result = CombatTargeting.Select(selectionSnapshot, transform.position, transform.rotation, TargetDirection(), targetCandidates, currentId, out var reason);
            selectedCombatTarget = result.HasValue && targetActors.TryGetValue(result.Value.id, out var selected) ? selected : null;
            TargetSelectionReason = reason;
        }
        bool HasTargetSight(CombatActionActor actor)
        {
            if (!selectionSnapshot.requireLineOfSight) return true;
            Vector3 origin = transform.position + Vector3.up * .9f;
            Vector3 offset = actor.transform.position + Vector3.up * .9f - origin;
            if (offset.sqrMagnitude < .0001f) return true;
            int count = Physics.RaycastNonAlloc(origin, offset.normalized, targetOcclusionHits, offset.magnitude,
                selectionSnapshot.obstacleLayers, QueryTriggerInteraction.Ignore);
            if (count == targetOcclusionHits.Length) return false;
            for (int i = 0; i < count; i++)
            {
                var collider = targetOcclusionHits[i].collider;
                if (!collider) continue;
                var hitActor = collider.GetComponentInParent<CombatActionActor>();
                if (hitActor == this || hitActor == actor) continue;
                return false;
            }
            return true;
        }
        void BeginTracking(CombatActionInstance instance)
        {
            trackingInstance = instance; trackingDiagnostic = default; trackingSession.Reset(instance.Time);
            if (instance.IsReaction) return;
            bool hasTracking = instance.Definition.HasAttackTracking;
            if (selectionSnapshot.enabled || hasTracking)
            { SelectCombatTarget(); Runner.Context.Target = ResolveConditionTarget(); }
            if (!hasTracking) return;
            Runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Movement, instance, "tracking",
                "攻击追踪：" + TargetSelectionReason + (CurrentCombatTarget ? "；目标「" + CurrentCombatTarget.name + "」" : "；保持原动作轨迹"));
        }
        void ApplyTargetTracking(CombatActionInstance instance, ref Vector3 world, ref float turn)
        {
            if (instance.IsReaction || !instance.Definition.HasAttackTracking) return;
            if (trackingInstance != instance) BeginTracking(instance);
            float previous = Runner.MotionSampleStart;
            var settings = instance.Definition.ActiveTrackingWindow(previous);
            Vector3? targetPosition = null;
            if (ValidCombatTarget(selectedCombatTarget))
            {
                var candidate = new CombatTargetCandidate(selectedCombatTarget.GetInstanceID(), selectedCombatTarget.transform.position, true, HasTargetSight(selectedCombatTarget));
                // Keep the chosen actor for this action; leaving the distance/height or visibility limits ends correction.
                Vector3 offset = candidate.position - transform.position; float height = Mathf.Abs(offset.y); offset.y = 0;
                if (height <= selectionSnapshot.height && offset.sqrMagnitude <= selectionSnapshot.distance * selectionSnapshot.distance &&
                    (!selectionSnapshot.requireLineOfSight || candidate.visible)) targetPosition = candidate.position;
            }
            TargetSelectionReason = targetPosition.HasValue ? "保持本动作选定的目标" :
                !selectedCombatTarget ? "没有符合选敌限制的目标，保持原动作轨迹" :
                !ValidCombatTarget(selectedCombatTarget) ? "本动作目标已死亡或禁用，停止追踪" : "本动作目标已越距、越高或被遮挡，停止追踪";
            trackingSession.Apply(settings, previous, instance.Time, Runner.MotionSampleDelta, transform.position,
                transform.rotation, targetPosition, ref world, ref turn);
            var diagnostic = (Id: settings?.id ?? "tracking", Reason: TargetSelectionReason + "；" + trackingSession.Reason);
            if (trackingDiagnostic != diagnostic)
            {
                trackingDiagnostic = diagnostic;
                Runner.RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory.Movement, instance, diagnostic.Id, "攻击追踪：" + diagnostic.Reason);
            }
        }
    }
}
