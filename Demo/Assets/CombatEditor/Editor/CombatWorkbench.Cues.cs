using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] bool previewSoundEnabled = true;
        CombatEffectEditMode placementMode = CombatEffectEditMode.Position;
        internal static readonly string[] BoneLabels = {
            "骨盆", "左大腿", "右大腿", "左小腿", "右小腿", "左脚", "右脚", "脊柱", "胸部", "颈部", "头部",
            "左肩", "右肩", "左上臂", "右上臂", "左前臂", "右前臂", "左手", "右手", "左脚趾", "右脚趾", "左眼", "右眼", "下颌",
            "左拇指近节", "左拇指中节", "左拇指末节", "左食指近节", "左食指中节", "左食指末节", "左中指近节", "左中指中节", "左中指末节",
            "左无名指近节", "左无名指中节", "左无名指末节", "左小指近节", "左小指中节", "左小指末节",
            "右拇指近节", "右拇指中节", "右拇指末节", "右食指近节", "右食指中节", "右食指末节", "右中指近节", "右中指中节", "右中指末节",
            "右无名指近节", "右无名指中节", "右无名指末节", "右小指近节", "右小指中节", "右小指末节", "上胸部"
        };
        void DrawSelectedAudio(SerializedProperty action)
        {
            int index = Selected.audioCues?.FindIndex(cue => cue != null && cue.id == timeline.SelectionId) ?? -1;
            if (index < 0) return;
            var cue = action.FindPropertyRelative("audioCues").GetArrayElementAtIndex(index);
            if (timeline.SelectedBuffBranch is CombatAudioBuffBranch branch)
            {
                int branchIndex = timeline.SelectedAudio.buffBranches.FindIndex(item => item?.id == branch.id);
                if (branchIndex < 0) return;
                var details = cue.FindPropertyRelative("buffBranches").GetArrayElementAtIndex(branchIndex);
                DrawBuffBranchConditions(details);
                var clip = details.FindPropertyRelative("clip");
                var volume = details.FindPropertyRelative("volume");
                EditorGUILayout.PropertyField(clip, new GUIContent("替换音效"));
                EditorGUILayout.Slider(volume, 0, 1, new GUIContent("音量"));
                using (new EditorGUI.DisabledScope(!clip.objectReferenceValue || !previewSoundEnabled))
                    if (GUILayout.Button("试听")) preview?.AuditionAudio(clip.objectReferenceValue as AudioClip, volume.floatValue);
                return;
            }
            InspectorSection("声音", () =>
            {
                EditorGUILayout.PropertyField(cue.FindPropertyRelative("name"), new GUIContent("事件名称"));
                var defaultClip = cue.FindPropertyRelative("clip");
                EditorGUILayout.PropertyField(defaultClip, new GUIContent("默认音效资源", "没有匹配的 Buff 分支时使用。"));
                var clip = defaultClip.objectReferenceValue as AudioClip;
                if (clip)
                {
                    EditorGUILayout.Slider(cue.FindPropertyRelative("volume"), 0, 1, new GUIContent("音量"));
                    EditorGUILayout.LabelField("音效长度", clip.length.ToString("0.###") + " 秒");
                }
                else EditorGUILayout.LabelField("留空时，仅在触发时刻匹配 Buff 分支才播放。", EditorStyles.wordWrappedMiniLabel);
                if (Selected.sustain?.enabled == true && Selected.sustain.playback == CombatSustainPlayback.Loop)
                    EditorGUILayout.PropertyField(cue.FindPropertyRelative("repeatOnLoop"), new GUIContent("维持段每圈重播"));
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(!clip || !previewSoundEnabled))
                        if (GUILayout.Button("试听")) preview?.AuditionAudio(clip, cue.FindPropertyRelative("volume").floatValue);
                    if (GUILayout.Button("停止声音")) preview?.StopAudio();
                }
                EditorGUILayout.LabelField("播放到此时间点时触发；拖动时间不会播放声音。", EditorStyles.wordWrappedMiniLabel);
            });
        }
        void DrawSelectedEffect(SerializedProperty action)
        {
            int index = Selected.effectCues?.FindIndex(cue => cue != null && cue.id == timeline.SelectionId) ?? -1;
            if (index < 0) return;
            var cue = action.FindPropertyRelative("effectCues").GetArrayElementAtIndex(index);
            if (timeline.SelectedBuffBranch is CombatEffectBuffBranch branch)
            {
                int branchIndex = timeline.SelectedEffect.buffBranches.FindIndex(item => item?.id == branch.id);
                if (branchIndex < 0) return;
                var details = cue.FindPropertyRelative("buffBranches").GetArrayElementAtIndex(branchIndex);
                DrawBuffBranchConditions(details);
                EditorGUILayout.PropertyField(details.FindPropertyRelative("prefab"), new GUIContent("替换特效预制体"));
                if (GUILayout.Button("预览分支特效")) Seek(EffectPreviewTime(timeline.SelectedEffect));
                return;
            }
            InspectorSection("特效资源", () =>
            {
                EditorGUILayout.PropertyField(cue.FindPropertyRelative("name"), new GUIContent("事件名称"));
                var prefab = cue.FindPropertyRelative("prefab");
                prefab.objectReferenceValue = EditorGUILayout.ObjectField(
                    new GUIContent("默认特效预制体", "没有匹配的 Buff 分支时使用。"), prefab.objectReferenceValue, typeof(GameObject), false);
                EditorGUILayout.LabelField(prefab.objectReferenceValue ? "区间内显示，区间结束或动作被打断时清理。" :
                    "留空时，仅在进入区间且匹配 Buff 分支时播放特效。", EditorStyles.wordWrappedMiniLabel);
            });
            InspectorSection("放置与跟随", () =>
            {
                var attachment = cue.FindPropertyRelative("attachment");
                attachment.enumValueIndex = EditorGUILayout.Popup("挂点类型", attachment.enumValueIndex,
                    new[] { "角色根节点", "人形骨骼", "模型节点／武器" });
                if (attachment.enumValueIndex == (int)CombatEffectAttachment.Bone)
                {
                    var bone = cue.FindPropertyRelative("bone");
                    bone.enumValueIndex = EditorGUILayout.Popup("骨骼", Mathf.Clamp(bone.enumValueIndex, 0, BoneLabels.Length - 1), BoneLabels);
                }
                else if (attachment.enumValueIndex == (int)CombatEffectAttachment.TransformPath)
                {
                    var paths = preview?.EffectTransformPaths() ?? Array.Empty<string>();
                    var labels = new List<string> { "请选择模型节点" }; var ids = new List<string> { "" }; var searches = new List<string> { "none 无" };
                    foreach (var path in paths) { labels.Add(path); ids.Add(path); searches.Add(TransformSearchWords(path)); }
                    ChineseInspector.DrawReferencePopup(cue.FindPropertyRelative("transformPath"), "模型节点", labels, ids, searches);
                    EditorGUILayout.LabelField("路径相对角色动画组件；可以搜索中英文骨骼名。", EditorStyles.wordWrappedMiniLabel);
                }
                EditorGUILayout.PropertyField(cue.FindPropertyRelative("follow"), new GUIContent("持续跟随挂点", "关闭后固定在生成位置，适合地面冲击或飞散效果。"));
                EditorGUILayout.PropertyField(cue.FindPropertyRelative("positionOffset"), new GUIContent("局部位置（米）"));
                EditorGUILayout.PropertyField(cue.FindPropertyRelative("rotationOffset"), new GUIContent("局部朝向（度）"));
                EditorGUILayout.Space(3);
                EditorGUILayout.LabelField("在预览中调整", EditorStyles.miniBoldLabel);
                var next = (CombatEffectEditMode)GUILayout.Toolbar((int)placementMode, new[] { "关闭", "位置", "朝向" });
                if (next != placementMode) { placementMode = next; UpdateEffectEditor(); Repaint(); }
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("查看区间起点")) Seek(EffectPreviewTime(timeline.SelectedEffect));
                    if (GUILayout.Button("重置偏移"))
                    { cue.FindPropertyRelative("positionOffset").vector3Value = Vector3.zero; cue.FindPropertyRelative("rotationOffset").vector3Value = Vector3.zero; }
                }
                EditorGUILayout.LabelField("拖动预览中的坐标轴或旋转环；视角操作保持不变。", EditorStyles.wordWrappedMiniLabel);
            });
        }
        static string TransformSearchWords(string path)
        {
            var words = path + " model 模型 node 节点";
            var names = Enum.GetNames(typeof(HumanBodyBones));
            for (int i = 0; i < BoneLabels.Length && i < names.Length; i++)
                if (path.IndexOf(names[i], StringComparison.OrdinalIgnoreCase) >= 0) words += " " + BoneLabels[i];
            if (path.IndexOf("sword", StringComparison.OrdinalIgnoreCase) >= 0) words += " 剑 武器";
            if (path.IndexOf("weapon", StringComparison.OrdinalIgnoreCase) >= 0) words += " 武器";
            return words;
        }
        float EffectPreviewTime(CombatEffectCue cue)
            => cue == null ? 0 : Mathf.Min(cue.end - .00001f, cue.start + 1f / Mathf.Clamp(set ? set.authoringFps : 60, 1, 240));
        void UpdateEffectEditor()
        {
            if (preview == null) return;
            var cue = !cameraProfileViewing && !reactionProfileViewing && !targetSelectionViewing && !enemyOverviewViewing && string.IsNullOrEmpty(enemyNodeId) &&
                timeline?.SelectionKind == CombatTimelineItem.Effect ? timeline.SelectedEffect : null;
            if (timeline?.SelectedBuffBranch is CombatEffectBuffBranch)
            {
                preview.SetEffectEdit(null, null);
                return;
            }
            var owner = set; string actionId = Selected?.id, cueId = cue?.id;
            preview.SetEffectEdit(cue, (position, rotation) =>
            {
                if (!this || owner != set || Selected?.id != actionId || cameraProfileViewing || reactionProfileViewing || targetSelectionViewing || enemyOverviewViewing || !string.IsNullOrEmpty(enemyNodeId) ||
                    timeline?.SelectionKind != CombatTimelineItem.Effect || timeline.SelectionId != cueId) return;
                var item = Selected.effectCues?.Find(value => value != null && value.id == cueId);
                if (item == null) return;
                Undo.RecordObject(owner, placementMode == CombatEffectEditMode.Rotation ? "调整特效朝向" : "调整特效位置");
                item.positionOffset = position; item.rotationOffset = rotation; EditorUtility.SetDirty(owner);
                Seek(scrub?.value ?? EffectPreviewTime(item)); detail?.MarkDirtyRepaint(); Validate();
            }, placementMode);
        }
        void HandlePresentationSelection()
        {
            if (executionNavigationActive) return;
            UpdateEffectEditor();
            UpdateHitEditor();
            var cue = timeline?.SelectedEffect;
            if (timeline?.SelectionKind != CombatTimelineItem.Effect || cue == null) return;
            float time = scrub?.value ?? 0;
            Seek(preview?.World != null || time < cue.start || time >= cue.end ? EffectPreviewTime(cue) : time);
        }
    }
}
