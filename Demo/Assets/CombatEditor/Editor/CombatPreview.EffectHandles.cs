using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatPreview
    {
        int effectHandleControl, effectHandleAxis = -1;
        Vector2 handleMouseStart, handleTangent;
        Vector3 handlePositionStart, handleDirection, handlePlaneStart, handleRadial;
        Quaternion handleRotationStart, handleBasis;
        Matrix4x4 handleAnchor;
        Plane handlePlane;
        bool handlePlaneValid;
        float handleAngle, handleSizeStart;
        static readonly Color[] EffectAxisColors =
        { new Color(1, .38f, .35f), new Color(.4f, .9f, .4f), new Color(.4f, .65f, 1), new Color(.9f, .9f, .9f) };

        void CancelEffectHandle()
        {
            if (effectHandleControl != 0 && editedEffect == hitHandleCue) EndHitEditUndo();
            if (effectHandleControl != 0 && GUIUtility.hotControl == effectHandleControl) GUIUtility.hotControl = 0;
            effectHandleControl = 0; effectHandleAxis = -1;
        }
        // Use the texture's normalized viewport for drawing, picking and rays alike.
        // Native Unity 6 handles mix GUIClip and targetTexture pixel coordinates in EditorWindow previews.
        static Vector2 EffectGuiPoint(Camera camera, Rect rect, Vector3 point)
        {
            var viewport = camera.WorldToViewportPoint(point);
            return new Vector2(rect.x + viewport.x * rect.width, rect.y + (1 - viewport.y) * rect.height);
        }
        static Ray EffectGuiRay(Camera camera, Rect rect, Vector2 point)
            => camera.ViewportPointToRay(new Vector3((point.x - rect.x) / rect.width, 1 - (point.y - rect.y) / rect.height, 0));
        static float EffectHandleSize(Camera camera, Rect rect, Vector3 position)
        {
            float halfHeight = camera.orthographic ? camera.orthographicSize :
                Vector3.Dot(position - camera.transform.position, camera.transform.forward) * Mathf.Tan(camera.fieldOfView * Mathf.Deg2Rad * .5f);
            return Mathf.Max(.00001f, halfHeight * 160 / rect.height);
        }
        static float SegmentDistance(Vector2 point, Vector2 a, Vector2 b)
        {
            var direction = b - a;
            float t = direction.sqrMagnitude > .0001f ? Mathf.Clamp01(Vector2.Dot(point - a, direction) / direction.sqrMagnitude) : 0;
            return Vector2.Distance(point, a + direction * t);
        }
        static void EffectGuiLine(Vector2 a, Vector2 b, Color color, float width = 2)
        {
            var matrix = GUI.matrix; var tint = GUI.color; var delta = b - a;
            if (!CombatValidation.Finite(delta.x) || !CombatValidation.Finite(delta.y) || delta.sqrMagnitude < .01f) return;
            try
            {
                GUIUtility.RotateAroundPivot(Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg, a);
                GUI.color = color; GUI.DrawTexture(new Rect(a.x, a.y - width * .5f, delta.magnitude, width), Texture2D.whiteTexture);
            }
            finally { GUI.matrix = matrix; GUI.color = tint; }
        }
        bool EffectPlanePoint(Camera camera, Rect rect, Vector2 mouse, out Vector3 point)
        {
            var ray = EffectGuiRay(camera, rect, mouse);
            if (Mathf.Abs(Vector3.Dot(handlePlane.normal, ray.direction)) >= .05f &&
                handlePlane.Raycast(ray, out float distance) && CombatValidation.Finite(distance) && distance >= 0)
            { point = ray.GetPoint(distance); return true; }
            point = default; return false;
        }
        void DrawEffectHandles(Rect rect)
        {
            if (editedEffect == null || effectEditMode == CombatEffectEditMode.None || effectChanged == null || World != null ||
                transition != null || !TryGetEffectAnchor(editedEffect, out var anchor, out _))
            { CancelEffectHandle(); return; }
            var camera = renderer.camera;
            var fixedEffect = !editedEffect.follow ? presentationEffects.FirstOrDefault(effect => effect.cue?.id == editedEffect.id) : null;
            var matrix = fixedEffect?.anchorMatrix ?? anchor.localToWorldMatrix;
            var basis = fixedEffect?.anchorRotation ?? anchor.rotation;
            var position = matrix.MultiplyPoint3x4(editedEffect.positionOffset);
            var rotation = basis * Quaternion.Euler(editedEffect.rotationOffset);
            if (camera.WorldToViewportPoint(position).z <= camera.nearClipPlane) { CancelEffectHandle(); return; }
            int control = GUIUtility.GetControlID("战斗特效挂点".GetHashCode(), FocusType.Keyboard, rect);
            if (effectHandleControl != 0 && GUIUtility.hotControl != effectHandleControl) CancelEffectHandle();
            var evt = Event.current; bool rotating = effectEditMode == CombatEffectEditMode.Rotation;
            float size = EffectHandleSize(camera, rect, position), nearest = 7;
            int hover = -1; Vector3 hoveredRadial = default;
            var directions = new[] { (rotating ? rotation : basis) * Vector3.right,
                (rotating ? rotation : basis) * Vector3.up, (rotating ? rotation : basis) * Vector3.forward, camera.transform.forward };
            var origin = EffectGuiPoint(camera, rect, position);
            var points = new Vector2[4][];
            for (int axis = 0; axis < 4; axis++)
            {
                if (rotating)
                {
                    const int segments = 96;
                    var normal = directions[axis];
                    var right = axis == 3 ? camera.transform.right : Vector3.Cross(normal,
                        Mathf.Abs(Vector3.Dot(normal, Vector3.up)) < .9f ? Vector3.up : Vector3.right).normalized;
                    var up = Vector3.Cross(normal, right).normalized;
                    float radius = size * (axis == 3 ? 1.1f : 1);
                    points[axis] = new Vector2[segments + 1];
                    for (int i = 0; i <= segments; i++)
                    {
                        float angle = i * Mathf.PI * 2 / segments;
                        var radial = right * Mathf.Cos(angle) + up * Mathf.Sin(angle);
                        var world = position + radial * radius;
                        points[axis][i] = camera.WorldToViewportPoint(world).z <= camera.nearClipPlane ?
                            new Vector2(float.NaN, float.NaN) : EffectGuiPoint(camera, rect, world);
                        if (i == 0 || !CombatValidation.Finite(points[axis][i].x) || !CombatValidation.Finite(points[axis][i - 1].x)) continue;
                        float distance = SegmentDistance(evt.mousePosition, points[axis][i - 1], points[axis][i]);
                        if (distance < nearest) { nearest = distance; hover = axis; hoveredRadial = radial; }
                    }
                }
                else if (axis < 3)
                {
                    var end = position + directions[axis] * size;
                    if (camera.WorldToViewportPoint(end).z <= camera.nearClipPlane) continue;
                    points[axis] = new[] { origin, EffectGuiPoint(camera, rect, end) };
                    float distance = SegmentDistance(evt.mousePosition, Vector2.Lerp(origin, points[axis][1], .12f), points[axis][1]);
                    if (distance < nearest) { nearest = distance; hover = axis; }
                }
                else if (Vector2.Distance(evt.mousePosition, origin) < 7) hover = 3;
            }
            if (!rect.Contains(evt.mousePosition)) hover = -1;
            if (evt.type == EventType.Repaint)
            {
                GUI.BeginGroup(rect);
                try
                {
                    for (int axis = 0; axis < 4; axis++)
                    {
                        bool selected = effectHandleControl == control ? effectHandleAxis == axis : hover == axis;
                        var color = selected ? Color.yellow : EffectAxisColors[axis];
                        var path = points[axis];
                        if (path != null)
                        {
                            for (int i = 1; i < path.Length; i++) EffectGuiLine(path[i - 1] - rect.position, path[i] - rect.position, color);
                            if (!rotating)
                            {
                                var end = path[1] - rect.position; var direction = (path[1] - path[0]).normalized;
                                var side = new Vector2(-direction.y, direction.x);
                                EffectGuiLine(end, end - direction * 9 + side * 4, color);
                                EffectGuiLine(end, end - direction * 9 - side * 4, color);
                            }
                        }
                        else if (!rotating && axis == 3) EditorGUI.DrawRect(new Rect(origin.x - rect.x - 3, origin.y - rect.y - 3, 6, 6), color);
                    }
                }
                finally { GUI.EndGroup(); }
            }
            if (hover >= 0) EditorGUIUtility.AddCursorRect(rect, MouseCursor.MoveArrow, control);
            switch (evt.GetTypeForControl(control))
            {
                case EventType.MouseDown:
                    if (evt.button != 0 || evt.alt || hover < 0 || GUIUtility.hotControl != 0) return;
                    effectHandleControl = control; effectHandleAxis = hover;
                    if (editedEffect == hitHandleCue) BeginHitEditUndo();
                    GUIUtility.hotControl = control;
                    handleMouseStart = evt.mousePosition; handlePositionStart = position; handleRotationStart = rotation;
                    handleAnchor = matrix; handleBasis = basis; handleDirection = directions[hover]; handleAngle = 0; handleSizeStart = size;
                    var planeNormal = rotating || hover == 3 ? handleDirection :
                        Vector3.Cross(handleDirection, Vector3.Cross(camera.transform.forward, handleDirection)).normalized;
                    handlePlane = new Plane(planeNormal, position);
                    handlePlaneValid = planeNormal.sqrMagnitude > .0001f && EffectPlanePoint(camera, rect, evt.mousePosition, out handlePlaneStart);
                    handleRadial = handlePlaneValid && rotating ? (handlePlaneStart - position).normalized : hoveredRadial;
                    handleTangent = rotating ?
                        (EffectGuiPoint(camera, rect, position + Quaternion.AngleAxis(.57f, handleDirection) * handleRadial * size) -
                            EffectGuiPoint(camera, rect, position + handleRadial * size)) / (.57f * Mathf.Deg2Rad) :
                        EffectGuiPoint(camera, rect, position + handleDirection * size) - origin;
                    if (rotating && !handlePlaneValid)
                    {
                        // An edge-on ring has almost no projected derivative at its tips.
                        // Freeze a usable direction and a stable pixels-per-radian scale.
                        if (handleTangent.sqrMagnitude < 64)
                        {
                            var screenRadial = EffectGuiPoint(camera, rect, position + handleRadial * size) - origin;
                            handleTangent = new Vector2(-screenRadial.y, screenRadial.x);
                        }
                        handleTangent = handleTangent.sqrMagnitude > .01f ? handleTangent.normalized * 80 : Vector2.right * 80;
                    }
                    evt.Use(); break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != control || effectHandleControl != control) return;
                    // Keep the drag method chosen on mouse-down. A transient edge-on ray must
                    // not switch to screen fallback and then count that movement a second time.
                    Vector3 dragPlanePoint = default;
                    if (handlePlaneValid && !EffectPlanePoint(camera, rect, evt.mousePosition, out dragPlanePoint))
                    { evt.Use(); return; }
                    var newPosition = handlePositionStart; var newRotation = handleRotationStart;
                    if (rotating)
                    {
                        if (handlePlaneValid)
                        {
                            var radial = (dragPlanePoint - handlePositionStart).normalized;
                            if (radial.sqrMagnitude > .0001f)
                            { handleAngle += Vector3.SignedAngle(handleRadial, radial, handleDirection); handleRadial = radial; }
                        }
                        else if (handleTangent.sqrMagnitude > .01f)
                            handleAngle += Vector2.Dot(evt.delta, handleTangent) / handleTangent.sqrMagnitude * Mathf.Rad2Deg;
                        newRotation = Quaternion.AngleAxis(handleAngle, handleDirection) * handleRotationStart;
                    }
                    else if (handlePlaneValid)
                    {
                        var offset = dragPlanePoint - handlePlaneStart;
                        newPosition += effectHandleAxis == 3 ? offset : handleDirection * Vector3.Dot(offset, handleDirection);
                    }
                    else if (handleTangent.sqrMagnitude > .01f)
                        newPosition += handleDirection * (Vector2.Dot(evt.mousePosition - handleMouseStart, handleTangent) / handleTangent.sqrMagnitude * handleSizeStart);
                    effectChanged(handleAnchor.inverse.MultiplyPoint3x4(newPosition), (Quaternion.Inverse(handleBasis) * newRotation).eulerAngles);
                    evt.Use(); break;
                case EventType.MouseUp:
                    if (effectHandleControl == control && evt.button == 0) { CancelEffectHandle(); evt.Use(); }
                    break;
                case EventType.KeyDown:
                    if (effectHandleControl == control && evt.keyCode == KeyCode.Escape) { CancelEffectHandle(); evt.Use(); }
                    break;
            }
        }
    }
}
