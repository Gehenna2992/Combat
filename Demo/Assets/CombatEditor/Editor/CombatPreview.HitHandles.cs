using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview
    {
        int hitSizeControl, hitSizeAxis = -1;
        Vector2 hitSizeMouseStart, hitSizeScreenDirection;
        Vector3 hitSizeDirection, hitSizePlaneStart;
        CombatHitEditValue hitSizeStart;
        Plane hitSizePlane;
        bool hitSizePlaneValid;
        float hitSizePixelsPerMeter, hitSizeMultiplier;

        void CancelHitSizeHandle()
        {
            if (hitSizeControl != 0) EndHitEditUndo();
            if (hitSizeControl != 0 && GUIUtility.hotControl == hitSizeControl) GUIUtility.hotControl = 0;
            hitSizeControl = 0; hitSizeAxis = -1;
        }

        bool HitSizePlanePoint(Camera camera, Rect rect, Vector2 mouse, out Vector3 point)
        {
            var ray = EffectGuiRay(camera, rect, mouse);
            if (Mathf.Abs(Vector3.Dot(hitSizePlane.normal, ray.direction)) >= .05f &&
                hitSizePlane.Raycast(ray, out float distance) && CombatValidation.Finite(distance) && distance >= 0)
            { point = ray.GetPoint(distance); return true; }
            point = default; return false;
        }

        void DrawHitSizeHandles(Rect rect)
        {
            if (selectedHit == null || hitEditMode != CombatHitEditMode.Size || hitChanged == null || World != null || transition != null)
            { CancelHitSizeHandle(); return; }
            var source = enemyDefinition ? target : player;
            if (!CombatHitGeometry.TryResolve(source.transform, source.GetComponentInChildren<Animator>(), selectedHit, out var hit, out _))
            { CancelHitSizeHandle(); return; }
            var camera = renderer.camera;
            if (camera.WorldToViewportPoint(hit.center).z <= camera.nearClipPlane) { CancelHitSizeHandle(); return; }
            int control = GUIUtility.GetControlID("战斗命中范围尺寸".GetHashCode(), FocusType.Keyboard, rect);
            if (hitSizeControl != 0 && GUIUtility.hotControl != hitSizeControl) CancelHitSizeHandle();
            var evt = Event.current;
            Vector3[] directions;
            float[] distances, multipliers;
            int[] axes;
            string[] labels;
            if (hit.shape == CombatHitShape.Box)
            {
                directions = new[] { hit.rotation * Vector3.right, hit.rotation * Vector3.up, hit.rotation * Vector3.forward,
                    hit.rotation * Vector3.left, hit.rotation * Vector3.down, hit.rotation * Vector3.back };
                distances = new[] { hit.size.x * .5f, hit.size.y * .5f, hit.size.z * .5f, hit.size.x * .5f, hit.size.y * .5f, hit.size.z * .5f };
                multipliers = new[] { 2f, 2f, 2f, 2f, 2f, 2f }; axes = new[] { 2, 3, 4, 2, 3, 4 };
                labels = new[] { "宽", "高", "深", "宽", "高", "深" };
            }
            else if (hit.shape == CombatHitShape.Capsule)
            {
                var up = hit.rotation * Vector3.up;
                var radial = Vector3.Cross(up, camera.transform.forward).normalized;
                if (radial.sqrMagnitude < .001f) radial = hit.rotation * Vector3.right;
                directions = new[] { radial, up, -up }; distances = new[] { hit.radius, hit.height * .5f, hit.height * .5f };
                multipliers = new[] { 1f, 2f, 2f }; axes = new[] { 0, 1, 1 }; labels = new[] { "半径", "高度", "高度" };
            }
            else
            {
                directions = new[] { camera.transform.right }; distances = new[] { hit.radius };
                multipliers = new[] { 1f }; axes = new[] { 0 }; labels = new[] { "半径" };
            }
            var points = new Vector2[directions.Length];
            var origin = EffectGuiPoint(camera, rect, hit.center);
            int hover = -1; float nearest = 9;
            for (int i = 0; i < directions.Length; i++)
            {
                var world = hit.center + directions[i] * distances[i]; points[i] = EffectGuiPoint(camera, rect, world);
                if (camera.WorldToViewportPoint(world).z <= camera.nearClipPlane) { points[i] = new Vector2(float.NaN, float.NaN); continue; }
                float distance = Vector2.Distance(evt.mousePosition, points[i]);
                if (distance < nearest && rect.Contains(evt.mousePosition)) { nearest = distance; hover = i; }
            }
            if (evt.type == EventType.Repaint)
            {
                GUI.BeginGroup(rect);
                try
                {
                    for (int i = 0; i < points.Length; i++)
                    {
                        if (!CombatValidation.Finite(points[i].x)) continue;
                        bool active = hitSizeControl == control ? hitSizeAxis == i : hover == i;
                        var color = active ? Color.yellow : EffectAxisColors[hit.shape == CombatHitShape.Box ? i % 3 : i == 0 ? 3 : 1];
                        var point = points[i] - rect.position;
                        if (active) EffectGuiLine(origin - rect.position, point, color, 1);
                        EditorGUI.DrawRect(new Rect(point.x - 4, point.y - 4, 8, 8), color);
                        if (active)
                        {
                            var style = new GUIStyle(EditorStyles.miniBoldLabel); style.normal.textColor = color;
                            GUI.Label(new Rect(point.x + 9, point.y - 10, 70, 20), labels[i], style);
                        }
                    }
                }
                finally { GUI.EndGroup(); }
            }
            if (hover >= 0) EditorGUIUtility.AddCursorRect(rect, MouseCursor.MoveArrow, control);
            switch (evt.GetTypeForControl(control))
            {
                case EventType.MouseDown:
                    if (evt.button != 0 || evt.alt || hover < 0 || GUIUtility.hotControl != 0) return;
                    hitSizeControl = control; hitSizeAxis = hover; GUIUtility.hotControl = control;
                    BeginHitEditUndo();
                    hitSizeMouseStart = evt.mousePosition; hitSizeDirection = directions[hover]; hitSizeMultiplier = multipliers[hover];
                    var settings = selectedHit.detection;
                    hitSizeStart = new CombatHitEditValue(selectedHit.center, settings?.rotationOffset ?? Vector3.zero,
                        settings?.size ?? Vector3.one, selectedHit.radius, settings?.height ?? 1.2f);
                    var normal = Vector3.Cross(hitSizeDirection, Vector3.Cross(camera.transform.forward, hitSizeDirection)).normalized;
                    hitSizePlane = new Plane(normal, hit.center);
                    hitSizePlaneValid = normal.sqrMagnitude > .0001f && HitSizePlanePoint(camera, rect, evt.mousePosition, out hitSizePlaneStart);
                    var derivative = EffectGuiPoint(camera, rect, hit.center + hitSizeDirection) - origin;
                    hitSizePixelsPerMeter = derivative.magnitude;
                    hitSizeScreenDirection = hitSizePixelsPerMeter > 1 ? derivative.normalized : Vector2.up;
                    if (hitSizePixelsPerMeter <= 1) hitSizePixelsPerMeter = 80 / EffectHandleSize(camera, rect, hit.center);
                    evt.Use(); break;
                case EventType.MouseDrag:
                    if (hitSizeControl != control || GUIUtility.hotControl != control) return;
                    float delta;
                    if (hitSizePlaneValid)
                    {
                        if (!HitSizePlanePoint(camera, rect, evt.mousePosition, out var point)) { evt.Use(); return; }
                        delta = Vector3.Dot(point - hitSizePlaneStart, hitSizeDirection);
                    }
                    else delta = Vector2.Dot(evt.mousePosition - hitSizeMouseStart, hitSizeScreenDirection) / hitSizePixelsPerMeter;
                    delta *= hitSizeMultiplier;
                    float radius = hitSizeStart.radius, height = hitSizeStart.height; var size = hitSizeStart.size;
                    int axis = axes[hitSizeAxis];
                    if (axis == 0)
                    { radius = Mathf.Max(.01f, radius + delta); if (hit.shape == CombatHitShape.Capsule) height = Mathf.Max(height, radius * 2); }
                    else if (axis == 1) height = Mathf.Max(radius * 2, height + delta);
                    else size[axis - 2] = Mathf.Max(.01f, size[axis - 2] + delta);
                    hitChanged(new CombatHitEditValue(hitSizeStart.center, hitSizeStart.rotationOffset, size, radius, height));
                    sweepCached = false; RefreshHitRanges(); evt.Use(); break;
                case EventType.MouseUp:
                    if (hitSizeControl == control && evt.button == 0) { CancelHitSizeHandle(); evt.Use(); }
                    break;
                case EventType.KeyDown:
                    if (hitSizeControl == control && evt.keyCode == KeyCode.Escape) { CancelHitSizeHandle(); evt.Use(); }
                    break;
            }
        }
    }
}
