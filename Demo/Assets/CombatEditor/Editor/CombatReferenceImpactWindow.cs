using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    /// <summary>Non-modal, so references can be inspected before returning here to confirm.</summary>
    internal sealed class CombatReferenceImpactWindow : EditorWindow
    {
        UnityEngine.Object target;
        string heading;
        List<CombatReferenceLocation> references;
        Func<List<CombatReferenceLocation>> query;
        Func<bool> canDelete;
        Action delete;
        Label summary;
        ScrollView locations;
        Button confirm;

        internal static CombatReferenceImpactWindow Open(UnityEngine.Object asset, string title, List<CombatReferenceLocation> references,
            Func<List<CombatReferenceLocation>> refresh, Func<bool> valid = null, Action delete = null)
        {
            var window = CreateInstance<CombatReferenceImpactWindow>();
            window.target = asset; window.heading = title; window.references = references; window.query = refresh;
            window.canDelete = valid; window.delete = delete;
            window.titleContent = new GUIContent(delete == null ? "引用位置" : "删除前检查");
            window.minSize = new Vector2(420, 260); window.position = new Rect(160, 160, 590, 400);
            window.ShowUtility(); window.CreateGUI(); return window;
        }

        public void CreateGUI()
        {
            rootVisualElement.Clear();
            rootVisualElement.style.paddingLeft = rootVisualElement.style.paddingRight = 10;
            rootVisualElement.style.paddingTop = rootVisualElement.style.paddingBottom = 10;
            var title = new Label(heading ?? "引用位置"); title.style.unityFontStyleAndWeight = FontStyle.Bold;
            title.style.whiteSpace = WhiteSpace.Normal; rootVisualElement.Add(title);
            summary = new Label { name = "引用影响说明" }; summary.style.whiteSpace = WhiteSpace.Normal;
            summary.style.marginTop = 6; summary.style.marginBottom = 8; rootVisualElement.Add(summary);
            locations = new ScrollView { name = "引用位置列表" }; locations.style.flexGrow = 1; rootVisualElement.Add(locations);
            var footer = new VisualElement(); footer.style.flexDirection = FlexDirection.Row; footer.style.marginTop = 8;
            rootVisualElement.Add(footer);
            footer.Add(new Button(Refresh) { text = "刷新引用", name = "刷新引用位置" });
            var spacer = new VisualElement(); spacer.style.flexGrow = 1; footer.Add(spacer);
            footer.Add(new Button(Close) { text = delete == null ? "关闭" : "取消", name = "取消引用删除" });
            if (delete != null) { confirm = new Button(ConfirmDelete) { text = "确认删除", name = "确认引用删除" }; footer.Add(confirm); }
            DrawReferences();
        }

        void Refresh() { references = query?.Invoke() ?? new List<CombatReferenceLocation>(); DrawReferences(); }
        void DrawReferences()
        {
            if (locations == null) return; locations.Clear();
            bool valid = target && (canDelete?.Invoke() ?? true);
            int count = references?.Count ?? 0;
            summary.text = !valid ? "原配置已不存在，请关闭此窗口。" : delete == null ?
                count == 0 ? "未找到项目配置、场景或预制体中的引用。外部代码按标识查找不在审计范围内。" : "找到 " + count + " 处引用。点击定位；修改共享配置会影响这些引用方。" :
                "发现 " + count + " 处引用。删除后这些位置会留下缺失引用，其他配置不会自动改写；可用撤销恢复。点击定位后，可返回此窗口确认删除。";
            confirm?.SetEnabled(valid);
            foreach (var location in references ?? new List<CombatReferenceLocation>())
            {
                var row = new VisualElement(); row.style.flexDirection = FlexDirection.Row; row.style.marginBottom = 5;
                var label = new Label(location.Label); label.style.whiteSpace = WhiteSpace.Normal; label.style.flexGrow = 1;
                label.style.flexShrink = 1; label.tooltip = AssetDatabase.GetAssetPath(location.Asset);
                row.Add(label);
                row.Add(new Button(location.Locate) { text = "定位", tooltip = "打开对应资产、动作时间轴片段或行为节点" });
                locations.Add(row);
            }
        }

        internal void ConfirmDelete()
        {
            if (delete == null || !target || !(canDelete?.Invoke() ?? true)) { DrawReferences(); return; }
            delete(); Close();
        }
    }
}
