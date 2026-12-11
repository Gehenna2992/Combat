using UnityEngine;

namespace CombatEditor
{
    public static class CombatLocomotionSpeed
    {
        public static float Target(CombatLocomotionControlSettings control, CombatLocomotionStateBinding state)
        {
            return control.speedSource == CombatLocomotionSpeedSource.StateTarget && state != null && state.overrideMovementSpeed
                ? state.movementSpeed : control.targetSpeed;
        }

        public static float Approach(float current, float target, CombatLocomotionControlSettings control, float delta)
        {
            if (delta <= 0) return current;
            if (target > current && control.acceleration == 0) return target;
            return Mathf.MoveTowards(current, target, (target > current ? control.acceleration : control.deceleration) * delta);
        }

    }

    public sealed partial class CombatAnimationDriver
    {
        int movementRateHash;
        float movementRateSaved;
        bool movementRateOwned;

        public bool TryAdaptMovementAnimation(CombatLocomotionProfile profile, CombatLocomotionStateBinding binding, float speed, out string reason)
        {
            reason = "";
            if (!binding.adaptAnimationRate || binding.role == CombatLocomotionStateRole.Idle || binding.role == CombatLocomotionStateRole.Stop)
            { ReleaseMovementAnimationRate(); return true; }
            if (!binding.IsValidated(profile) || binding.validation?.dedicatedSpeedParameter != true || string.IsNullOrWhiteSpace(binding.speedParameter))
            { ReleaseMovementAnimationRate(); reason = binding.displayName + "：动画速度适配需要该状态专属的 float 播放倍率参数，请在 Controller 的状态 Speed Multiplier 中绑定并校验。"; return false; }
            if (IsCoordinatingLocomotion) return true;
            int hash = Hash(binding.speedParameter);
            if (movementRateOwned && movementRateHash != hash) ReleaseMovementAnimationRate();
            if (!movementRateOwned)
            {
                if (!TryGetFloat(binding.speedParameter, out movementRateSaved) || !CombatValidation.Finite(movementRateSaved) || movementRateSaved <= 0)
                { reason = binding.displayName + "：播放倍率参数必须为有限正数。"; return false; }
                movementRateHash = hash; movementRateOwned = true;
            }
            float rate = Mathf.Clamp(speed / binding.animationReferenceSpeed, binding.minimumAnimationRate, binding.maximumAnimationRate);
            controller.SetFloat(hash, movementRateSaved * rate);
            return true;
        }

        public void ReleaseMovementAnimationRate()
        {
            if (movementRateOwned && Parameter(movementRateHash, AnimatorControllerParameterType.Float))
                controller.SetFloat(movementRateHash, movementRateSaved);
            movementRateOwned = false;
        }
    }
}
