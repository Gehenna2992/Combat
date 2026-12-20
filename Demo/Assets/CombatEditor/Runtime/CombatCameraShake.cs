using UnityEngine;

namespace CombatEditor
{
    [DefaultExecutionOrder(10100)]
    [AddComponentMenu("战斗编辑器/镜头震动")]
    public sealed class CombatCameraShake : MonoBehaviour
    {
        HitFeedbackSnapshot profile;
        double startedAt;
        float sampleTime;
        Vector3 previousOffset;
        bool externalPresentation;
        bool waitingForFirstFrame;
        public bool IsShaking => isActiveAndEnabled && profile != null;

        public void SetExternalPresentation(bool enabled)
        {
            externalPresentation = enabled;
            if (!enabled) waitingForFirstFrame = false;
        }

        public void MarkFramePresented()
        {
            if (!waitingForFirstFrame) return;
            waitingForFirstFrame = false;
            startedAt = Time.timeAsDouble;
        }

        public void Play(HitFeedbackProfile value) => Play(value ? new HitFeedbackSnapshot(value) : null);
        public void Play(HitFeedbackSnapshot value)
        {
            if (value == null)
            {
                profile = null;
                waitingForFirstFrame = false;
                RestoreBasePose();
                return;
            }
            if (value.shakeDuration <= 0 || value.shakeAmplitude == 0 || value.shakeFrequency == 0) return;
            profile = value;
            startedAt = Time.timeAsDouble;
            waitingForFirstFrame = externalPresentation;
            // Show the opening swing even when the first rendered frame is late.
            sampleTime = Mathf.Min(value.shakeDuration * .25f, .25f / Mathf.Abs(value.shakeFrequency));
            if (waitingForFirstFrame && isActiveAndEnabled)
            {
                RestoreBasePose();
                ApplyOffset();
            }
        }
        /// <summary>镜头基准姿态重写前移除上一帧震动，避免平滑跟随与震动相互累积。</summary>
        public void RestoreBasePose() { transform.localPosition -= previousOffset; previousOffset = Vector3.zero; }

        internal void SetBasePose(Vector3 position, Quaternion rotation)
        {
            transform.SetPositionAndRotation(position, rotation);
            previousOffset = Vector3.zero;
            if (isActiveAndEnabled) ApplyOffset();
        }

        void LateUpdate()
        {
            RestoreBasePose();
            if (profile == null) return;
            // The independent Play viewport paints on the editor's repaint schedule.
            // Hold the opening sample until that viewport has rendered it.
            if (!waitingForFirstFrame)
            {
                float elapsed = (float)(Time.timeAsDouble - startedAt);
                if (elapsed >= profile.shakeDuration)
                {
                    profile = null;
                    return;
                }
                sampleTime = Mathf.Max(sampleTime, elapsed);
            }
            ApplyOffset();
        }

        void ApplyOffset()
        {
            if (profile == null) return;
            // Shake across the current view, including when a shot looks from the side.
            var worldOffset = transform.rotation * profile.EvaluateCameraShake(sampleTime);
            var parent = transform.parent;
            previousOffset = parent ? parent.InverseTransformVector(worldOffset) : worldOffset;
            transform.localPosition += previousOffset;
        }

        void OnDisable()
        {
            RestoreBasePose();
            profile = null;
            waitingForFirstFrame = false;
        }
    }
}
