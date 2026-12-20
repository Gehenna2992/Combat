using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.SceneManagement;

namespace CombatEditor.Authoring
{
    /// <summary>Extracts Animator root motion without editing the model, clip or active scene.</summary>
    [InitializeOnLoad]
    public static partial class CombatRootMotionBaker
    {
        static CombatRootMotionBaker()
        {
            CombatAnimationDriver.EditorPrepareActionPose = (animator, clip) =>
            {
                // The workbench can reuse these pose bindings for every trim of the clip.
                var action = new CombatAction { clip = clip, duration = clip.length };
                return TryBake(animator.gameObject, action, 60, true, out var data, out _) ? data : null;
            };
        }

        public static bool TryBake(GameObject model, CombatAction action, out CombatRootMotionData data, out string reason)
            => TryBake(model, action, 60, out data, out reason);

        public static bool TryBake(GameObject model, CombatAction action, int sampleRate,
            out CombatRootMotionData data, out string reason)
            => TryBake(model, action, sampleRate, false, out data, out reason);

        internal static bool TryBakeLocomotion(GameObject model, CombatAction action,
            out CombatRootMotionData data, out string reason)
            => TryBake(model, action, 120, true, out data, out reason);

        static bool TryBake(GameObject model, CombatAction action, int sampleRate, bool allowStationary,
            out CombatRootMotionData data, out string reason)
        {
            data = null; reason = null;
            if (!model) return Fail("请先指定带有效骨骼的预览模型", out reason);
            if (action == null || !action.clip) return Fail("请先指定动作动画", out reason);
            if (action.clip.legacy) return Fail("旧版动画不能用于根运动烘焙，请改用 Animator 动画", out reason);
            if (sampleRate < 1 || sampleRate > 240) return Fail("采样率应在 1～240 之间", out reason);
            if (!Finite(action.clipStart) || action.clipStart < 0 || !Finite(action.duration) || action.duration <= 0 ||
                action.clipStart + action.duration > action.clip.length + .0001f)
                return Fail("动作裁剪范围超出动画片段，请调整动画起点或动作时长后再烘焙", out reason);
            if (action.duration * sampleRate > 100000)
                return Fail("动作时长过长，请缩短裁剪范围后再烘焙", out reason);
            var source = model.GetComponentInChildren<Animator>(true);
            if (!source || !source.avatar || !source.avatar.isValid)
                return Fail("预览模型缺少有效的 Animator 与 Avatar", out reason);
            if (action.clip.humanMotion != source.avatar.isHuman)
                return Fail("动画与模型骨骼类型不匹配：人形动画需要人形 Avatar，通用动画需要通用 Avatar", out reason);
            if (!source.avatar.isHuman && !GenericPathsMatch(source.transform, action.clip))
                return Fail("通用动画的骨骼路径与预览模型不匹配，请使用动画对应的模型", out reason);

            Scene scene = default;
            GameObject holder = null;
            PlayableGraph graph = default;
            try
            {
                scene = EditorSceneManager.NewPreviewScene();
                holder = new GameObject("根运动烘焙（临时）") { hideFlags = HideFlags.HideAndDontSave };
                holder.SetActive(false);
                SceneManager.MoveGameObjectToScene(holder, scene);
                // Inactive parent prevents ExecuteAlways scripts from running on the clone.
                var clone = UnityEngine.Object.Instantiate(model, holder.transform, false);
                foreach (var script in clone.GetComponentsInChildren<MonoBehaviour>(true)) UnityEngine.Object.DestroyImmediate(script);
                foreach (var collider in clone.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(collider);
                foreach (var body in clone.GetComponentsInChildren<Rigidbody>(true)) UnityEngine.Object.DestroyImmediate(body);
                foreach (var animatorItem in clone.GetComponentsInChildren<Animator>(true)) animatorItem.enabled = false;
                foreach (var transform in clone.GetComponentsInChildren<Transform>(true)) transform.gameObject.hideFlags = HideFlags.HideAndDontSave;
                clone.transform.localPosition = Vector3.zero;
                clone.transform.localRotation = Quaternion.identity;
                var animator = clone.GetComponentInChildren<Animator>(true);
                animator.enabled = true;
                animator.runtimeAnimatorController = null;
                animator.applyRootMotion = true;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                animator.fireEvents = false;
                clone.SetActive(true); holder.SetActive(true);
                animator.Rebind();
                var animatorPosition = animator.transform.localPosition;
                var animatorRotation = animator.transform.localRotation;
                graph = PlayableGraph.Create("根运动离线采样");
                graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                var playable = AnimationClipPlayable.Create(graph, action.clip);
                playable.SetApplyFootIK(false); playable.SetApplyPlayableIK(false);
                playable.SetTime(action.clipStart);
                var output = AnimationPlayableOutput.Create(graph, "根运动采样", animator);
                output.SetSourcePlayable(playable);
                graph.Play(); graph.Evaluate(0);

                var originRotation = animator.transform.rotation;
                Vector3 position = Vector3.zero;
                float yaw = 0;
                var result = new CombatRootMotionData
                { clip = action.clip, clipStart = action.clipStart, duration = action.duration, sampleRate = sampleRate };
                result.samples.Add(new CombatRootMotionSample(0, Vector3.zero, 0));
                int count = Mathf.CeilToInt(action.duration * sampleRate);
                float previous = 0;
                bool hasMovement = false;
                for (int i = 1; i <= count; i++)
                {
                    float time = Mathf.Min((float)i / sampleRate, action.duration);
                    if (time <= previous) continue;
                    graph.Evaluate(time - previous);
                    var step = Quaternion.Inverse(originRotation) * animator.deltaPosition;
                    float turn = SignedYaw(animator.deltaRotation);
                    if (!Finite(step.x) || !Finite(step.y) || !Finite(step.z) || !Finite(turn))
                        return Fail("动画采样产生了非法根运动数值，无法烘焙", out reason);
                    position += step; yaw += turn;
                    hasMovement |= step.sqrMagnitude > .0000000001f || Mathf.Abs(turn) > .00001f;
                    result.samples.Add(new CombatRootMotionSample(time, position, yaw));
                    previous = time;
                }
                if (!hasMovement && !allowStationary)
                    return Fail("该动画在当前裁剪范围内没有有效根位移或根转向。Generic 动画：在 FBX 的 Animations → Motion → Root Motion Node 选择实际运动根节点，Apply 后重新烘焙。Humanoid 动画：检查根位置／转向的 Bake Into Pose，取消需要提取部分的勾选，Apply 后重新烘焙。就地动画请使用策划位移曲线。", out reason);
                if (!source.avatar.isHuman)
                {
                    if (allowStationary && action.clip.isLooping)
                    {
                        // The pose at exactly one cycle can wrap to frame zero. Record its
                        // left limit as well, so compensation never interpolates that reset
                        // backwards over the last ordinary sampling interval.
                        var last = result.samples[result.samples.Count - 1];
                        var before = result.samples[result.samples.Count - 2];
                        float tail = action.duration - Mathf.Min(.00001f, action.duration * .00001f);
                        if (tail > before.time)
                        {
                            float weight = (tail - before.time) / (last.time - before.time);
                            result.samples.Insert(result.samples.Count - 1, new CombatRootMotionSample(tail,
                                Vector3.Lerp(before.position, last.position, weight), Mathf.Lerp(before.yaw, last.yaw, weight)));
                        }
                    }
                    graph.Destroy(); graph = default;
                    animator.applyRootMotion = false;
                    animator.Rebind();
                    animator.transform.localPosition = animatorPosition;
                    animator.transform.localRotation = animatorRotation;
                    BakePoseCompensation(animator, action, result, ref graph);
                }
                data = result;
                return true;
            }
            catch (Exception exception)
            { return Fail("根运动烘焙失败：" + exception.Message, out reason); }
            finally
            {
                if (graph.IsValid()) graph.Destroy();
                if (holder) UnityEngine.Object.DestroyImmediate(holder);
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        static bool GenericPathsMatch(Transform root, AnimationClip clip)
        {
            foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                if (binding.type == typeof(Transform) && !string.IsNullOrEmpty(binding.path) && !root.Find(binding.path)) return false;
            return true;
        }
        static float SignedYaw(Quaternion rotation)
        {
            // Project the actual root heading onto the ground; never sample a hips bone.
            var forward = rotation * Vector3.forward;
            return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool Fail(string message, out string reason) { reason = message; return false; }
    }
}
