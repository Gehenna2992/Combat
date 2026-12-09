using UnityEngine;

namespace CombatEditor
{
    /// <summary>镜头避障自动忽略所跟随角色，保留同层墙壁和其他角色的遮挡。</summary>
    internal sealed class CombatCameraObstacleAvoidance
    {
        RaycastHit[] hits = new RaycastHit[16];
        float correction, recoveryVelocity;

        public Vector3 Resolve(Vector3 root, Vector3 hand, Vector3 camera, CombatActionActor target,
            CombatCameraProfile settings, float delta)
        {
            if (!settings.avoidObstacles || settings.collisionLayers.value == 0)
            { correction = recoveryVelocity = 0; return camera; }
            var arm = hand - root;
            if (arm.sqrMagnitude > .000001f)
                hand = root + arm.normalized * ClearDistance(root, arm, settings.cameraRadius * 1.05f, target, settings);
            var boom = camera - hand;
            float length = boom.magnitude;
            if (length < .0001f) { correction = recoveryVelocity = 0; return camera; }
            float desired = length - ClearDistance(hand, boom, settings.cameraRadius, target, settings);
            if (delta < 0 || desired >= correction || settings.collisionRecovery <= 0)
            { correction = desired; recoveryVelocity = 0; }
            else if (delta > 0)
                correction = Mathf.SmoothDamp(correction, desired, ref recoveryVelocity,
                    settings.collisionRecovery, Mathf.Infinity, delta);
            return camera - boom / length * Mathf.Clamp(correction, 0, length);
        }

        public Vector3 ConstrainShot(Vector3 anchor, Vector3 camera, CombatActionActor target, CombatCameraProfile settings)
        {
            if (!settings.avoidObstacles || settings.collisionLayers.value == 0) return camera;
            Vector3 boom = camera - anchor;
            float length = boom.magnitude;
            if (length < .0001f) return camera;
            float clear = ClearDistance(anchor, boom, settings.cameraRadius, target, settings);
            return clear >= length ? camera : anchor + boom * (clear / length);
        }

        float ClearDistance(Vector3 origin, Vector3 offset, float radius, CombatActionActor target, CombatCameraProfile settings)
        {
            float length = offset.magnitude;
            int count;
            // Grow only when a dense scene exhausts the buffer, so queries never silently miss a wall.
            while ((count = Physics.SphereCastNonAlloc(origin, radius, offset / length, hits, length,
                settings.collisionLayers, QueryTriggerInteraction.Ignore)) == hits.Length)
                System.Array.Resize(ref hits, hits.Length * 2);
            float clear = length;
            for (int i = 0; i < count; i++)
            {
                var collider = hits[i].collider;
                if (!collider) continue;
                var owner = collider.transform;
                if (target && (owner.IsChildOf(target.transform) || target.transform.IsChildOf(owner))) continue;
                if (!string.IsNullOrEmpty(settings.ignoreTag) && collider.tag == settings.ignoreTag) continue;
                clear = Mathf.Min(clear, Mathf.Max(0, hits[i].distance - .01f));
            }
            return clear;
        }
    }
}
