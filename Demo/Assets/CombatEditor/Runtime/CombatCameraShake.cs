using UnityEngine;

namespace CombatEditor
{
    [DefaultExecutionOrder(10100)]
    [AddComponentMenu("战斗编辑器/镜头震动")]
    public sealed class CombatCameraShake : MonoBehaviour
    {
        HitFeedbackSnapshot profile;
        float remaining;
        Vector3 previousOffset;
        public void Play(HitFeedbackProfile value) => Play(value ? new HitFeedbackSnapshot(value) : null);
        public void Play(HitFeedbackSnapshot value) { profile = value; remaining = value?.shakeDuration ?? 0; }
        /// <summary>镜头基准姿态重写前移除上一帧震动，避免平滑跟随与震动相互累积。</summary>
        public void RestoreBasePose() { transform.localPosition -= previousOffset; previousOffset = Vector3.zero; }
        void LateUpdate()
        {
            transform.localPosition -= previousOffset; previousOffset = Vector3.zero;
            if (profile == null || remaining <= 0) return;
            remaining = Mathf.Max(0, remaining - Time.deltaTime);
            float elapsed = profile.shakeDuration - remaining;
            float t = profile.shakeDuration > 0 ? elapsed / profile.shakeDuration : 1;
            float amplitude = profile.shakeAmplitude * profile.EvaluateEnvelope(t);
            float phase = elapsed * profile.shakeFrequency * Mathf.PI * 2;
            previousOffset = new Vector3(Mathf.Sin(phase), Mathf.Sin(phase * 1.37f), 0) * amplitude;
            transform.localPosition += previousOffset;
        }
        void OnDisable() { transform.localPosition -= previousOffset; previousOffset = Vector3.zero; remaining = 0; }
    }
}
