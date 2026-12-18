using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatTargetPriority { Direction, Nearest }

    [Serializable]
    public sealed class CombatTargetSelectionSettings
    {
        public bool enabled;
        public float distance = 6;
        public float angle = 160;
        public float height = 3;
        public CombatTargetPriority priority;
        public bool preferCurrent = true;
        public bool requireLineOfSight;
        public LayerMask obstacleLayers = ~0;
        public CombatTargetSelectionSettings Copy() => (CombatTargetSelectionSettings)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatAttackTracking
    {
        [HideInInspector] public string id = Guid.NewGuid().ToString("N");
        public bool enabled;
        public float start;
        public float end = .3f;
        public bool rotate = true;
        public float maxTurnDegrees = 90;
        public float turnSpeed = 720;
        public bool approach = true;
        public float stopDistance = 1;
        public float maxCorrectionDistance = 1.5f;
        public float correctionSpeed = 6;
        public CombatAttackTracking Copy() => (CombatAttackTracking)MemberwiseClone();
    }

    public readonly struct CombatTargetCandidate
    {
        public readonly int id;
        public readonly Vector3 position;
        public readonly bool alive, visible;
        public CombatTargetCandidate(int id, Vector3 position, bool alive = true, bool visible = true)
        { this.id = id; this.position = position; this.alive = alive; this.visible = visible; }
    }

    // Selection is independent of scene Physics. The integration layer supplies visibility and candidates.
    public static class CombatTargeting
    {
        public static bool Finite(Vector3 value) => CombatValidation.Finite(value.x) && CombatValidation.Finite(value.y) && CombatValidation.Finite(value.z);
        public static Vector3 Direction(CombatInputDirection input)
        {
            switch (input)
            {
                case CombatInputDirection.Forward: return Vector3.forward;
                case CombatInputDirection.Backward: return Vector3.back;
                case CombatInputDirection.Left: return Vector3.left;
                case CombatInputDirection.Right: return Vector3.right;
                case CombatInputDirection.ForwardLeft: return (Vector3.forward + Vector3.left).normalized;
                case CombatInputDirection.ForwardRight: return (Vector3.forward + Vector3.right).normalized;
                case CombatInputDirection.BackwardLeft: return (Vector3.back + Vector3.left).normalized;
                case CombatInputDirection.BackwardRight: return (Vector3.back + Vector3.right).normalized;
                default: return Vector3.zero;
            }
        }

        public static bool Eligible(CombatTargetSelectionSettings settings, Vector3 origin, Quaternion rotation,
            Vector3 worldDirection, CombatTargetCandidate candidate, out string reason)
        {
            reason = "";
            if (settings == null || !Finite(origin) || !Finite(candidate.position) || !candidate.alive)
            { reason = "目标无效或已死亡"; return false; }
            Vector3 offset = candidate.position - origin;
            if (Mathf.Abs(offset.y) > settings.height) { reason = "目标超过高度差限制"; return false; }
            offset.y = 0;
            if (offset.sqrMagnitude > settings.distance * settings.distance) { reason = "目标超出选敌距离"; return false; }
            var facing = Finite(worldDirection) ? worldDirection : Vector3.zero; facing.y = 0;
            if (facing.sqrMagnitude < .0001f) { facing = rotation * Vector3.forward; facing.y = 0; }
            if (offset.sqrMagnitude > .0001f && Vector3.Angle(facing, offset) > settings.angle * .5f + .0001f)
            { reason = "目标超出选敌角度"; return false; }
            if (settings.requireLineOfSight && !candidate.visible) { reason = "目标被障碍遮挡"; return false; }
            return true;
        }

        public static CombatTargetCandidate? Select(CombatTargetSelectionSettings settings, Vector3 origin,
            Quaternion rotation, Vector3 worldDirection, IReadOnlyList<CombatTargetCandidate> candidates,
            int currentId, out string reason)
        {
            reason = "没有符合距离、角度和高度限制的目标";
            if (settings == null || candidates == null || !Finite(origin)) return null;
            Vector3 facing = Finite(worldDirection) ? worldDirection : Vector3.zero; facing.y = 0;
            if (facing.sqrMagnitude < .0001f) { facing = rotation * Vector3.forward; facing.y = 0; }
            CombatTargetCandidate? best = null; float bestScore = float.PositiveInfinity;
            foreach (var candidate in candidates)
            {
                if (!Eligible(settings, origin, rotation, worldDirection, candidate, out _)) continue;
                if (settings.preferCurrent && currentId != 0 && candidate.id == currentId)
                { reason = "保留当前有效目标"; return candidate; }
                Vector3 offset = candidate.position - origin; offset.y = 0;
                float distance = offset.magnitude;
                float angle = offset.sqrMagnitude < .0001f ? 0 : Vector3.Angle(facing, offset);
                float score = settings.priority == CombatTargetPriority.Nearest ? distance :
                    angle / 180f + distance / Mathf.Max(.001f, settings.distance) * .2f;
                if (score < bestScore - .000001f || Mathf.Abs(score - bestScore) <= .000001f && (!best.HasValue || candidate.id < best.Value.id))
                { best = candidate; bestScore = score; }
            }
            if (best.HasValue) reason = settings.priority == CombatTargetPriority.Nearest ? "已选择距离最近的有效目标" : "已按输入方向或角色朝向选择目标";
            return best;
        }
    }

    // Each window has its own budget for the lifetime of the action instance, including loops.
    public sealed class CombatTrackingSession
    {
        readonly Dictionary<CombatAttackTracking, (float Correction, float Turn)> budgets =
            new Dictionary<CombatAttackTracking, (float Correction, float Turn)>();
        float lastTime;
        public float UsedCorrection { get; private set; }
        public float UsedTurn { get; private set; }
        public string Reason { get; private set; } = "追踪尚未开始";
        public void Reset(float actionTime = 0)
        {
            budgets.Clear();
            lastTime = actionTime;
            UsedCorrection = UsedTurn = 0;
            Reason = "追踪尚未开始";
        }
        public void SetSampleTime(float actionTime) { lastTime = actionTime; }

        internal void Apply(CombatAttackTracking settings, float previous, float actionTime, float seconds,
            Vector3 origin, Quaternion rotation, Vector3? targetPosition, ref Vector3 world, ref float turn)
        {
            if (settings == null) { Reason = "当前不在攻击追踪区间"; return; }
            if (seconds > 0 && actionTime > settings.start && targetPosition.HasValue)
                world = ClampApproach(settings, origin, targetPosition.Value, world);
            SetSampleTime(previous);
            Update(settings, actionTime, seconds, origin + world, rotation * Quaternion.Euler(0, turn, 0),
                targetPosition, out var correction, out float yaw);
            world += correction;
            turn += yaw;
        }

        public void Update(CombatAttackTracking settings, float actionTime, float actionDelta,
            Vector3 origin, Quaternion rotation, Vector3? targetPosition, out Vector3 correction, out float yaw)
        {
            correction = Vector3.zero; yaw = 0;
            float previous = lastTime; lastTime = actionTime;
            if (settings == null || !settings.enabled) { Reason = "本动作未启用攻击追踪"; return; }
            if (!CombatValidation.Finite(actionTime) || !CombatValidation.Finite(actionDelta) || actionDelta <= 0 || !CombatTargeting.Finite(origin))
            { Reason = "动作暂停，未推进追踪"; return; }
            if (!targetPosition.HasValue || !CombatTargeting.Finite(targetPosition.Value)) { Reason = "没有有效目标，保持原动作轨迹"; return; }
            // Clip the time budget to the portion of this sample actually inside the tracking interval.
            float span = actionTime - previous;
            float amount = span > .000001f ? Mathf.Max(0, Mathf.Min(actionTime, settings.end) - Mathf.Max(previous, settings.start)) / span :
                actionTime >= settings.start && actionTime < settings.end ? 1 : 0;
            float seconds = actionDelta * Mathf.Clamp01(amount);
            if (seconds <= 0) { Reason = "当前不在攻击追踪区间"; return; }
            Vector3 offset = targetPosition.Value - origin; offset.y = 0;
            float distance = offset.magnitude;
            if (distance < .0001f) { Reason = "已到达目标位置"; return; }
            budgets.TryGetValue(settings, out var used);
            if (settings.rotate)
            {
                var forward = rotation * Vector3.forward; forward.y = 0;
                float desired = Vector3.SignedAngle(forward, offset, Vector3.up);
                float limit = Mathf.Min(Mathf.Max(0, settings.maxTurnDegrees - used.Turn), settings.turnSpeed * seconds);
                yaw = Mathf.Clamp(desired, -limit, limit);
                float amountTurned = Mathf.Abs(yaw);
                used.Turn += amountTurned;
                UsedTurn += amountTurned;
            }
            if (settings.approach)
            {
                float distanceBudget = Mathf.Max(0, settings.maxCorrectionDistance - used.Correction);
                float amountToMove = Mathf.Min(Mathf.Max(0, distance - settings.stopDistance), Mathf.Min(distanceBudget, settings.correctionSpeed * seconds));
                correction = offset / distance * amountToMove;
                used.Correction += amountToMove;
                UsedCorrection += amountToMove;
            }
            budgets[settings] = used;
            Reason = correction.sqrMagnitude > 0 || Mathf.Abs(yaw) > .0001f ? "按追踪区间与修正上限接近目标" : "已达到停靠距离或本段追踪修正上限";
        }

        public static Vector3 ClampApproach(CombatAttackTracking settings, Vector3 origin, Vector3 target, Vector3 authoredDelta)
        {
            if (settings == null || !settings.enabled || !settings.approach) return authoredDelta;
            var offset = target - origin; offset.y = 0; float distance = offset.magnitude;
            if (distance < .0001f) return authoredDelta;
            var direction = offset / distance; float forward = Vector3.Dot(authoredDelta, direction);
            float allowed = Mathf.Max(0, distance - settings.stopDistance);
            return forward > allowed ? authoredDelta - direction * (forward - allowed) : authoredDelta;
        }
    }

    public static class CombatTargetingValidation
    {
        static bool Nonnegative(float value) => CombatValidation.Finite(value) && value >= 0;
        public static void Validate(CombatActionSet set, List<string> errors)
        {
            var selection = set.targetSelection;
            if (selection != null && (!Nonnegative(selection.distance) || selection.distance <= 0 || !Nonnegative(selection.angle) || selection.angle > 360 ||
                !Nonnegative(selection.height) || !Enum.IsDefined(typeof(CombatTargetPriority), selection.priority))) errors.Add("选敌策略：距离、角度、高度差或优先方式无效");
        }
        public static void ValidateAction(CombatAction action, List<string> errors, string prefix)
        {
            if (action.trackingWindows == null) return;
            var ids = new HashSet<string>();
            for (int i = 0; i < action.trackingWindows.Count; i++)
            {
                var tracking = action.trackingWindows[i];
                if (tracking?.enabled != true) continue;
                string name = prefix + $"攻击追踪第 {i + 1} 段";
                if (string.IsNullOrWhiteSpace(tracking.id) || !ids.Add(tracking.id))
                    errors.Add(name + "标识缺失或重复");
                if (!CombatValidation.Finite(tracking.start) || !CombatValidation.Finite(tracking.end) || tracking.start < 0 || tracking.end <= tracking.start || tracking.end > action.duration)
                    errors.Add(name + "区间超出动作或起止无效");
                if (!Nonnegative(tracking.maxTurnDegrees) || tracking.maxTurnDegrees > 180 || !Nonnegative(tracking.turnSpeed) ||
                    !Nonnegative(tracking.stopDistance) || !Nonnegative(tracking.maxCorrectionDistance) || !Nonnegative(tracking.correctionSpeed))
                    errors.Add(name + "的转向、停靠距离或接近修正上限无效");
            }
        }
    }
}
