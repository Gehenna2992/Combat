using System;
using System.Collections.Generic;
using UnityEditor;

using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        bool targetSelectionViewing;
        [SerializeField] CombatHitEditMode hitPlacementMode;

        internal void ShowTargetSelectionSettings()
        {
            ClearEnemyDetailContext(); reactionProfileViewing = false;
            targetSelectionViewing = true; inspectorScroll = Vector2.zero; UpdateDetails();
        }

        void DrawTargetSelectionSettings()
        {
            if (!set) { EditorGUILayout.LabelField("请选择动作集后编辑选敌设置。"); return; }
            inspectorScroll = EditorGUILayout.BeginScrollView(inspectorScroll);
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(180, detail.resolvedStyle.width - 22)));
            float old = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = 125;
            var owner = new SerializedObject(set); owner.Update();
            var settings = owner.FindProperty("targetSelection");
            EditorGUILayout.LabelField("选敌规则", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(settings.FindPropertyRelative("enabled"), new GUIContent("启用自动选敌", "动作启动时从有效敌人中选择目标；未选到敌人也能执行动作。"));
            if (settings.FindPropertyRelative("enabled").boolValue)
            {
                InspectorSection("可选范围", () =>
                {
                    DrawFields(settings, "distance", "angle", "height", "requireLineOfSight");
                    if (settings.FindPropertyRelative("requireLineOfSight").boolValue) DrawFields(settings, "obstacleLayers");
                    EditorGUILayout.LabelField("距离、方向与高度均以角色为基准；范围外的旧目标也会失效。", EditorStyles.wordWrappedMiniLabel);
                });
                InspectorSection("选择偏好", () =>
                {
                    var priority = settings.FindPropertyRelative("priority");
                    priority.enumValueIndex = EditorGUILayout.Popup("目标优先依据", priority.enumValueIndex, new[] { "输入方向优先", "距离最近优先" });
                    DrawFields(settings, "preferCurrent");
                    EditorGUILayout.LabelField("有方向输入时按输入方向选敌；无方向输入时按角色朝向选敌。", EditorStyles.wordWrappedMiniLabel);
                });
            }
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("选敌决定追踪谁。转向与靠近的区间、速度和最大幅度，在各动作的“攻击追踪”轨道中配置。", EditorStyles.wordWrappedMiniLabel);
            if (owner.ApplyModifiedProperties()) { EditorUtility.SetDirty(set); Validate(); Repaint(); }
            EditorGUIUtility.labelWidth = old;
            EditorGUILayout.EndVertical(); EditorGUILayout.EndScrollView();
        }

        void DrawTrackingDetails(SerializedProperty tracking)
        {
            if (tracking == null) return;
            EditorGUILayout.LabelField("在所选区间修正角色朝向与位移。动作基础位移仍在“位移制作”中编辑。", EditorStyles.wordWrappedMiniLabel);
            if (set?.targetSelection?.enabled != true)
            {
                EditorGUILayout.LabelField("先开启自动选敌，或由游戏逻辑指定目标；关闭自动选敌时不会主动寻找敌人。", EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("编辑选敌设置")) ShowTargetSelectionSettings();
            }
            InspectorSection("朝向修正", () =>
            {
                EditorGUILayout.PropertyField(tracking.FindPropertyRelative("rotate"), new GUIContent("转向目标"));
                if (tracking.FindPropertyRelative("rotate").boolValue) DrawFields(tracking, "maxTurnDegrees", "turnSpeed");
            });
            InspectorSection("距离修正", () =>
            {
                EditorGUILayout.PropertyField(tracking.FindPropertyRelative("approach"), new GUIContent("靠近目标"));
                if (tracking.FindPropertyRelative("approach").boolValue)
                {
                    DrawFields(tracking, "stopDistance", "maxCorrectionDistance", "correctionSpeed");
                    EditorGUILayout.LabelField("在基础位移上追加有限的接近修正；停止距离用于保留攻击间距。", EditorStyles.wordWrappedMiniLabel);
                }
            });
            EditorGUILayout.LabelField("追踪区间的开始与结束在上方或时间轴两端调整；没有有效目标时沿用动作基础位移。", EditorStyles.wordWrappedMiniLabel);
        }

        void DrawHitDetection(SerializedProperty window)
        {
            var detection = window.FindPropertyRelative("detection");
            var shape = detection.FindPropertyRelative("shape");
            shape.enumValueIndex = EditorGUILayout.Popup("检测形状", shape.enumValueIndex, new[] { "球体", "胶囊体", "盒体" });
            var attachment = detection.FindPropertyRelative("attachment");
            attachment.enumValueIndex = EditorGUILayout.Popup("挂点类型", attachment.enumValueIndex, new[] { "角色根节点", "人形骨骼", "模型节点／武器" });
            if (attachment.enumValueIndex == (int)CombatEffectAttachment.Bone)
            {
                var bone = detection.FindPropertyRelative("bone");
                var labels = new List<string>(BoneLabels) { "无效骨骼" };
                bone.enumValueIndex = EditorGUILayout.Popup("骨骼", Mathf.Clamp(bone.enumValueIndex, 0, labels.Count - 1), labels.ToArray());
            }
            else if (attachment.enumValueIndex == (int)CombatEffectAttachment.TransformPath)
            {
                var labels = new List<string> { "请选择模型节点" }; var ids = new List<string> { "" }; var searches = new List<string> { "none 无" };
                foreach (var path in preview?.EffectTransformPaths() ?? Array.Empty<string>())
                { labels.Add(path); ids.Add(path); searches.Add(TransformSearchWords(path)); }
                ChineseInspector.DrawReferencePopup(detection.FindPropertyRelative("transformPath"), "模型节点", labels, ids, searches);
            }
            EditorGUILayout.PropertyField(window.FindPropertyRelative("center"), new GUIContent("挂点局部位置（米）"));
            var kind = (CombatHitShape)shape.enumValueIndex;
            if (kind != CombatHitShape.Sphere) DrawFields(detection, "rotationOffset");
            if (kind == CombatHitShape.Box) DrawFields(detection, "size");
            else
            {
                DrawFields(window, "radius");
                if (kind == CombatHitShape.Capsule) DrawFields(detection, "height");
            }
            EditorGUILayout.Space(3);
            EditorGUILayout.LabelField("在预览中调整", EditorStyles.miniBoldLabel);
            var modes = kind == CombatHitShape.Sphere ? new[] { CombatHitEditMode.None, CombatHitEditMode.Position, CombatHitEditMode.Size } :
                new[] { CombatHitEditMode.None, CombatHitEditMode.Position, CombatHitEditMode.Rotation, CombatHitEditMode.Size };
            var modeLabels = kind == CombatHitShape.Sphere ? new[] { "关闭", "位置", "大小" } : new[] { "关闭", "位置", "朝向", "大小" };
            var next = modes[GUILayout.Toolbar(Mathf.Max(0, Array.IndexOf(modes, hitPlacementMode)), modeLabels)];
            if (next != hitPlacementMode) { hitPlacementMode = next; UpdateHitEditor(); Repaint(); }
            if (GUILayout.Button("查看窗口中段"))
            {
                var selectedWindow = timeline?.SelectedWindow;
                if (selectedWindow != null) Seek((selectedWindow.start + selectedWindow.end) * .5f);
            }
            EditorGUILayout.LabelField("所选范围持续显示；当前帧未生效时以橙色提示。", EditorStyles.wordWrappedMiniLabel);
            detection.isExpanded = EditorGUILayout.Foldout(detection.isExpanded, "扫掠与重复命中", true);
            if (detection.isExpanded)
                using (new CombatInspectorIndentScope())
                {
                    DrawFields(detection, "sweep");
                    if (detection.FindPropertyRelative("sweep").boolValue)
                    {
                        DrawFields(detection, "maxSweepDistance");
                        EditorGUILayout.LabelField("连接前后检测位置，减少高速武器漏判；超过距离上限只检测新位置，避免瞬移扫过整片区域。", EditorStyles.wordWrappedMiniLabel);
                    }
                    DrawFields(detection, "repeatInterval");
                    EditorGUILayout.LabelField("填 0 时每个敌人只命中一次。填正数时按游戏秒计算间隔，卡肉期间暂停计时。", EditorStyles.wordWrappedMiniLabel);
                }
        }

        void UpdateHitEditor()
        {
            if (preview == null) return;
            var item = !cameraProfileViewing && !reactionProfileViewing && !targetSelectionViewing && !enemyOverviewViewing && string.IsNullOrEmpty(enemyNodeId) &&
                timeline?.SelectionKind == CombatTimelineItem.Window && timeline.SelectedWindow?.kind == CombatWindowKind.Hit ? timeline.SelectedWindow : null;
            var branch = timeline?.SelectedBuffBranch as CombatHitBuffBranch;
            var effective = item != null && branch != null ? item.ApplyBranch(branch) : item;
            bool editable = item != null && hitInspectorPage == 0 && (branch == null || branch.Overrides(CombatHitSettingsPage.Attack));
            var owner = set; string actionId = Selected?.id, windowId = item?.id, branchId = branch?.id;
            preview.SetHitEdit(item == null ? null : Selected, effective, editable ? value =>
            {
                if (!this || !owner || set != owner || Selected?.id != actionId || cameraProfileViewing || targetSelectionViewing || reactionProfileViewing || enemyOverviewViewing ||
                    timeline?.SelectionKind != CombatTimelineItem.Window || timeline.SelectionId != windowId || timeline.SelectedBuffBranch?.id != branchId) return;
                var current = timeline.SelectedWindow;
                var currentBranch = timeline.SelectedBuffBranch as CombatHitBuffBranch;
                var settings = currentBranch == null ? current : currentBranch.Overrides(CombatHitSettingsPage.Attack) ? currentBranch.settings : null;
                if (settings == null) return;
                Undo.RecordObject(owner, "调整命中范围");
                settings.detection ??= new CombatHitDetection();
                settings.center = effective.center = value.center;
                settings.radius = effective.radius = value.radius;
                effective.detection = settings.detection;
                settings.detection.rotationOffset = value.rotationOffset;
                settings.detection.size = value.size;
                settings.detection.height = value.height;
                EditorUtility.SetDirty(owner); detail?.MarkDirtyRepaint(); Validate(); Repaint();
            } : null, editable ? hitPlacementMode : CombatHitEditMode.None);
        }

    }
}
