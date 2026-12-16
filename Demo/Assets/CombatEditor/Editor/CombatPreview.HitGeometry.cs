using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace CombatEditor.Authoring
{
    public enum CombatHitEditMode { None, Position, Rotation, Size }

    public readonly struct CombatHitEditValue
    {
        public readonly Vector3 center, rotationOffset, size;
        public readonly float radius, height;
        public CombatHitEditValue(Vector3 center, Vector3 rotationOffset, Vector3 size, float radius, float height)
        { this.center = center; this.rotationOffset = rotationOffset; this.size = size; this.radius = radius; this.height = height; }
    }

    public sealed partial class CombatPreview
    {
        sealed class HitOutline
        {
            public GameObject obj;
            public Mesh mesh;
        }

        // A separate graph samples hit-window boundaries without seeking the visible blend graph.
        sealed class HitSampler : IDisposable
        {
            public readonly GameObject root;
            public readonly Animator animator;
            CombatAnimationDriver animation;
            CombatActionRunner runner;
            CombatSandbox.Actor actor;
            float advancedDelta;
            public HitSampler(GameObject root)
            {
                this.root = root;
                animator = root.GetComponentInChildren<Animator>();
                animation = new CombatAnimationDriver(animator);
            }
            public void Bind(CombatSandbox.Actor value)
            {
                Unbind(); animation.Dispose(); animation = new CombatAnimationDriver(animator); actor = value; runner = value.runner;
                advancedDelta = 0;
                runner.Started += Start; runner.Ended += End; runner.Motion += Motion;
            }
            void Start(CombatActionStart start) => animation.Play(start);
            void End(CombatActionInstance instance, string reason)
            { EndPreviewAnimation(animation, instance, reason); }
            void Motion(CombatActionInstance instance, Vector3 delta, float turn)
            {
                actor.impactMotion.BeforeMotion(instance, runner.MotionSampleStart, root.transform, animator);
                root.transform.SetPositionAndRotation(actor.position, actor.rotation);
                float step = runner.MotionSampleDelta;
                animation.Evaluate(step, instance); advancedDelta += step;
            }
            public void BeginTick() => advancedDelta = 0;
            public void FinishTick()
            {
                FinishPreviewAnimation(animation, runner, advancedDelta);
            }
            public void Synchronize() => animation.Evaluate(0, runner.Current);
            public void Seek(CombatAction action, float cursor) => animation.Seek(action, cursor);
            void Unbind()
            { if (runner != null) { runner.Started -= Start; runner.Ended -= End; runner.Motion -= Motion; } runner = null; actor = null; }
            public void Dispose()
            { Unbind(); animation.Dispose(); if (root) Object.DestroyImmediate(root); }
        }

        readonly List<HitOutline> hitOutlines = new List<HitOutline>();
        readonly List<Vector3> hitVertices = new List<Vector3>();
        readonly List<int> hitIndices = new List<int>();
        Material selectedHitMaterial, sweepMaterial;
        GameObject sweepOutline;
        Mesh sweepMesh;
        HitSampler playerHitSampler, targetHitSampler;
        CombatAction selectedHitAction;
        CombatWindow selectedHit;
        CombatHitEditMode hitEditMode;
        Action<CombatHitEditValue> hitChanged;
        CombatEffectCue hitHandleCue;
        int sweepHash;
        bool sweepCached;
        int displayedHitCount;
        int hitUndoGroup = -1;
        public int DisplayedHitCount => displayedHitCount;
        public CombatWindow SelectedHit => selectedHit;

        void BeginHitEditUndo()
        { EndHitEditUndo(); Undo.IncrementCurrentGroup(); hitUndoGroup = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("调整命中范围"); }
        void EndHitEditUndo()
        { if (hitUndoGroup >= 0) { Undo.FlushUndoRecordObjects(); Undo.CollapseUndoOperations(hitUndoGroup); } hitUndoGroup = -1; }

        void InitializeHitPreview()
        {
            selectedHitMaterial = Material(new Color(1, .68f, .22f), true);
            sweepMaterial = Material(new Color(.25f, .58f, .65f), true);
            hitOutlines.Add(new HitOutline { obj = hitSphere, mesh = rangeMesh });
            sweepOutline = PathObject("命中扫掠轨迹", sweepMaterial); sweepOutline.SetActive(false);
            sweepMesh = new Mesh { name = "命中扫掠线框", hideFlags = HideFlags.HideAndDontSave }; sweepMesh.MarkDynamic();
            sweepOutline.GetComponent<MeshFilter>().sharedMesh = sweepMesh;
            playerHitSampler = MakeHitSampler(player); targetHitSampler = MakeHitSampler(target);
        }

        HitSampler MakeHitSampler(GameObject actor)
        {
            var root = Object.Instantiate(actor); root.name = actor.name + "命中姿态采样";
            foreach (var item in root.GetComponentsInChildren<Renderer>(true)) item.enabled = false;
            foreach (var item in root.GetComponentsInChildren<Transform>(true)) item.gameObject.hideFlags = HideFlags.HideAndDontSave;
            renderer.AddSingleGO(root); return new HitSampler(root);
        }

        void BindHitSamplers()
        {
            playerHitSampler.Bind(World.player); targetHitSampler.Bind(World.target);
            World.player.hitPoseProvider = window => SampleSimulationHit(World.player, playerHitSampler, window);
            World.target.hitPoseProvider = window => SampleSimulationHit(World.target, targetHitSampler, window);
        }

        CombatHitPose? SampleSimulationHit(CombatSandbox.Actor actor, HitSampler sampler, CombatWindow window)
        {
            sampler.root.transform.SetPositionAndRotation(actor.position, actor.rotation);
            sampler.Synchronize();
            if (CombatHitGeometry.TryResolve(sampler.root.transform, sampler.animator, window, out var value, out var reason)) return value;
            WarnPresentation(reason); return null;
        }

        void FinishHitSampling()
        {
            playerHitSampler?.FinishTick(); targetHitSampler?.FinishTick();
        }

        public void SetHitSelection(CombatAction action, CombatWindow window)
        {
            if (window != null && (window.kind != CombatWindowKind.Hit ||
                action?.windows?.Exists(item => item?.id == window.id) != true)) window = null;
            if (selectedHitAction == action && selectedHit == window) return;
            CancelHitSizeHandle(); sweepCached = false;
            selectedHitAction = window == null ? null : action; selectedHit = window;
            if (window == null) SetHitEdit(null, null, null, CombatHitEditMode.None);
            RefreshHitRanges();
        }

        public void SetHitEdit(CombatAction action, CombatWindow window, Action<CombatHitEditValue> changed,
            CombatHitEditMode mode = CombatHitEditMode.Position)
        {
            SetHitSelection(action, window);
            if (hitEditMode != mode || hitChanged == null || changed == null) CancelHitSizeHandle();
            hitEditMode = selectedHit == null ? CombatHitEditMode.None : mode; hitChanged = changed;
            if (hitEditMode == CombatHitEditMode.Position || hitEditMode == CombatHitEditMode.Rotation)
            {
                if (hitHandleCue == null) hitHandleCue = new CombatEffectCue { follow = true };
                SyncHitHandleCue();
                SetEffectEdit(hitHandleCue, (position, rotation) =>
                {
                    if (selectedHit == null || hitChanged == null) return;
                    var settings = selectedHit.detection;
                    hitChanged(new CombatHitEditValue(position, rotation, settings?.size ?? Vector3.one,
                        selectedHit.radius, settings?.height ?? 1.2f));
                    SyncHitHandleCue(); RefreshHitRanges();
                }, hitEditMode == CombatHitEditMode.Position ? CombatEffectEditMode.Position : CombatEffectEditMode.Rotation);
            }
            else if (editedEffect == hitHandleCue) SetEffectEdit(null, null, CombatEffectEditMode.None);
        }

        void SyncHitHandleCue()
        {
            if (hitHandleCue == null || selectedHit == null) return;
            var settings = selectedHit.detection;
            hitHandleCue.attachment = settings?.attachment ?? CombatEffectAttachment.ActorRoot;
            hitHandleCue.bone = settings?.bone ?? HumanBodyBones.RightHand;
            hitHandleCue.transformPath = settings?.transformPath ?? "";
            hitHandleCue.positionOffset = selectedHit.center;
            hitHandleCue.rotationOffset = settings?.rotationOffset ?? Vector3.zero;
        }

        void RefreshHitRanges()
        {
            if (renderer == null) return;
            var current = World == null ? null : (enemyDefinition ? World.target.runner.Current : World.player.runner.Current);
            if (World != null && current == null) { HideHitRanges(); return; }
            if (transition != null || locomotion != null) { HideHitRanges(); return; }
            Range(current?.Definition ?? pose, current?.Time ?? Cursor, enemyDefinition ? target.transform : player.transform);
        }

        void HideHitRanges()
        {
            displayedHitCount = 0;
            foreach (var outline in hitOutlines) if (outline.obj) outline.obj.SetActive(false);
            if (sweepOutline) sweepOutline.SetActive(false);
        }

        void UpdateHitRanges(CombatAction action, float cursor, Transform source)
        {
            HideHitRanges();
            if (!source || action?.windows == null) return;
            var animator = source.GetComponentInChildren<Animator>();
            var runner = World == null ? null : enemyDefinition ? World.target.runner : World.player.runner;
            foreach (var window in action.windows)
            {
                if (window == null || window.kind != CombatWindowKind.Hit) continue;
                bool active = cursor >= window.start && cursor < window.end;
                bool selected = action == selectedHitAction && selectedHit?.id == window.id;
                var effective = selected ? selectedHit : window;
                if (window.requireBuffBranch)
                {
                    if (runner != null)
                    {
                        effective = runner.States.Windows(CombatWindowKind.Hit).FirstOrDefault(item => item?.id == window.id);
                        if (effective == null) continue;
                        active = true;
                    }
                    else active = false;
                }
                if (!active && !selected) continue;
                if (!CombatHitGeometry.TryResolve(source, animator, effective, out var hit, out var reason))
                { WarnPresentation(reason); continue; }
                var outline = GetHitOutline(displayedHitCount++);
                outline.obj.GetComponent<MeshRenderer>().sharedMaterial = active ? rangeMaterial : selectedHitMaterial;
                BuildHitMesh(outline.mesh, hit);
                outline.obj.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); outline.obj.transform.localScale = Vector3.one;
                outline.obj.SetActive(true);
            }
            if (selectedHitAction == action && selectedHit?.detection?.sweep == true) UpdateSweepPreview(action, cursor, source);
        }

        HitOutline GetHitOutline(int index)
        {
            while (hitOutlines.Count <= index)
            {
                var obj = PathObject("命中范围线框 " + (hitOutlines.Count + 1), rangeMaterial);
                var mesh = new Mesh { name = "命中范围线框", hideFlags = HideFlags.HideAndDontSave }; mesh.MarkDynamic();
                obj.GetComponent<MeshFilter>().sharedMesh = mesh;
                hitOutlines.Add(new HitOutline { obj = obj, mesh = mesh });
            }
            return hitOutlines[index];
        }

        void BuildHitMesh(Mesh mesh, CombatHitPose hit)
        {
            hitVertices.Clear(); hitIndices.Clear(); AppendHitWire(hit, hitVertices, hitIndices);
            mesh.Clear(); mesh.SetVertices(hitVertices); mesh.SetIndices(hitIndices.ToArray(), MeshTopology.Lines, 0);
        }

        internal static void AppendHitWire(CombatHitPose hit, List<Vector3> vertices, List<int> indices)
        {
            void Line(Vector3 a, Vector3 b)
            { int i = vertices.Count; vertices.Add(hit.center + hit.rotation * a); vertices.Add(hit.center + hit.rotation * b); indices.Add(i); indices.Add(i + 1); }
            if (hit.shape == CombatHitShape.Box)
            {
                Vector3 half = hit.size * .5f;
                for (int axis = 0; axis < 3; axis++) for (int a = -1; a <= 1; a += 2) for (int b = -1; b <= 1; b += 2)
                {
                    var p = new Vector3(axis == 0 ? -half.x : a * half.x, axis == 1 ? -half.y : (axis == 0 ? a : b) * half.y, axis == 2 ? -half.z : b * half.z);
                    var q = p; q[axis] = half[axis]; Line(p, q);
                }
                return;
            }
            const int segments = 48;
            float radius = hit.radius, axisHalf = hit.shape == CombatHitShape.Capsule ? Mathf.Max(0, hit.height * .5f - radius) : 0;
            for (int plane = 0; plane < 3; plane++) for (int i = 0; i < segments; i++)
            {
                Vector3 Point(int step)
                {
                    float angle = step * Mathf.PI * 2 / segments;
                    float x = Mathf.Cos(angle) * radius, y = Mathf.Sin(angle) * radius;
                    var p = plane == 0 ? new Vector3(x, y, 0) : plane == 1 ? new Vector3(x, 0, y) : new Vector3(0, y, x);
                    if (plane != 1) p.y += Mathf.Sign(p.y) * axisHalf;
                    return p;
                }
                if (plane != 1 || axisHalf == 0) Line(Point(i), Point(i + 1));
                else
                {
                    Line(Point(i) + Vector3.up * axisHalf, Point(i + 1) + Vector3.up * axisHalf);
                    Line(Point(i) - Vector3.up * axisHalf, Point(i + 1) - Vector3.up * axisHalf);
                }
            }
        }

        float? AuditionImpactAngle()
        {
            var window = selectedHit;
            var action = selectedHitAction;
            if (window == null || action == null) return null;
            if (window.impactDirection != CombatImpactDirection.Automatic)
                return CombatImpactMotion.Angle(window, default);
            // Never seek a sampler owned by a running or paused trial.
            if (World != null)
                return World.LastHit is CombatHitResult hit && hit.windowId == window.id ? hit.impactAngle : null;
            if (window.detection == null || window.detection.attachment == CombatEffectAttachment.ActorRoot ||
                !CombatValidation.Finite(window.start) || !CombatValidation.Finite(window.end) ||
                window.start < 0 || window.end <= window.start) return null;

            var sampler = enemyDefinition ? targetHitSampler : playerHitSampler;
            float time = Cursor >= window.start && Cursor <= window.end ? Cursor : window.start;
            const float step = 1f / 60f;
            float from = Mathf.Max(0, time - step);
            float to = time > .001f ? time : Mathf.Min(window.end, time + step);
            if (!TryCenter(from, out var a) || !TryCenter(to, out var b)) return null;
            return CombatImpactMotion.Angle(window, b - a);

            bool TryCenter(float cursor, out Vector3 center)
            {
                sampler.Seek(action, cursor);
                var root = sampler.root.transform;
                if (!CombatHitGeometry.TryResolve(root, sampler.animator, window, out var pose, out _))
                { center = default; return false; }
                center = Quaternion.Inverse(root.rotation) * (pose.center - root.position);
                return true;
            }
        }

        void UpdateSweepPreview(CombatAction action, float cursor, Transform source)
        {
            if (World != null) return; // Trial shows current volumes; scrub shows the authored sweep path.
            float end = Mathf.Min(cursor, selectedHit.end);
            if (end <= selectedHit.start) return;
            int hash = JsonUtility.ToJson(action).GetHashCode();
            unchecked { hash = hash * 397 ^ cursor.GetHashCode(); hash = hash * 397 ^ source.position.GetHashCode(); hash = hash * 397 ^ source.rotation.GetHashCode(); hash = hash * 397 ^ action.GetHashCode(); }
            if (sweepCached && hash == sweepHash) { sweepOutline.SetActive(true); return; }
            sweepCached = true; sweepHash = hash; hitVertices.Clear(); hitIndices.Clear();
            var sampler = enemyDefinition ? targetHitSampler : playerHitSampler;
            int samples = Mathf.Clamp(Mathf.CeilToInt((end - selectedHit.start) * 60), 1, 96);
            bool havePrevious = false; CombatHitPose previous = default;
            for (int i = 0; i <= samples; i++)
            {
                float sampleTime = Mathf.Lerp(selectedHit.start, end, (float)i / samples);
                var motion = EnemyPreviewMotion(CombatMotion.Sample(action, sampleTime));
                sampler.root.transform.SetPositionAndRotation(motion.position + actorOffset, motion.rotation); sampler.Seek(action, sampleTime);
                if (!CombatHitGeometry.TryResolve(sampler.root.transform, sampler.animator, selectedHit, out var hit, out var reason))
                { WarnPresentation(reason); havePrevious = false; continue; }
                if (havePrevious && CombatHitGeometry.CanSweep(previous, hit, selectedHit.detection.maxSweepDistance))
                { int n = hitVertices.Count; hitVertices.Add(previous.center); hitVertices.Add(hit.center); hitIndices.Add(n); hitIndices.Add(n + 1); }
                if (i == 0 || i == samples || i % Mathf.Max(1, samples / 8) == 0) AppendHitWire(hit, hitVertices, hitIndices);
                previous = hit; havePrevious = true;
            }
            sweepMesh.Clear(); sweepMesh.SetVertices(hitVertices); sweepMesh.SetIndices(hitIndices.ToArray(), MeshTopology.Lines, 0);
            sweepOutline.SetActive(hitIndices.Count > 0);
        }

        void DrawHitHint(Rect rect)
        {
            if (selectedHit == null || selectedHitAction != pose || World != null || transition != null) return;
            bool active = !selectedHit.requireBuffBranch && Cursor >= selectedHit.start && Cursor < selectedHit.end;
            string text = selectedHit.requireBuffBranch ? "命中范围：配置预览 · 试打时由 Buff 分支决定" :
                active ? "命中范围：当前生效" : "命中范围：当前未生效（橙色仅供编辑）";
            if (hitEditMode != CombatHitEditMode.None) text += hitEditMode == CombatHitEditMode.Size ? " · 拖动方块调整尺寸" : " · 拖动手柄编辑";
            var style = new GUIStyle(EditorStyles.miniLabel) { clipping = TextClipping.Clip };
            style.normal.textColor = active ? new Color(1, .5f, .4f) : new Color(1, .75f, .35f);
            GUI.Label(new Rect(rect.x + 8, rect.yMax - 22, Mathf.Max(0, rect.width - 16), 18), text, style);
        }

        void DisposeHitPreview()
        {
            EndHitEditUndo();
            CancelHitSizeHandle(); selectedHit = null; selectedHitAction = null; hitChanged = null; hitEditMode = CombatHitEditMode.None; hitHandleCue = null;
            playerHitSampler?.Dispose(); targetHitSampler?.Dispose(); playerHitSampler = null; targetHitSampler = null;
            for (int i = 1; i < hitOutlines.Count; i++) if (hitOutlines[i].mesh) Object.DestroyImmediate(hitOutlines[i].mesh);
            hitOutlines.Clear(); displayedHitCount = 0;
            if (sweepMesh) Object.DestroyImmediate(sweepMesh); sweepMesh = null; sweepOutline = null; sweepCached = false;
            if (selectedHitMaterial) Object.DestroyImmediate(selectedHitMaterial); selectedHitMaterial = null;
            if (sweepMaterial) Object.DestroyImmediate(sweepMaterial); sweepMaterial = null;
        }
    }
}
