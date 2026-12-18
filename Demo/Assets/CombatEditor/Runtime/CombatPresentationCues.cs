using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatAudioLoopPlayback { Inherit, Repeat, Once }

    [Serializable]
    public sealed class CombatAudioBuffBranch : CombatBuffBranch
    {
        public AudioClip clip;
        public float volume = 1;
        public CombatAudioLoopPlayback loopPlayback;
        public CombatAudioBuffBranch Copy() => CopyBranch<CombatAudioBuffBranch>();
    }

    [Serializable]
    public sealed class CombatEffectBuffBranch : CombatBuffBranch
    {
        public GameObject prefab;
        public bool overridePlacement;
        [HideInInspector] public bool placementInitialized;
        public CombatEffectCuePlacement placement = new CombatEffectCuePlacement();

        public CombatEffectBuffBranch Copy()
        {
            var copy = CopyBranch<CombatEffectBuffBranch>();
            copy.placement = placement?.CopyPlacement();
            return copy;
        }
    }

    [Serializable]
    public sealed class CombatAudioCue
    {
        public string id = Guid.NewGuid().ToString("N");
        public string name = "音效";
        public float start;
        public AudioClip clip;
        public float volume = 1;
        public bool repeatOnLoop = true;
        public List<CombatAudioBuffBranch> buffBranches = new List<CombatAudioBuffBranch>();

        public CombatAudioCue Copy()
        {
            var copy = (CombatAudioCue)MemberwiseClone();
            copy.buffBranches = buffBranches?.ConvertAll(branch => branch?.Copy()) ?? new List<CombatAudioBuffBranch>();
            return copy;
        }

        internal CombatAudioCue ApplyBranch(CombatAudioBuffBranch branch)
        {
            var copy = (CombatAudioCue)MemberwiseClone();
            copy.clip = branch.clip;
            copy.volume = branch.volume;
            if (branch.loopPlayback != CombatAudioLoopPlayback.Inherit)
                copy.repeatOnLoop = branch.loopPlayback == CombatAudioLoopPlayback.Repeat;
            return copy;
        }
    }

    public enum CombatEffectAttachment { ActorRoot, Bone, TransformPath }

    [Serializable]
    public class CombatEffectCuePlacement
    {
        public CombatEffectAttachment attachment = CombatEffectAttachment.ActorRoot;
        public HumanBodyBones bone = HumanBodyBones.RightHand;
        public string transformPath = "";
        public Vector3 positionOffset, rotationOffset;
        public bool follow = true;

        public CombatEffectCuePlacement CopyPlacement()
        {
            var copy = new CombatEffectCuePlacement();
            copy.SetPlacement(this);
            return copy;
        }

        protected void SetPlacement(CombatEffectCuePlacement source)
        {
            attachment = source.attachment;
            bone = source.bone;
            transformPath = source.transformPath;
            positionOffset = source.positionOffset;
            rotationOffset = source.rotationOffset;
            follow = source.follow;
        }
    }

    [Serializable]
    public sealed class CombatEffectCue : CombatEffectCuePlacement
    {
        public string id = Guid.NewGuid().ToString("N");
        public string name = "特效";
        public float start;
        public float end = .5f;
        public GameObject prefab;
        public List<CombatEffectBuffBranch> buffBranches = new List<CombatEffectBuffBranch>();

        public CombatEffectCue Copy()
        {
            var copy = (CombatEffectCue)MemberwiseClone();
            copy.buffBranches = buffBranches?.ConvertAll(branch => branch?.Copy()) ?? new List<CombatEffectBuffBranch>();
            return copy;
        }

        public CombatEffectCue ApplyBranch(CombatEffectBuffBranch branch)
        {
            var copy = (CombatEffectCue)MemberwiseClone();
            copy.prefab = branch.prefab;
            if (branch.overridePlacement && branch.placement != null) copy.SetPlacement(branch.placement);
            return copy;
        }
    }

    public static class CombatEffectPlacement
    {
        public static bool TryResolveAnchor(Transform root, Animator animator, CombatEffectCue cue, out Transform anchor, out string reason)
        {
            anchor = null; reason = "";
            if (!root || cue == null) { reason = "缺少角色或特效配置"; return false; }
            switch (cue.attachment)
            {
                case CombatEffectAttachment.ActorRoot: anchor = root; return true;
                case CombatEffectAttachment.Bone:
                    if (!animator || !animator.avatar || !animator.avatar.isValid || !animator.isHuman)
                    { reason = "骨骼挂点需要有效的人形角色"; return false; }
                    if (!Enum.IsDefined(typeof(HumanBodyBones), cue.bone) || cue.bone == HumanBodyBones.LastBone)
                    { reason = "骨骼挂点无效"; return false; }
                    anchor = animator.GetBoneTransform(cue.bone);
                    if (!anchor) { reason = "角色缺少所选人形骨骼，请改选骨骼或使用模型节点挂点"; return false; }
                    return true;
                case CombatEffectAttachment.TransformPath:
                    if (string.IsNullOrWhiteSpace(cue.transformPath)) { reason = "未填写特效挂点路径"; return false; }
                    anchor = (animator ? animator.transform : root).Find(cue.transformPath);
                    if (!anchor) { reason = "角色中找不到特效挂点：" + cue.transformPath; return false; }
                    return true;
                default: reason = "特效挂点类型无效"; return false;
            }
        }

        public static bool TryResolve(Transform root, Animator animator, CombatEffectCue cue, out Vector3 position, out Quaternion rotation, out Transform anchor)
            => TryResolve(root, animator, cue, out position, out rotation, out anchor, out _);

        public static bool TryResolve(Transform root, Animator animator, CombatEffectCue cue, out Vector3 position, out Quaternion rotation, out Transform anchor, out string reason)
        {
            position = Vector3.zero; rotation = Quaternion.identity;
            if (!TryResolveAnchor(root, animator, cue, out anchor, out reason)) return false;
            position = anchor.TransformPoint(cue.positionOffset);
            rotation = anchor.rotation * Quaternion.Euler(cue.rotationOffset);
            return true;
        }
    }

    public static class CombatPresentationValidation
    {
        public static void Validate(CombatAction action, List<string> errors, string prefix = "", CombatAbilityLibrary library = null)
        {
            // Absent lists belong to assets authored before presentation tracks existed.
            var ids = new HashSet<string>();
            if (action.audioCues != null) foreach (var cue in action.audioCues)
            {
                if (cue == null) { errors.Add(prefix + "存在空音效事件"); continue; }
                if (string.IsNullOrWhiteSpace(cue.id) || !ids.Add(cue.id)) errors.Add(prefix + "音效事件标识缺失或重复");
                if (!CombatValidation.Finite(cue.start) || cue.start < 0 || cue.start >= action.duration) errors.Add(prefix + cue.name + "：音效时间应在动作范围内");
                if (!CombatValidation.Finite(cue.volume) || cue.volume < 0 || cue.volume > 1) errors.Add(prefix + cue.name + "：音量应在 0～1 之间");
                if (!cue.clip && cue.buffBranches?.Exists(branch => branch?.enabled == true) != true)
                    errors.Add(prefix + cue.name + "：请选择默认音效资源，或配置启用的 Buff 分支");
                if (cue.buffBranches == null || cue.buffBranches.Count == 0) continue;
                var branchIds = new HashSet<string>();
                foreach (var branch in cue.buffBranches)
                {
                    string label = prefix + cue.name + "／" + (branch?.displayName ?? "Buff 分支") + "：";
                    if (!CombatValidation.ValidateBuffBranch(branch, branchIds, library, errors, label)) continue;
                    if (!branch.clip) errors.Add(label + "未选择音效资源");
                    if (!CombatValidation.Finite(branch.volume) || branch.volume < 0 || branch.volume > 1)
                        errors.Add(label + "音量应在 0～1 之间");
                    if (!Enum.IsDefined(typeof(CombatAudioLoopPlayback), branch.loopPlayback)) errors.Add(label + "循环播放方式无效");
                }
            }
            ids.Clear();
            if (action.effectCues != null) foreach (var cue in action.effectCues)
            {
                if (cue == null) { errors.Add(prefix + "存在空特效区间"); continue; }
                if (string.IsNullOrWhiteSpace(cue.id) || !ids.Add(cue.id)) errors.Add(prefix + "特效区间标识缺失或重复");
                if (!CombatValidation.Finite(cue.start) || !CombatValidation.Finite(cue.end) || cue.start < 0 || cue.end <= cue.start || cue.end > action.duration)
                    errors.Add(prefix + cue.name + "：特效区间应在动作范围内且结束晚于开始");
                if (!cue.prefab && cue.buffBranches?.Exists(branch => branch?.enabled == true) != true)
                    errors.Add(prefix + cue.name + "：请选择默认特效预制体，或配置启用的 Buff 分支");
                ValidateEffectPlacement(cue, errors, prefix + cue.name + "：");
                if (cue.buffBranches == null || cue.buffBranches.Count == 0) continue;
                var branchIds = new HashSet<string>();
                foreach (var branch in cue.buffBranches)
                {
                    string label = prefix + cue.name + "／" + (branch?.displayName ?? "Buff 分支") + "：";
                    if (!CombatValidation.ValidateBuffBranch(branch, branchIds, library, errors, label)) continue;
                    if (!branch.prefab) errors.Add(label + "未选择特效资源");
                    if (branch.overridePlacement) ValidateEffectPlacement(branch.placement, errors, label);
                }
            }
            ValidateCameraShots(action, errors, prefix, ids);
        }

        static void ValidateEffectPlacement(CombatEffectCuePlacement placement, List<string> errors, string label)
        {
            if (placement == null) { errors.Add(label + "缺少特效放置与跟随配置"); return; }
            if (!Enum.IsDefined(typeof(CombatEffectAttachment), placement.attachment)) errors.Add(label + "特效挂点类型无效");
            if (placement.attachment == CombatEffectAttachment.Bone &&
                (!Enum.IsDefined(typeof(HumanBodyBones), placement.bone) || placement.bone == HumanBodyBones.LastBone))
                errors.Add(label + "骨骼挂点无效");
            if (placement.attachment == CombatEffectAttachment.TransformPath && string.IsNullOrWhiteSpace(placement.transformPath))
                errors.Add(label + "未填写特效挂点路径");
            if (!Finite(placement.positionOffset) || !Finite(placement.rotationOffset)) errors.Add(label + "特效偏移存在非法数值");
        }

        static void ValidateCameraShots(CombatAction action, List<string> errors, string prefix, HashSet<string> ids)
        {
            if (action.cameraShots == null || action.cameraShots.Count == 0) return;
            ids.Clear();
            var validRanges = new List<CombatCameraShot>(action.cameraShots.Count);
            foreach (var shot in action.cameraShots)
            {
                if (shot == null) { errors.Add(prefix + "存在空演出镜头"); continue; }
                string label = prefix + "演出镜头「" + shot.displayName + "」：";
                if (string.IsNullOrWhiteSpace(shot.id) || !ids.Add(shot.id)) errors.Add(label + "标识缺失或重复");
                if (!CombatValidation.Finite(shot.startTime) || !CombatValidation.Finite(shot.endTime) || shot.startTime < 0
                    || shot.endTime <= shot.startTime || shot.endTime > action.duration)
                    errors.Add(label + "区间应在动作范围内且结束晚于开始");
                else validRanges.Add(shot);
                if (!CombatValidation.Finite(shot.blendIn) || shot.blendIn < 0 || !CombatValidation.Finite(shot.blendOut) || shot.blendOut < 0)
                    errors.Add(label + "切入和回切时长必须是有限的非负数");
                if (!shot.HasValidFraming())
                    errors.Add(label + "请分开镜头位置和注视点，使用有效的坐标及 1～179 度视野角");
                ValidateCameraKeyframes(shot, errors, label);
            }

            validRanges.Sort((first, second) => first.startTime.CompareTo(second.startTime));
            CombatCameraShot longest = null;
            foreach (var shot in validRanges)
            {
                if (longest != null && shot.startTime < longest.endTime)
                    errors.Add(prefix + "演出镜头「" + longest.displayName + "」与「" + shot.displayName + "」的区间重叠，请调整开始或结束时间");
                if (longest == null || shot.endTime > longest.endTime) longest = shot;
            }
        }

        static void ValidateCameraKeyframes(CombatCameraShot shot, List<string> errors, string prefix)
        {
            if (shot.keyframes == null || shot.keyframes.Count == 0) return;
            var ids = new HashSet<string>();
            var times = new List<float>(shot.keyframes.Count);
            for (int i = 0; i < shot.keyframes.Count; i++)
            {
                var key = shot.keyframes[i];
                string label = prefix + "关键帧 " + (i + 1) + "：";
                if (key == null) { errors.Add(label + "配置为空"); continue; }
                if (string.IsNullOrWhiteSpace(key.id) || !ids.Add(key.id)) errors.Add(label + "标识缺失或重复");
                if (key.HasValidTime()) times.Add(key.normalizedTime);
                else errors.Add(label + "时间应在镜头区间的 0%～100% 内");
                if (!key.HasValidFraming()) errors.Add(label + "请分开镜头位置和注视点，使用有效的坐标及 1～179 度视野角");
                if (!key.HasValidInterpolation()) errors.Add(label + "过渡方式无效");
            }

            times.Sort();
            for (int i = 1; i < times.Count; i++)
            {
                if (times[i] - times[i - 1] > CombatCameraShot.KeyTimeTolerance
                    && Mathf.Lerp(shot.startTime, shot.endTime, times[i]) != Mathf.Lerp(shot.startTime, shot.endTime, times[i - 1])) continue;
                errors.Add(prefix + "关键帧时间重复，请拉开关键帧之间的间隔");
                break;
            }
        }

        static bool Finite(Vector3 value) => CombatValidation.Finite(value.x) && CombatValidation.Finite(value.y) && CombatValidation.Finite(value.z);
    }
}
