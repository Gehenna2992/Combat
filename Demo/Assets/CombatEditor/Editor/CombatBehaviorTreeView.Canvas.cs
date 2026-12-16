using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatBehaviorTreeView
    {
        static readonly Color WireColor = new Color(1f, .68f, .23f);
        (string parent, string child, int index) selectedWire;
        CombatBehaviorComment selectedComment;
        readonly Dictionary<CombatBehaviorComment, VisualElement> commentViews = new();
        Action cancelCommentDrag;

        (string parent, string child, int index) WireAt(Vector2 point)
        {
            (string, string, int) result = default;
            float nearest = 7f / zoom;
            foreach (var (parent, _) in views)
            {
                if (hiddenNodes.Contains(parent.id) || folded.Contains(parent.id) || parent.children == null) continue;
                Vector2 a = SafePosition(parent.position) + new Vector2(Width * .5f, CardHeight(parent));
                for (int i = 0; i < parent.children.Count; i++)
                {
                    var child = Find(parent.children[i]);
                    if (child == null || hiddenNodes.Contains(child.id)) continue;
                    Vector2 b = SafePosition(child.position) + new Vector2(Width * .5f, 0);
                    var midpoint = point - (a + b) * .5f;
                    if (Mathf.Abs(midpoint.x) <= (EdgeText(parent,child,i).Length > 2 ? 38 : 10) && Mathf.Abs(midpoint.y) <= 8) return (parent.id, child.id, i);
                    var tangent = WireTangent(a, b);
                    float distance = HandleUtility.DistancePointBezier(point, a, b, a + tangent, b - tangent);
                    if (distance > nearest) continue;
                    nearest = distance;
                    result = (parent.id, child.id, i);
                }
            }
            return result;
        }

        void Disconnect((string parent, string child, int index) wire)
        {
            var children = Find(wire.parent)?.children;
            if (children == null || (uint)wire.index >= children.Count || children[wire.index] != wire.child) return;
            Undo.RecordObject(tree, "断开行为树连线");
            children.RemoveAt(wire.index);
            Commit();
        }

        void ClearCanvasSelection()
        {
            if (selectedComment != null && commentViews.TryGetValue(selectedComment, out var box))
                SetBorder(box, selectedComment.color);
            selectedComment = null;
            if (selectedWire.parent == null) return;
            selectedWire = default;
            RefreshEdgeLabels();
            canvas.MarkDirtyRepaint();
        }

        void SelectCanvasItem(PointerDownEvent e)
        {
            if (e.button != 0 || capture != null || e.target != canvas && e.target != viewport) return;
            viewport.Focus();
            multi.Clear();
            SelectNode(null);
            var hit = WireAt(GraphPoint(e.position));
            if (hit.parent != null && Find(hit.parent)?.kind is CombatBehaviorNodeKind.WeightedSelector or CombatBehaviorNodeKind.ProbabilitySelector)
                SelectNode(hit.child);
            selectedWire = hit;
            if (hit.parent == null) BeginBox(e);
            RefreshEdgeLabels();
            canvas.MarkDirtyRepaint();
            e.StopImmediatePropagation();
        }

        void CanvasKey(KeyDownEvent e)
        {
            if (e.target == debugPanel) return;
            if (e.keyCode == KeyCode.Escape)
            {
                navigation.Cancel();
                EndBox();
                EndGesture();
                ClearCanvasSelection();
            }
            else if (capture != null) return;
            else if (e.keyCode == KeyCode.F) FocusSelection();
            else if (e.actionKey && e.keyCode == KeyCode.C) CopyNodes(false);
            else if (e.actionKey && e.keyCode == KeyCode.V) PasteNodes((viewport.contentRect.center-pan)/zoom);
            else if (e.actionKey && e.keyCode == KeyCode.D) Duplicate();
            else if (e.keyCode == KeyCode.Delete || e.keyCode == KeyCode.Backspace)
            {
                if (selectedWire.parent != null) Disconnect(selectedWire);
                else if (selectedComment != null) RemoveComment(selectedComment);
                else if (!string.IsNullOrEmpty(selectedId)) DeleteNode(selectedId);
            }
            else if (e.keyCode == KeyCode.C && e.modifiers == EventModifiers.None)
                NewComment(selectedId, viewport.contentRect.center, true);
            else return;
            e.StopImmediatePropagation();
        }

        bool ShowCanvasMenu(GenericMenu menu, VisualElement target, Vector2 local)
        {
            if (target?.userData is CombatBehaviorComment comment)
            {
                menu.AddItem(new GUIContent("编辑注释框"), false, () => EditComment(comment, local));
                menu.AddItem(new GUIContent("删除注释框（保留节点）"), false, () => RemoveComment(comment));
            }
            else
            {
                var wire = WireAt((local - pan) / zoom);
                if (wire.parent == null) return false;
                SelectNode(null);
                selectedWire = wire;
                RefreshEdgeLabels();
                canvas.MarkDirtyRepaint();
                var owner = tree;
                menu.AddItem(new GUIContent("断开连线（保留节点）"), false, () => { if (tree == owner) Disconnect(wire); });
            }
            menu.ShowAsContext();
            return true;
        }

        void NewComment(string nodeId, Vector2 local, bool center = false)
        {
            if (!tree) return;
            Vector2 size = new Vector2(420, 250);
            var bounds = new Rect((local - pan) / zoom - (center ? size * .5f : Vector2.zero), size);
            var node = Find(nodeId);
            if (node != null)
            {
                var branch = Descendants(nodeId);
                branch.Add(nodeId);
                Vector2 min = SafePosition(node.position), max = min;
                foreach (var item in views)
                {
                    if (!branch.Contains(item.data.id)) continue;
                    var p = SafePosition(item.data.position);
                    min = Vector2.Min(min, p);
                    max = Vector2.Max(max, p + new Vector2(0,CardHeight(item.data)));
                }
                bounds = Rect.MinMaxRect(min.x - 30, min.y - 94, max.x + Width + 30, max.y + 30);
            }
            EditComment(new CombatBehaviorComment { bounds = bounds, title = node?.displayName ?? "新注释" }, local, true);
        }

        void EditComment(CombatBehaviorComment comment, Vector2 local, bool create = false)
        {
            var owner = tree;
            UnityEditor.PopupWindow.Show(new Rect(viewport.LocalToWorld(local), Vector2.zero),
                new CommentEditor(comment, (title, description, color) =>
                {
                    if (!owner || owner != tree || !create && tree.comments?.Contains(comment) != true) return;
                    Undo.RecordObject(tree, create ? "添加行为树注释" : "编辑行为树注释");
                    comment.title = title;
                    comment.description = description;
                    comment.color = color;
                    if (create) (tree.comments ??= new List<CombatBehaviorComment>()).Add(comment);
                    Commit();
                }));
        }

        sealed class CommentEditor : PopupWindowContent
        {
            readonly Action<string, string, Color> save;
            string title, description;
            Color color;
            public CommentEditor(CombatBehaviorComment item, Action<string, string, Color> save)
            {
                this.save = save;
                title = item.title;
                description = item.description ?? "";
                color = item.color;
            }
            public override Vector2 GetWindowSize() => new Vector2(330, 224);
            public override void OnGUI(Rect rect)
            {
                GUILayout.Space(6);
                title = EditorGUILayout.TextField("注释标题", title);
                color = EditorGUILayout.ColorField(new GUIContent("区域颜色"), color, true, false, false);
                EditorGUILayout.LabelField("说明", EditorStyles.boldLabel);
                description = EditorGUILayout.TextArea(description, EditorStyles.textArea, GUILayout.Height(112));
                GUILayout.FlexibleSpace();
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("取消")) editorWindow.Close();
                    if (GUILayout.Button("保存"))
                    {
                        save(string.IsNullOrWhiteSpace(title) ? "注释" : title.Trim(), description.Trim(), color);
                        editorWindow.Close();
                    }
                }
                GUILayout.Space(5);
            }
        }

        void RemoveComment(CombatBehaviorComment item)
        {
            if (!tree || tree.comments?.Contains(item) != true) return;
            Undo.RecordObject(tree, "删除行为树注释");
            tree.comments.Remove(item);
            Commit();
        }

        static void PlaceBox(VisualElement box, Rect rect)
        {
            box.style.left = rect.x;
            box.style.top = rect.y;
            box.style.width = rect.width;
            box.style.height = rect.height;
        }

        static void SetBorder(VisualElement box, Color color)
        {
            box.style.borderTopColor = box.style.borderBottomColor = box.style.borderLeftColor = box.style.borderRightColor = color;
        }

        void BuildComments()
        {
            commentViews.Clear();
            if (!tree || tree.comments == null) return;
            foreach (var item in tree.comments)
            {
                if (item == null) continue;
                var box = new VisualElement { name = "行为注释-" + item.id, pickingMode = PickingMode.Ignore };
                commentViews[item] = box;
                box.style.position = Position.Absolute;
                box.style.overflow = Overflow.Hidden;
                box.style.backgroundColor = new Color(item.color.r, item.color.g, item.color.b, .10f);
                box.style.borderTopWidth = box.style.borderBottomWidth = box.style.borderLeftWidth = box.style.borderRightWidth = 2;
                SetBorder(box, item.color);
                PlaceBox(box, item.bounds);
                var header = new Label(item.title) { name = "注释标题", userData = item,
                    tooltip = item.title + "\n" + item.description + "\n双击编辑，拖动标题移动整组，按住 Shift 拖动只移动注释框" };
                header.style.flexShrink = 0;
                header.style.height = 29;
                header.style.paddingLeft = 10;
                header.style.unityTextAlign = TextAnchor.MiddleLeft;
                header.style.unityFontStyleAndWeight = FontStyle.Bold;
                header.style.fontSize = 14;
                header.style.color = Color.white;
                header.style.overflow = Overflow.Hidden;
                header.style.textOverflow = TextOverflow.Ellipsis;
                header.style.backgroundColor = Color.Lerp(new Color(.07f, .09f, .12f), item.color, .48f);
                box.Add(header);
                var note = new Label(item.description ?? "") { pickingMode = PickingMode.Ignore };
                note.style.whiteSpace = WhiteSpace.Normal;
                note.style.marginTop = 5;
                note.style.marginLeft = note.style.marginRight = 10;
                note.style.color = new Color(.85f, .88f, .93f);
                box.Add(note);
                var grip = new Label("◢") { name = "注释缩放", userData = item, tooltip = "拖动调整注释框大小" };
                grip.style.position = Position.Absolute;
                grip.style.right = grip.style.bottom = 0;
                grip.style.width = grip.style.height = 21;
                grip.style.fontSize = 16;
                grip.style.unityTextAlign = TextAnchor.MiddleCenter;
                grip.style.color = item.color;
                box.Add(grip);
                canvas.Add(box);
                EnableCommentDrag(header, item, false);
                EnableCommentDrag(grip, item, true);
            }
        }

        void EnableCommentDrag(VisualElement handle, CombatBehaviorComment item, bool resize)
        {
            Rect startBounds = default;
            (CombatBehaviorNode node, Button view, Vector2 position)[] members = null;
            (CombatBehaviorComment item, VisualElement view, Rect bounds)[] nested = null;
            void Preview(Vector2 delta)
            {
                var bounds = startBounds;
                if (resize) bounds.size = Vector2.Max(new Vector2(180, 96), bounds.size + delta);
                else bounds.position += delta;
                item.bounds = bounds;
                PlaceBox(commentViews[item], bounds);
                foreach (var member in members)
                {
                    member.node.position = member.position + delta;
                    member.view.style.left = member.node.position.x;
                    member.view.style.top = member.node.position.y;
                }
                foreach (var child in nested)
                {
                    var r = child.bounds;
                    r.position += delta;
                    child.item.bounds = r;
                    PlaceBox(child.view, r);
                }
                RefreshEdgeLabels();
                canvas.MarkDirtyRepaint();
            }
            handle.RegisterCallback<PointerDownEvent>(e =>
            {
                if (e.button != 0) return;
                e.StopImmediatePropagation();
                EndGesture();
                viewport.Focus();
                SelectNode(null);
                selectedComment = item;
                SetBorder(commentViews[item], WireColor);
                if (!resize && e.clickCount == 2)
                {
                    EditComment(item, viewport.WorldToLocal(e.position));
                    return;
                }
                bool group = !resize && !e.shiftKey;
                startBounds = item.bounds;
                members = views.Where(v => group && startBounds.Contains(v.data.position + new Vector2(Width, CardHeight(v.data)) * .5f))
                    .Select(v => (v.data, v.view, v.data.position)).ToArray();
                nested = commentViews.Where(v => group && v.Key != item && startBounds.Contains(v.Key.bounds.min)
                    && startBounds.Contains(v.Key.bounds.max)).Select(v => (v.Key, v.Value, v.Key.bounds)).ToArray();
                down = GraphPoint(e.position);
                capture = handle;
                pointer = e.pointerId;
                handle.CapturePointer(pointer);
            });
            handle.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (capture != handle || pointer != e.pointerId) return;
                var delta = GraphPoint(e.position) - down;
                if (cancelCommentDrag == null)
                {
                    if (delta.sqrMagnitude * zoom * zoom < 16) return;
                    Undo.RegisterCompleteObjectUndo(tree, resize ? "调整注释框大小" : "移动行为树注释");
                    cancelCommentDrag = () => Preview(Vector2.zero);
                }
                Preview(delta);
                e.StopImmediatePropagation();
            });
            handle.RegisterCallback<PointerUpEvent>(e =>
            {
                if (capture != handle || pointer != e.pointerId || e.button != 0) return;
                bool changed = cancelCommentDrag != null;
                if (changed) Preview(GraphPoint(e.position) - down);
                cancelCommentDrag = null;
                EndGesture();
                e.StopImmediatePropagation();
                if (changed)
                {
                    EditorUtility.SetDirty(tree);
                    NotifyChanged();
                }
            });
            handle.RegisterCallback<PointerCaptureOutEvent>(_ => { if (capture == handle) EndGesture(); });
        }
    }
}
