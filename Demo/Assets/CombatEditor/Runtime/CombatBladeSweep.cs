using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [DisallowMultipleComponent]
    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class CombatBladeSweep : MonoBehaviour
    {
        const int Sections = 48;
        static readonly int[] Triangles = CreateTriangles();
        static readonly int SweepOpacity = Shader.PropertyToID("_SweepOpacity");

        [SerializeField, Tooltip("刀根采样点。")]
        Transform bladeRoot;
        [SerializeField, Tooltip("刀尖采样点。")]
        Transform bladeTip;
        [SerializeField, Min(.01f), Tooltip("刀光保留时间（动作秒）。")]
        float tailTime = .16f;
        [SerializeField, Range(30, 270), Tooltip("一次刀光最多保留的刀刃转角。")]
        float maxSweepAngle = 150;
        [SerializeField, Range(.1f, 1f), Tooltip("从刀尖向刀根展开的刀刃比例。")]
        float bladeCoverage = .65f;
        [SerializeField, Min(0), Tooltip("刀尖外的柔光宽度（米）。")]
        float tipFeather = .045f;
        [SerializeField, Min(0), Tooltip("预制体制作时的特效区间长度（秒）。大于零时，刀光和子粒子按当前区间长度缩放。")]
        float referenceCueDuration;
        [SerializeField, Tooltip("按动作秒控制刀光透明度。曲线为空时使用材质的默认透明度。")]
        AnimationCurve opacityOverTime;

        struct BladePose
        {
            public float time;
            public Vector3 root, tip;
            public Vector3 Direction => tip - root;
        }

        readonly List<BladePose> poses = new List<BladePose>(32);
        readonly Vector3[] vertices = new Vector3[(Sections + 1) * 3];
        Mesh mesh;
        MeshRenderer surface;
        MaterialPropertyBlock properties;
        float elapsed;
        float cuePlaybackRate = 1;
        bool manuallyDriven;

        public void BeginCue(float duration, float age = 0)
        {
            if (referenceCueDuration > 0 && duration > 0)
            {
                float rate = referenceCueDuration / duration;
                if (CombatValidation.Finite(rate) && rate > 0)
                {
                    float speedMultiplier = rate / cuePlaybackRate;
                    foreach (var particle in GetComponentsInChildren<ParticleSystem>(true))
                    {
                        var main = particle.main;
                        main.simulationSpeed *= speedMultiplier;
                    }
                    cuePlaybackRate = rate;
                    elapsed = Mathf.Max(0, age) * rate;
                }
            }
            Sample(0);
        }

        public void Sample(float delta)
        {
            manuallyDriven = true;
            SamplePose(delta * cuePlaybackRate);
        }

        void LateUpdate()
        {
            if (!manuallyDriven && Application.IsPlaying(gameObject)) SamplePose(Time.deltaTime);
        }

        void SamplePose(float delta)
        {
            if (!isActiveAndEnabled || !bladeRoot || !bladeTip) return;

            if (delta > 0 || poses.Count == 0)
            {
                elapsed += Mathf.Max(0, delta);
                poses.Add(new BladePose { time = elapsed, root = bladeRoot.position, tip = bladeTip.position });

                // Keep the preceding poses needed to interpolate the tail's position and tangent.
                float cutoff = elapsed - tailTime;
                int first = 0;
                while (first + 2 < poses.Count - 1 && poses[first + 2].time <= cutoff) first++;
                if (first > 0) poses.RemoveRange(0, first);
            }

            if (poses.Count >= 2) UpdateSurface();
        }

        public void OffsetHistory(Vector3 delta)
        {
            for (int i = 0; i < poses.Count; i++)
            {
                var pose = poses[i];
                pose.root += delta;
                pose.tip += delta;
                poses[i] = pose;
            }
            if (poses.Count >= 2) UpdateSurface();
        }

        void UpdateSurface()
        {
            float start = FindTailStart();
            if (elapsed - start < .0001f) return;

            var toLocal = transform.worldToLocalMatrix;
            int segment = 0;
            for (int i = 0; i <= Sections; i++)
            {
                float progress = (float)i / Sections;
                float time = Mathf.Lerp(start, elapsed, progress);
                while (segment + 1 < poses.Count - 1 && poses[segment + 1].time < time) segment++;
                var before = poses[Mathf.Max(segment - 1, 0)];
                var from = poses[segment];
                var to = poses[segment + 1];
                var after = poses[Mathf.Min(segment + 2, poses.Count - 1)];
                float blend = Mathf.InverseLerp(from.time, to.time, time);
                float duration = to.time - from.time;
                float fromTangent = duration / (to.time - before.time);
                float toTangent = duration / (after.time - from.time);
                Vector3 fromBlade = from.Direction, toBlade = to.Direction;
                Vector3 root = Interpolate(before.root, from.root, to.root, after.root, blend, fromTangent, toTangent);
                Vector3 direction = Interpolate(before.Direction, fromBlade, toBlade, after.Direction, blend, fromTangent, toTangent).normalized;
                Vector3 blade = direction * Mathf.Lerp(fromBlade.magnitude, toBlade.magnitude, blend);
                Vector3 tip = root + blade;
                float width = bladeCoverage * Mathf.Lerp(.34f, 1f, progress);
                int vertex = i * 3;
                vertices[vertex] = toLocal.MultiplyPoint3x4(tip - blade * width);
                vertices[vertex + 1] = toLocal.MultiplyPoint3x4(tip);
                vertices[vertex + 2] = toLocal.MultiplyPoint3x4(tip + direction * tipFeather);
            }

            if (!mesh)
            {
                mesh = new Mesh { name = "Blade sweep", hideFlags = HideFlags.DontSave };
                mesh.MarkDynamic();
                var uv = new Vector2[vertices.Length];
                for (int i = 0; i <= Sections; i++)
                {
                    float progress = (float)i / Sections;
                    int vertex = i * 3;
                    uv[vertex] = new Vector2(progress, 0);
                    uv[vertex + 1] = new Vector2(progress, .86f);
                    uv[vertex + 2] = new Vector2(progress, 1);
                }
                mesh.vertices = vertices;
                mesh.uv = uv;
                mesh.triangles = Triangles;
                GetComponent<MeshFilter>().sharedMesh = mesh;
                surface = GetComponent<MeshRenderer>();
            }
            else
            {
                mesh.SetVertices(vertices);
                mesh.RecalculateBounds();
            }
            if (opacityOverTime != null && opacityOverTime.length > 0)
            {
                properties ??= new MaterialPropertyBlock();
                surface.GetPropertyBlock(properties);
                float opacity = Mathf.Clamp01(opacityOverTime.Evaluate(elapsed));
                properties.SetFloat(SweepOpacity, opacity);
                surface.SetPropertyBlock(properties);
            }
            surface.enabled = true;
        }

        float FindTailStart()
        {
            float cutoff = Mathf.Max(poses[0].time, elapsed - tailTime);
            float angle = 0;
            for (int i = poses.Count - 1; i > 0 && poses[i].time > cutoff; i--)
            {
                var from = poses[i - 1];
                var to = poses[i];
                float step = Vector3.Angle(from.Direction, to.Direction);
                if (angle + step > maxSweepAngle)
                    return Mathf.Max(cutoff, Mathf.Lerp(to.time, from.time, (maxSweepAngle - angle) / step));
                angle += step;
            }
            return cutoff;
        }

        static Vector3 Interpolate(Vector3 before, Vector3 from, Vector3 to, Vector3 after, float t, float fromTangent, float toTangent)
        {
            float remaining = 1f - t;
            return Vector3.LerpUnclamped(from, to, t * t * (3f - 2f * t))
                + (to - before) * (fromTangent * t * remaining * remaining)
                - (after - from) * (toTangent * t * t * remaining);
        }

        static int[] CreateTriangles()
        {
            var indices = new int[Sections * 12];
            for (int i = 0; i < Sections; i++)
            {
                for (int strip = 0; strip < 2; strip++)
                {
                    int vertex = i * 3 + strip, index = i * 12 + strip * 6;
                    indices[index] = vertex;
                    indices[index + 1] = vertex + 1;
                    indices[index + 2] = vertex + 3;
                    indices[index + 3] = vertex + 1;
                    indices[index + 4] = vertex + 4;
                    indices[index + 5] = vertex + 3;
                }
            }
            return indices;
        }

        void OnDisable()
        {
            poses.Clear();
            elapsed = 0;
            if (surface) surface.enabled = false;
        }

        void OnDestroy()
        {
            if (!mesh) return;
            if (Application.IsPlaying(gameObject)) Destroy(mesh);
            else DestroyImmediate(mesh);
        }
    }
}
