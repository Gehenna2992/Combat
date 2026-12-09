using UnityEngine;
using UnityEditor;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview
    {
        Vector3 simulationTargetOffset, simulationTargetVelocity;
        public Vector3 SimulationTargetOffset => simulationTargetOffset;
        public Vector3 SimulationTargetVelocity => simulationTargetVelocity;
        Vector3 SimulationTargetBase => Vector3.forward * distance + simulationTargetOffset;

        public void SetSimulationTargetOffset(Vector3 value)
        {
            if (!Finite(value)) return;
            var delta = value - simulationTargetOffset; simulationTargetOffset = value;
            if (World != null)
            {
                World.target.position += delta;
                if (target) target.transform.SetPositionAndRotation(World.target.position, World.target.rotation);
            }
            else if (pose != null) Seek(pose, Cursor);
            else if (target) target.transform.position += delta;
        }

        public void SetSimulationTargetVelocity(Vector3 value)
        { if (Finite(value)) simulationTargetVelocity = value; }

        void AdvanceSimulationTarget(float delta)
        {
            if (World == null || !CombatValidation.Finite(delta) || delta <= 0 || World.target.health <= 0) return;
            World.target.position += simulationTargetVelocity * delta;
        }

        // Rotating GUI textures can transform Unity's group clip, so clip projected
        // segments explicitly and keep their whole stroke inside the viewport.
        static bool ClipTargetingLine(Rect viewport, ref Vector2 a, ref Vector2 b, float width)
        {
            if (!CombatValidation.Finite(a.x) || !CombatValidation.Finite(a.y) ||
                !CombatValidation.Finite(b.x) || !CombatValidation.Finite(b.y) ||
                !CombatValidation.Finite(width) || width <= 0 || viewport.width <= width || viewport.height <= width) return false;
            float inset = width * .5f + .5f;
            float left = viewport.xMin + inset, right = viewport.xMax - inset;
            float top = viewport.yMin + inset, bottom = viewport.yMax - inset;
            var delta = b - a; float enter = 0, exit = 1;
            bool Edge(float direction, float distance)
            {
                if (Mathf.Abs(direction) < .000001f) return distance >= 0;
                float parameter = distance / direction;
                if (direction < 0) { if (parameter > exit) return false; enter = Mathf.Max(enter, parameter); }
                else { if (parameter < enter) return false; exit = Mathf.Min(exit, parameter); }
                return true;
            }
            if (!Edge(-delta.x, a.x - left) || !Edge(delta.x, right - a.x) ||
                !Edge(-delta.y, a.y - top) || !Edge(delta.y, bottom - a.y)) return false;
            var start = a; a = start + delta * enter; b = start + delta * exit; return true;
        }

        void DrawTargetingOverlay(Rect rect)
        {
            if (Event.current.type != EventType.Repaint || renderer == null || transition != null || locomotion != null || !set) return;
            var source = enemyDefinition ? target : player;
            var other = enemyDefinition ? player : target;
            var actor = World == null ? null : (enemyDefinition ? World.target : World.player);
            var action = actor?.runner.Current?.Definition ?? pose;
            var settings = actor?.targetSelection ?? set.targetSelection;
            bool selecting = settings?.enabled == true;
            bool tracking = action?.tracking?.enabled == true;
            if (!source || !other || !other.activeSelf || (!selecting && !tracking)) return;
            var camera = renderer.camera;
            var color = new Color(.35f, .7f, .85f, .6f);
            var origin = source.transform.position + Vector3.up * .035f;
            void Line(Vector3 a, Vector3 b, Color tint, float width = 1)
            {
                if (camera.WorldToViewportPoint(a).z <= camera.nearClipPlane || camera.WorldToViewportPoint(b).z <= camera.nearClipPlane) return;
                var from = EffectGuiPoint(camera, rect, a) - rect.position;
                var to = EffectGuiPoint(camera, rect, b) - rect.position;
                if (ClipTargetingLine(new Rect(0, 0, rect.width, rect.height), ref from, ref to, width))
                    EffectGuiLine(from, to, tint, width);
            }
            GUI.BeginGroup(rect);
            try
            {
                if (selecting && CombatValidation.Finite(settings.distance) && CombatValidation.Finite(settings.angle))
                {
                    Vector3 direction = source.transform.forward;
                    if (actor?.runner.Current != null)
                    {
                        var input = CombatTargeting.Direction(actor.runner.Inputs.Direction);
                        if (input.sqrMagnitude > .0001f) direction = source.transform.rotation * input;
                    }
                    float angle = Mathf.Clamp(settings.angle, 0, 360), radius = Mathf.Clamp(settings.distance, 0, 100);
                    var previous = origin + Quaternion.AngleAxis(-angle * .5f, Vector3.up) * direction * radius;
                    Line(origin, previous, color);
                    const int steps = 48;
                    for (int i = 1; i <= steps; i++)
                    {
                        var next = origin + Quaternion.AngleAxis(Mathf.Lerp(-angle * .5f, angle * .5f, (float)i / steps), Vector3.up) * direction * radius;
                        Line(previous, next, color); previous = next;
                    }
                    Line(origin, previous, color);
                }
                Vector3? targetPoint = null;
                bool targetValid = true;
                string reason;
                if (actor != null)
                {
                    targetPoint = actor.currentTarget?.position;
                    reason = actor.targetSelectionReason;
                    if (actor.currentTarget != null)
                    {
                        var eligibility = settings.Copy();
                        // Once an action has committed, crossing behind the actor does not switch enemies.
                        if (actor.runner.Current != null) eligibility.angle = 360;
                        targetValid = CombatTargeting.Eligible(eligibility, actor.position, actor.rotation,
                            actor.rotation * CombatTargeting.Direction(actor.runner.Inputs.Direction),
                            new CombatTargetCandidate(1, actor.currentTarget.position, actor.currentTarget.health > 0,
                                actor.targetVisibility?.Invoke(actor.currentTarget) ?? true), out var invalidReason);
                        if (!targetValid && !tracking) reason = invalidReason;
                    }
                }
                else
                {
                    reason = "自动选敌未启用";
                    if (selecting)
                    {
                        var selection = CombatTargeting.Select(settings, source.transform.position,
                            source.transform.rotation, Vector3.zero, new[] { new CombatTargetCandidate(1, other.transform.position) }, 0, out reason);
                        if (selection.HasValue) targetPoint = selection.Value.position;
                    }
                }
                if (targetPoint.HasValue)
                {
                    var point = targetPoint.Value + Vector3.up * .08f;
                    var targetColor = targetValid ? new Color(.4f, 1, .65f) : new Color(1, .7f, .3f);
                    Line(origin, point, targetColor, 2);
                    const int segments = 32; float radius = .45f;
                    if (tracking && action.tracking.approach) radius = Mathf.Max(.05f, action.tracking.stopDistance);
                    for (int i = 0; i < segments; i++)
                    {
                        float a = i * Mathf.PI * 2 / segments, b = (i + 1) * Mathf.PI * 2 / segments;
                        Line(point + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * radius,
                            point + new Vector3(Mathf.Cos(b), 0, Mathf.Sin(b)) * radius, targetColor);
                    }
                }
                var style = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
                style.normal.textColor = targetPoint.HasValue && targetValid ? new Color(.5f, 1, .7f) : new Color(1, .75f, .35f);
                GUI.Label(new Rect(8, 5, Mathf.Max(0, rect.width - 16), 20),
                    (targetPoint.HasValue ? targetValid ? "已选目标" : "目标暂时失效" : "无有效目标") + (string.IsNullOrEmpty(reason) ? "" : " · " + reason), style);
            }
            finally { GUI.EndGroup(); }
        }
    }
}
