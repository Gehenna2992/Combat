using System;
using UnityEngine;

namespace CombatEditor.Authoring
{
    /// <summary>Only the editor's viewing camera; independent from action and simulation data.</summary>
    [Serializable]
    public sealed class CombatPreviewCamera
    {
        public const float MinimumDistance = .2f;
        public const float MaximumDistance = 250;
        [SerializeField] Vector3 pivot;
        [SerializeField] float yaw = -43;
        [SerializeField] float pitch = 16;
        [SerializeField] float distance = 6;
        [SerializeField] bool initialized;

        public Vector3 Pivot => pivot;
        public Quaternion Rotation => Quaternion.Euler(pitch, yaw, 0);
        public float Distance => distance;
        public bool Initialized => initialized;
        public Vector3 Position => pivot - Rotation * Vector3.forward * distance;

        public void Initialize(Vector3 focus)
        {
            if (!initialized) Reset(focus);
        }

        public void Reset(Vector3 focus)
        {
            if (!Finite(focus)) return;
            pivot = focus;
            // Keep the default three-quarter angle and distance relative to the actors.
            var offset = new Vector3(4, 1.7f, -4.25f);
            var forward = -offset.normalized;
            yaw = Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
            pitch = Mathf.Clamp(-Mathf.Asin(forward.y) * Mathf.Rad2Deg, -89, 89);
            distance = Mathf.Clamp(offset.magnitude, MinimumDistance, MaximumDistance);
            initialized = true;
        }

        internal void SetFraming(Vector3 position, Quaternion rotation, float focusDistance)
        {
            Vector3 forward = rotation * Vector3.forward;
            Vector3 right = rotation * Vector3.right;
            yaw = Mathf.Atan2(-right.z, right.x) * Mathf.Rad2Deg;
            pitch = -Mathf.Asin(Mathf.Clamp(forward.y, -1, 1)) * Mathf.Rad2Deg;
            distance = focusDistance;
            pivot = position + Rotation * Vector3.forward * distance;
            initialized = true;
        }

        public void Orbit(Vector2 delta)
        {
            if (!Finite(delta)) return;
            yaw = Mathf.Repeat(yaw + delta.x * .4f + 180, 360) - 180;
            pitch = Mathf.Clamp(pitch + delta.y * .4f, -89, 89);
        }

        /// <summary>Scene flythrough look: turn in place rather than orbiting the actors.</summary>
        public void Look(Vector2 delta)
        {
            if (!Finite(delta)) return;
            Vector3 position = Position;
            Orbit(delta);
            pivot = position + Rotation * Vector3.forward * distance;
        }

        /// <summary>Move along camera right/forward, with Q/E moving vertically in world space.</summary>
        public void Fly(Vector3 direction, float seconds, bool accelerated = false)
        {
            if (!Finite(direction) || !Finite(seconds) || seconds <= 0) return;
            Vector3 velocity = Rotation * new Vector3(direction.x, 0, direction.z) + Vector3.up * direction.y;
            velocity = Vector3.ClampMagnitude(velocity, 1);
            float speed = Mathf.Max(.5f, distance * .6f) * (accelerated ? 3 : 1);
            var next = pivot + velocity * speed * seconds;
            if (Finite(next)) pivot = next;
        }

        public void Pan(Vector2 delta, float viewportHeight, float verticalFov = 35)
        {
            if (!Finite(delta) || !Finite(viewportHeight) || viewportHeight < 1 || !Finite(verticalFov)) return;
            float unitsPerPixel = 2 * distance * Mathf.Tan(Mathf.Clamp(verticalFov, 1, 120) * Mathf.Deg2Rad * .5f) / viewportHeight;
            var next = pivot + Rotation * new Vector3(-delta.x, delta.y, 0) * unitsPerPixel;
            if (Finite(next)) pivot = next;
        }

        public void Zoom(float delta)
        {
            if (!Finite(delta)) return;
            distance = Mathf.Clamp(distance * Mathf.Exp(Mathf.Clamp(delta * .03f, -20, 20)), MinimumDistance, MaximumDistance);
        }

        public void Frame(Bounds bounds, float aspect, float verticalFov = 35)
        {
            if (!Finite(bounds.center) || !Finite(bounds.extents) || !Finite(aspect) || aspect <= 0 || !Finite(verticalFov)) return;
            Initialize(bounds.center);
            pivot = bounds.center;
            float verticalHalfAngle = Mathf.Clamp(verticalFov, 1, 120) * Mathf.Deg2Rad * .5f;
            float horizontalHalfAngle = Mathf.Atan(Mathf.Tan(verticalHalfAngle) * aspect);
            float halfAngle = Mathf.Min(verticalHalfAngle, horizontalHalfAngle);
            distance = Mathf.Clamp(Mathf.Max(.5f, bounds.extents.magnitude) / Mathf.Sin(halfAngle) * 1.1f, MinimumDistance, MaximumDistance);
        }

        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Finite(Vector2 value) => Finite(value.x) && Finite(value.y);
        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
    }
}
