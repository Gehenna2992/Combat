using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    internal static class CombatCameraProfileGUI
    {
        static void Field(SerializedObject owner, string name, string label, string tip = "")
            => EditorGUILayout.PropertyField(owner.FindProperty(name), new GUIContent(label, tip));

        public static void Draw(SerializedObject owner)
        {
            float previous = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Clamp(EditorGUIUtility.currentViewWidth * .4f, 100, 135);
            try
            {
                Field(owner, "displayName", "镜头名称"); Field(owner, "aliases", "搜索别名");
                EditorGUILayout.Space(5); EditorGUILayout.LabelField("跟随与构图", EditorStyles.boldLabel);
                Field(owner, "targetHeight", "跟随高度（米）"); Field(owner, "shoulderOffset", "肩部偏移（米）", "正数偏向角色右肩，负数偏向左肩。");
                Field(owner, "distance", "初始距离（米）"); Field(owner, "minDistance", "最近距离（米）"); Field(owner, "maxDistance", "最远距离（米）");
                Field(owner, "fieldOfView", "FOV（°）"); Field(owner, "followDamping", "跟随平滑（秒）", "0 为立即跟随，较大值让跟随更柔和。");
                EditorGUILayout.Space(5); EditorGUILayout.LabelField("镜头操作", EditorStyles.boldLabel);
                Field(owner, "horizontalSensitivity", "水平灵敏度"); Field(owner, "verticalSensitivity", "垂直灵敏度"); Field(owner, "invertVertical", "反转纵轴");
                Field(owner, "zoomPerStep", "滚轮步长（米）"); Field(owner, "initialPitch", "初始俯仰（°）"); Field(owner, "minPitch", "最低俯仰（°）"); Field(owner, "maxPitch", "最高俯仰（°）");
                EditorGUILayout.Space(5);
                var collision = owner.FindProperty("avoidObstacles");
                collision.isExpanded = EditorGUILayout.Foldout(collision.isExpanded, "遮挡避让", true);
                if (collision.isExpanded)
                    using (new EditorGUI.IndentLevelScope())
                    {
                        Field(owner, "avoidObstacles", "启用避障");
                        if (collision.boolValue)
                        {
                            Field(owner, "collisionLayers", "障碍物层", "包含场景墙壁、地面；建议排除角色和武器所在层。");
                            Field(owner, "ignoreTag", "忽略 Tag", "带此 Tag 的碰撞体不参与避障；留空表示不按 Tag 排除。");
                            Field(owner, "cameraRadius", "碰撞半径（米）"); Field(owner, "collisionRecovery", "恢复平滑（秒）");
                        }
                    }
                var advanced = owner.FindProperty("autoRecenter");
                advanced.isExpanded = EditorGUILayout.Foldout(advanced.isExpanded, "高级设置", true);
                if (advanced.isExpanded)
                    using (new EditorGUI.IndentLevelScope())
                    {
                        Field(owner, "autoRecenter", "移动时自动回正");
                        if (advanced.boolValue) { Field(owner, "recenterDelay", "回正等待（秒）"); Field(owner, "recenterSpeed", "回正速度（°/秒）"); }
                        Field(owner, "lockTargetWeight", "锁敌构图权重", "0 以自身为中心，0.5 以双方中点为中心；由游戏逻辑 SetLockTarget 或模拟调试启用。");
                        Field(owner, "lockTurnSpeed", "锁敌转向（°/秒）"); Field(owner, "freeMoveSpeed", "自由观察（米/秒）");
                    }
            }
            finally { EditorGUIUtility.labelWidth = previous; }
        }
    }

    [CustomEditor(typeof(CombatCameraProfile))]
    public sealed class CombatCameraProfileInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update(); CombatCameraProfileGUI.Draw(serializedObject);
            if (serializedObject.ApplyModifiedProperties()) ChineseInspector.NotifyReferenceChanged(target);
            foreach (string error in ((CombatCameraProfile)target).Validate()) EditorGUILayout.HelpBox(error, MessageType.Error);
        }
    }

    [CustomEditor(typeof(CombatCameraController))]
    public sealed class CombatCameraControllerInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            void Field(string name, string label, string tip = "") => EditorGUILayout.PropertyField(serializedObject.FindProperty(name), new GUIContent(label, tip));
            Field("outputCamera", "输出 Camera", "留空时使用同一对象上的 Camera。"); Field("target", "跟随角色");
            Field("profile", "镜头配置", "留空时读取角色动作集的镜头配置。");
            Field("cameraRelativeMovement", "按镜头方向移动", "自动设置角色的移动参考镜头，移动衔接与选敌共用水平输入方向。");
            Field("readHardwareInput", "读取镜头输入", "从角色的输入配置读取；自定义输入桥接时关闭，用 ApplyLook 驱动。");
            Field("manageCursor", "自动捕获鼠标", "运行时直接鼠标转镜头会锁定并隐藏光标；Esc 释放，点击画面恢复。项目已有鼠标管理时关闭；独立 Play 模拟由视口管理。");
            serializedObject.ApplyModifiedProperties();
            EditorGUILayout.LabelField("由此组件求解 Cinemachine 跟随与避障；无需额外创建 CinemachineCamera 或 Brain。", EditorStyles.wordWrappedMiniLabel);
            if (Application.isPlaying && GUILayout.Button("重新读取配置并重置视角")) ((CombatCameraController)target).ResetView();
        }
    }
}
