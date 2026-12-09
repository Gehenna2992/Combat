using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool cameraProfileViewing;

        internal void ShowCameraSettings()
        {
            ClearEnemyDetailContext(); reactionProfileViewing = false;
            cameraProfileViewing = true; inspectorScroll = Vector2.zero; UpdateDetails();
        }

        void DrawCameraSettings()
        {
            if (!set) { EditorGUILayout.LabelField("请选择动作集后编辑镜头。"); return; }
            inspectorScroll = EditorGUILayout.BeginScrollView(inspectorScroll);
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(Mathf.Max(180, detail.resolvedStyle.width - 22))))
            {
                var owner = new SerializedObject(set); owner.Update();
                EditorGUILayout.PropertyField(owner.FindProperty("cameraProfile"), new GUIContent("镜头配置", "此动作集在 Play 模拟和正式场景中使用的镜头配置。"));
                if (owner.ApplyModifiedProperties()) { Validate(); UpdateDetails(); }
                if (!set.cameraProfile)
                {
                    EditorGUILayout.LabelField("未指定时使用默认第三人称镜头。创建配置后可调整距离、灵敏度和避障。", EditorStyles.wordWrappedMiniLabel);
                    if (GUILayout.Button("创建镜头配置"))
                    {
                        string path = EditorUtility.SaveFilePanelInProject("创建镜头配置", "新镜头配置", "asset", "保存可复用的镜头配置");
                        if (!string.IsNullOrEmpty(path))
                        {
                            var asset = ScriptableObject.CreateInstance<CombatCameraProfile>();
                            AssetDatabase.CreateAsset(asset, path); Undo.RegisterCreatedObjectUndo(asset, "创建镜头配置");
                            Undo.RecordObject(set, "引用镜头配置"); set.cameraProfile = asset; EditorUtility.SetDirty(set); Validate(); UpdateDetails();
                        }
                    }
                }
                else
                {
                    EditorGUILayout.LabelField("共享配置 · " + set.cameraProfile.displayName, EditorStyles.miniBoldLabel);
                    var serialized = new SerializedObject(set.cameraProfile); serialized.Update();
                    CombatCameraProfileGUI.Draw(serialized);
                    if (serialized.ApplyModifiedProperties()) { ChineseInspector.NotifyReferenceChanged(set.cameraProfile); Validate(); }
                }
                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("运行时默认移动鼠标转镜头。输入与自由观察按键在“输入与战斗模组 → 输入配置 → 镜头操作”中设置；修改后重置 Play 模拟以重新读取。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("编辑镜头输入")) CombatConfigurationWindow.Open(set);
                EditorGUILayout.LabelField("正式场景：在 Camera 上添加“第三人称镜头”，指定角色；默认读取角色动作集的镜头配置。", EditorStyles.wordWrappedMiniLabel);
            }
            EditorGUILayout.EndScrollView();
        }

        void ValidateCameraSettings()
        {
            var entries = new System.Collections.Generic.List<CombatDiagnosticEntry>();
            if (set && set.cameraProfile)
                entries.AddRange(set.cameraProfile.Validate().Select((message, index) => CombatDiagnosticEntry.Error("camera-" + index, "摄像机镜头", message, set.cameraProfile)));
            if (set && set.inputProfile)
                entries.AddRange(set.inputProfile.CameraBindingWarnings().Select((message, index) => CombatDiagnosticEntry.Warning("camera-input-" + index, "镜头输入", message, set.inputProfile)));
            diagnostics?.SetGroup(DiagnosticGroup("combat.camera"), entries);
        }
    }
}
