using System;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        static readonly GUIContent[] CameraKeyInterpolationLabels =
        {
            new GUIContent("缓入缓出"), new GUIContent("匀速"),
            new GUIContent("保持后切换"), new GUIContent("绕角色")
        };

        Action<Vector3, Vector3> BeginCameraShotDrag()
        {
            var action = Selected;
            var shot = timeline?.SelectedCameraShot;
            if (PreviewSuspended || !showPreviewCameraShot || transitionViewing || preview?.World != null ||
                !set || action == null || shot == null) return null;

            var selectedKey = timeline.SelectedCameraKeyframe;
            var key = selectedKey ?? shot.keyframes?.Find(item => item != null && item.normalizedTime == 0);
            if (key?.useGameplayCamera ?? shot.useGameplayCamera) return null;
            float time = key == null ? shot.startTime : Mathf.Lerp(shot.startTime, shot.endTime, key.normalizedTime);
            if (preview.Cursor != time) PreviewCameraShot(shot, key);
            if (!preview.BeginCameraShotPlacement(shot)) return null;
            if (!preview.TryGetCameraShotPlacement(out var initialOffset, out var initialLookAt, out _))
            {
                preview.EndCameraShotPlacement();
                return null;
            }

            var owner = set;
            return (offset, lookAt) =>
            {
                if (owner != set || Selected != action || timeline.SelectedCameraShot != shot ||
                    timeline.SelectedCameraKeyframe != selectedKey || (offset == initialOffset && lookAt == initialLookAt)) return;

                Undo.RecordObject(owner, "调整演出镜头构图");
                if (key == null)
                {
                    shot.offset = offset;
                    shot.lookAtOffset = lookAt;
                }
                else
                {
                    key.offset = offset;
                    key.lookAtOffset = lookAt;
                }
                EditorUtility.SetDirty(owner);
                detail?.MarkDirtyRepaint();
                Validate();
                PublishGraphEdits();
            };
        }

        void DrawSelectedCameraShot(SerializedProperty action)
        {
            var selectedShot = timeline.SelectedCameraShot;
            int index = Selected.cameraShots?.IndexOf(selectedShot) ?? -1;
            if (index < 0) return;
            var shot = action.FindPropertyRelative("cameraShots").GetArrayElementAtIndex(index);
            var key = timeline.SelectedCameraKeyframe;
            if (key != null)
            {
                int keyIndex = selectedShot.keyframes.IndexOf(key);
                var keyProperty = shot.FindPropertyRelative("keyframes").GetArrayElementAtIndex(keyIndex);
                InspectorSection("关键帧构图", () => DrawCameraFraming(keyProperty, selectedShot, key));
                if (key.normalizedTime > 0)
                {
                    var interpolation = keyProperty.FindPropertyRelative("interpolation");
                    var label = new GUIContent("进入方式", "从上一构图到这一帧的运镜：缓入缓出、匀速直线、保持上一构图直到此帧、绕角色缓动。");
                    using var edit = new EditorGUI.ChangeCheckScope();
                    int choice = EditorGUILayout.Popup(label, interpolation.enumValueIndex, CameraKeyInterpolationLabels);
                    if (edit.changed) interpolation.enumValueIndex = choice;
                }
                return;
            }

            EditorGUILayout.PropertyField(shot.FindPropertyRelative("displayName"), new GUIContent("镜头名称"));
            using (new EditorGUI.DisabledScope(preview?.PlacingCameraShot == true))
                if (GUILayout.Button(new GUIContent("在游标处添加关键帧", "将该时刻的构图存为关键帧。也可在镜头片段上右键添加。")))
                {
                    action.serializedObject.ApplyModifiedProperties();
                    timeline.AddCameraKeyframeAtCursor();
                    return;
                }
            var firstKey = selectedShot.keyframes?.Find(item => item != null && item.normalizedTime == 0);
            if (firstKey == null)
                InspectorSection("起始构图", () => DrawCameraFraming(shot, selectedShot, null));
            else if (GUILayout.Button("编辑起始构图（第 0 帧）"))
            {
                action.serializedObject.ApplyModifiedProperties();
                timeline.SelectCameraKeyframe(firstKey.id);
                return;
            }
            InspectorSection("镜头切换", () =>
            {
                DrawCameraBlend(shot.FindPropertyRelative("blendIn"), "切入时长（秒）",
                    "从镜头区间开始计时，跟随动作播放速度。区间较短时会加快切入。填 0 直接切换。");
                DrawCameraBlend(shot.FindPropertyRelative("blendOut"), "回切时长（秒）",
                    "离开区间或动作被打断后，回到角色的跟随视角。填 0 直接回切。");
            });
        }

        void DrawCameraFraming(SerializedProperty framing, CombatCameraShot shot, CombatCameraKeyframe key)
        {
            var useGameplay = framing.FindPropertyRelative("useGameplayCamera");
            var liveLabel = new GUIContent("实际镜头位置", "用实时跟随镜头的位置、朝向和视野参与运镜。可用作起点或回到跟随视角的关键帧。");
            const string hint = "预览按镜头配置展示初始视角。Play 模拟和正式运行时使用实时视角，包含转向、缩放和避障。";
            var fieldOfView = new GUIContent("垂直视野（°）", "减小角度会收紧画面，适合特写。");
            if (preview?.PlacingCameraShot == true && !preview.DraggingCameraShot)
            {
                using (var edit = new EditorGUI.ChangeCheckScope())
                {
                    preview.PlacementUsesGameplayCamera = EditorGUILayout.ToggleLeft(liveLabel, preview.PlacementUsesGameplayCamera);
                    if (preview.PlacementUsesGameplayCamera) EditorGUILayout.HelpBox(hint, MessageType.Info);
                    else
                    {
                        EditorGUILayout.LabelField(new GUIContent("在预览视口摆放镜头", "右键转向，右键加 WASDQE 移动，滚轮缩放。"));
                        preview.ShotPlacementFov = EditorGUILayout.Slider(fieldOfView, preview.ShotPlacementFov, 1, 179);
                    }
                    if (edit.changed) Repaint();
                }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("保存构图") && preview.TryGetCameraShotPlacement(out var offset, out var lookAt, out var fov))
                    {
                        useGameplay.boolValue = preview.PlacementUsesGameplayCamera;
                        if (!useGameplay.boolValue)
                        {
                            framing.FindPropertyRelative("offset").vector3Value = offset;
                            framing.FindPropertyRelative("lookAtOffset").vector3Value = lookAt;
                            framing.FindPropertyRelative("fieldOfView").floatValue = fov;
                        }
                        framing.serializedObject.ApplyModifiedProperties();
                        EndCameraShotPlacement();
                        RefreshSelection();
                    }
                    if (GUILayout.Button("取消")) EndCameraShotPlacement();
                }
                return;
            }

            using (new EditorGUI.DisabledScope(PreviewSuspended || preview == null))
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("预览构图")) PreviewCameraShot(shot, key);
                if (GUILayout.Button(new GUIContent("摆放镜头", "在姿态视口用和 Scene 一样的鼠标操作取景，再保存构图。")))
                {
                    PreviewCameraShot(shot, key);
                    if (preview.BeginCameraShotPlacement(shot)) preview.PlacementUsesGameplayCamera = useGameplay.boolValue;
                    UpdateStatus();
                }
            }
            useGameplay.boolValue = EditorGUILayout.ToggleLeft(liveLabel, useGameplay.boolValue);
            if (useGameplay.boolValue)
            {
                EditorGUILayout.HelpBox(hint, MessageType.Info);
                return;
            }
            DrawCameraShotOffset(framing.FindPropertyRelative("offset"), "镜头位置（米）",
                "以角色为原点，X 向右，Y 向上，Z 向前。Z 为正时，镜头位于角色前方。");
            DrawCameraShotOffset(framing.FindPropertyRelative("lookAtOffset"), "注视位置（米）",
                "镜头对准的目标点。以角色为原点，X 向右，Y 向上，Z 向前。");
            EditorGUILayout.Slider(framing.FindPropertyRelative("fieldOfView"), 1, 179, fieldOfView);
        }

        void EndCameraShotPlacement()
        {
            if (preview?.PlacingCameraShot != true) return;
            preview.EndCameraShotPlacement();
            UpdateStatus();
            Repaint();
        }

        static void DrawCameraShotOffset(SerializedProperty point, string label, string tooltip)
        {
            EditorGUILayout.LabelField(new GUIContent(label, tooltip));
            point.vector3Value = EditorGUILayout.Vector3Field(GUIContent.none, point.vector3Value);
        }

        static void DrawCameraBlend(SerializedProperty duration, string label, string tooltip)
        {
            using var edit = new EditorGUI.ChangeCheckScope();
            float seconds = EditorGUILayout.DelayedFloatField(new GUIContent(label, tooltip), duration.floatValue);
            if (edit.changed && CombatValidation.Finite(seconds)) duration.floatValue = Mathf.Max(0, seconds);
        }
    }
}
