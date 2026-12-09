using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public enum CombatFoot { Left, Right }
    public enum CombatFootstepEvent { LeftDown, LeftUp, RightDown, RightUp }

    [Serializable]
    public sealed class CombatFootstepMarker
    {
        public string id = Guid.NewGuid().ToString("N");
        public CombatFootstepEvent kind;
        // Whole-clip seconds. These markers do not use combat action cropping or normalized time.
        public float time;
        public CombatFootstepMarker Copy() => (CombatFootstepMarker)MemberwiseClone();
    }

    [CreateAssetMenu(menuName = "战斗编辑器/脚步同步配置", fileName = "新脚步配置")]
    public sealed class CombatFootstepProfile : ScriptableObject
    {
        public string displayName = "新脚步配置";
        public string aliases = "footstep locomotion";
        public AnimationClip clip;
        public bool looping;
        public int authoringFps = 60;
        public List<CombatFootstepMarker> markers = new List<CombatFootstepMarker>();
        // Prepared automatically against the preview/runtime model. Kept with the material
        // so Player builds can remove Generic skeleton motion without editor-only import APIs.
        [HideInInspector] public CombatRootMotionData rootMotion;
        [HideInInspector] public string rootMotionBakeSignature;
        public float Duration => clip ? clip.length : 0;
    }

    [Serializable]
    public struct CombatFootstepPhase
    {
        public CombatFoot foot;
        public bool contact;
        public float start;
        // A looping phase that crosses the clip boundary ends after the clip duration.
        public float end;
        public float progress;
        public float Duration => end - start;
    }

    [Serializable]
    public struct CombatFootstepMatch
    {
        public CombatFootstepPhase sourcePhase;
        public CombatFootstepPhase targetPhase;
        public float targetTime;
        // With neither foot supporting, the phases describe the shared flight interval.
        // Desired target rate = actual source playback rate * this interval-duration ratio.
        // This aligns the chosen support/flight phase, not the entire stride cycle.
        public float targetRateRatio;
        public bool sourceLeftContact;
        public bool sourceRightContact;
        public bool targetLeftContact;
        public bool targetRightContact;
    }
}
