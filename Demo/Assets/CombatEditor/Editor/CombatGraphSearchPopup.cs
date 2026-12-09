using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    internal sealed class CombatGraphSearchItem
    {
        internal string Id, Title, Keywords;
        internal CombatGraphSearchItem(string id, string title, string keywords) { Id = id; Title = title; Keywords = keywords; }
    }

    /// <summary>A transient search picker; it adds no permanent pane to graph workspaces.</summary>
    internal sealed class CombatGraphSearchPopup : PopupWindowContent
    {
        readonly Func<IEnumerable<CombatGraphSearchItem>> source;
        readonly Action<string> select;
        readonly string title;
        string query = "";
        Vector2 scroll;
        int selected;
        bool focus = true;
        internal CombatGraphSearchPopup(Func<IEnumerable<CombatGraphSearchItem>> source, Action<string> select, string title = "查找节点")
        { this.source = source; this.select = select; this.title = title; }
        internal static List<CombatGraphSearchItem> Match(IEnumerable<CombatGraphSearchItem> items, string query)
            => (items ?? Enumerable.Empty<CombatGraphSearchItem>()).Where(item => item != null && ChineseInspector.MatchesReferenceSearch(item.Title + " " + item.Keywords, query)).ToList();
        public override Vector2 GetWindowSize() => new Vector2(360, 280);
        public override void OnGUI(Rect rect)
        {
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            GUI.SetNextControlName("战斗图节点查找");
            string next = EditorGUILayout.TextField(query, EditorStyles.toolbarSearchField);
            if (next != query) { query = next; selected = 0; scroll = Vector2.zero; }
            if (focus) { focus = false; EditorGUI.FocusTextInControl("战斗图节点查找"); }
            var matches = Match(source(), query);
            selected = Mathf.Clamp(selected, 0, Mathf.Max(0, matches.Count - 1));
            var evt = Event.current;
            if (evt.type == EventType.KeyDown)
            {
                if (evt.keyCode == KeyCode.Escape) { editorWindow.Close(); evt.Use(); return; }
                if (evt.keyCode == KeyCode.DownArrow || evt.keyCode == KeyCode.UpArrow)
                { selected = Mathf.Clamp(selected + (evt.keyCode == KeyCode.DownArrow ? 1 : -1), 0, Mathf.Max(0, matches.Count - 1)); evt.Use(); editorWindow.Repaint(); }
                else if ((evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) && matches.Count > 0)
                { Choose(matches[selected].Id); return; }
            }
            using (var scope = new EditorGUILayout.ScrollViewScope(scroll))
            {
                scroll = scope.scrollPosition;
                if (matches.Count == 0) EditorGUILayout.LabelField("没有匹配项，可用中文名称或英文别名搜索。", EditorStyles.wordWrappedMiniLabel);
                for (int i = 0; i < matches.Count; i++)
                {
                    var item = matches[i];
                    Color previous = GUI.backgroundColor;
                    if (i == selected) GUI.backgroundColor = new Color(.45f, .7f, 1);
                    bool choose = GUILayout.Button(new GUIContent(item.Title, item.Keywords), EditorStyles.miniButton, GUILayout.MinHeight(24));
                    GUI.backgroundColor = previous;
                    if (choose) { Choose(item.Id); return; }
                }
            }
            EditorGUILayout.LabelField("多个关键词用空格分隔；点击或回车确认，Esc 关闭。", EditorStyles.wordWrappedMiniLabel);
        }
        void Choose(string id) { editorWindow.Close(); select(id); GUIUtility.ExitGUI(); }
    }
}
