using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/镜头与反馈/摄像机镜头配置", fileName = "新镜头配置")]
    public sealed class CombatCameraProfile : ScriptableObject
    {
        public string displayName = "第三人称镜头";
        public string aliases = "camera third person orbit 镜头 摄像机";
        public float targetHeight = 1.2f;
        public float shoulderOffset;
        public float distance = 5.5f, minDistance = 1, maxDistance = 12;
        public float fieldOfView = 50;
        public float initialPitch = 22, minPitch = -35, maxPitch = 75;
        public float followDamping = .12f;
        public float horizontalSensitivity = .18f, verticalSensitivity = .18f;
        public bool invertVertical;
        public float zoomPerStep = .5f;
        public bool avoidObstacles = true;
        public LayerMask collisionLayers = ~0;
        public string ignoreTag = "Player";
        public float cameraRadius = .2f, collisionRecovery = .35f;
        public bool autoRecenter;
        public float recenterDelay = 1.5f, recenterSpeed = 90;
        public float lockTargetWeight = .35f, lockTurnSpeed = 360;
        public float freeMoveSpeed = 6;

        public List<string> Validate()
        {
            var errors = new List<string>();
            void Range(float value, float min, float max, string label)
            { if (!CombatValidation.Finite(value) || value < min || value > max) errors.Add(label + "必须在 " + min + " 至 " + max + " 之间。"); }
            Range(targetHeight, 0, 20, "跟随高度"); Range(shoulderOffset, -10, 10, "肩部偏移");
            Range(minDistance, .1f, 100, "最近距离"); Range(maxDistance, .1f, 100, "最远距离");
            Range(distance, .1f, 100, "初始距离");
            if (minDistance > maxDistance || distance < minDistance || distance > maxDistance) errors.Add("初始距离应在最近与最远距离之间。");
            Range(fieldOfView, 10, 120, "FOV"); Range(minPitch, -85, 85, "最低俯仰角"); Range(maxPitch, -85, 85, "最高俯仰角");
            Range(initialPitch, -85, 85, "初始俯仰角");
            if (minPitch > maxPitch || initialPitch < minPitch || initialPitch > maxPitch) errors.Add("初始俯仰角应在俯仰范围之间。");
            Range(followDamping, 0, 10, "跟随平滑时间");
            Range(horizontalSensitivity, 0, 10, "水平灵敏度"); Range(verticalSensitivity, 0, 10, "垂直灵敏度");
            Range(zoomPerStep, 0, 10, "滚轮缩放步长"); Range(cameraRadius, .01f, 1, "镜头碰撞半径");
            Range(collisionRecovery, 0, 10, "避障恢复时间"); Range(recenterDelay, 0, 60, "回正等待时间");
            Range(recenterSpeed, 0, 720, "回正速度"); Range(lockTargetWeight, 0, 1, "锁敌构图权重");
            Range(lockTurnSpeed, 0, 720, "锁敌转向速度"); Range(freeMoveSpeed, .1f, 100, "自由观察速度");
            return errors;
        }
    }

    [System.Serializable]
    public sealed class CombatCameraInputBinding
    {
        public bool holdToLook;
        public string lookButtonPath = "<Mouse>/rightButton";
        public string lookPath = "<Mouse>/delta";
        public string zoomPath = "<Mouse>/scroll";
        public string freeUpPath = "<Keyboard>/e", freeDownPath = "<Keyboard>/q";
        public CombatCameraInputBinding Copy() => (CombatCameraInputBinding)MemberwiseClone();
    }
}
