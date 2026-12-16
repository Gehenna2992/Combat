using UnityEngine;

namespace CombatEditor
{
    // Opt in only the two view-facing streaks. The contact normal still controls the
    // effect's position, sparks and other emitters.
    [DisallowMultipleComponent]
    [AddComponentMenu("Combat/命中斩光方向")]
    public sealed class CombatImpactSlash : MonoBehaviour
    {
        [SerializeField, InspectorName("主斩光")] ParticleSystem primary;
        [SerializeField, InspectorName("辅助闪芒")] ParticleSystem accent;

        public static void Apply(GameObject instance, float? screenAngle)
        {
            if (!screenAngle.HasValue || !instance ||
                !instance.TryGetComponent<CombatImpactSlash>(out var slash) || !slash.primary) return;

            // A positive billboard rotation is clockwise. Preserve the authored angle
            // between the two streaks when rotating the flash as a whole.
            var main = slash.primary.main;
            float rotation = -screenAngle.Value * Mathf.Deg2Rad;
            float delta = rotation - main.startRotation.constant;
            main.startRotation = rotation;
            if (slash.accent && slash.accent != slash.primary)
            {
                var secondary = slash.accent.main;
                secondary.startRotation = secondary.startRotation.constant + delta;
            }
        }
    }
}
