using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        readonly Dictionary<CombatActionSet, CombatGraphDocument> temporaryActionLayouts = new Dictionary<CombatActionSet, CombatGraphDocument>();
        readonly List<(CombatAction action, string category, VisualElement view)> actionListRows = new List<(CombatAction, string, VisualElement)>();
        readonly Dictionary<string, Foldout> actionCategoryViews = new Dictionary<string, Foldout>(StringComparer.Ordinal);
        CombatActionSet actionListSelectionOwner, actionDragOwner;
        CombatAction actionListSelection;
        string actionDragId, actionDragCategory, actionDropId;
        VisualElement actionDragView, actionDropView;
        int actionDragPointer = -1;
        bool actionDragging, actionDropAfter;
        Vector2 actionDragStart, actionDragPosition;
        IVisualElementScheduledItem actionDragScroll;

        static string ActionCategory(CombatAction action) => string.IsNullOrWhiteSpace(action?.module) ? "" : action.module.Trim();
        static string CategoryName(string category) => string.IsNullOrEmpty(category) ? "未分类" : category;

        CombatGraphDocument ActionListLayout(CombatActionSet owner, bool create = false)
        {
            if (!owner) return null;
            if (!string.IsNullOrEmpty(AssetDatabase.GetAssetPath(owner))) return CombatGraphDocument.For(owner, create);
            if (temporaryActionLayouts.TryGetValue(owner, out var layout)) return layout;
            if (!create) return null;
            layout = ScriptableObject.CreateInstance<CombatGraphDocument>();
            layout.hideFlags = HideFlags.HideAndDontSave;
            temporaryActionLayouts.Add(owner, layout);
            return layout;
        }

        static List<int> OrderedActionListIndices(CombatActionSet owner, CombatGraphDocument layout)
        {
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var id in layout?.actionListOrder ?? new List<string>())
                if (!string.IsNullOrEmpty(id) && !ranks.ContainsKey(id)) ranks.Add(id, ranks.Count);
            return Enumerable.Range(0, owner?.actions?.Count ?? 0).Where(i => owner.actions[i] != null)
                .OrderBy(i => !string.IsNullOrEmpty(owner.actions[i].id) && ranks.TryGetValue(owner.actions[i].id, out int rank) ? rank : int.MaxValue)
                .ThenBy(i => i).ToList();
        }

        void SaveActionListLayout(CombatGraphDocument layout)
        {
            EditorUtility.SetDirty(layout);
            if (AssetDatabase.Contains(layout)) AssetDatabase.SaveAssetIfDirty(layout);
            CombatGraphChanges.Publish(layout, this);
        }

        void SetActionCategoryCollapsed(CombatActionSet owner, string category, bool collapsed)
        {
            if (set != owner) return;
            var layout = ActionListLayout(owner, true);
            layout.collapsedActionCategories ??= new List<string>();
            bool alreadyCollapsed = layout.collapsedActionCategories.Contains(category);
            if (alreadyCollapsed == collapsed) return;
            if (collapsed) layout.collapsedActionCategories.Add(category);
            else layout.collapsedActionCategories.Remove(category);
            SaveActionListLayout(layout);
        }

        void RefreshCategorizedActionList()
        {
            EndActionListDrag(); actionListRows.Clear(); actionCategoryViews.Clear();
            if (assets == null) return;
            var scroll = assets.scrollOffset;
            assets.Clear();
            if (!set) return;
            var owner = set;
            var layout = ActionListLayout(owner);
            if (actionListSelectionOwner != owner || actionListSelection != Selected)
            {
                actionListSelectionOwner = owner; actionListSelection = Selected;
                if (Selected != null && layout?.collapsedActionCategories?.Contains(ActionCategory(Selected)) == true)
                    SetActionCategoryCollapsed(owner, ActionCategory(Selected), false);
            }
            bool searching = !string.IsNullOrWhiteSpace(filter);
            var matches = new HashSet<int>(MatchingActionIndices(owner, filter));
            var ordered = OrderedActionListIndices(owner, layout);
            // Categories keep their source appearance order, independent of row ordering.
            foreach (var sourceGroup in (owner.actions ?? new List<CombatAction>()).Where(a => a != null).GroupBy(ActionCategory))
            {
                string category = sourceGroup.Key;
                var indices = ordered.Where(i => matches.Contains(i) && ActionCategory(owner.actions[i]) == category).ToList();
                if (indices.Count == 0) continue;
                string count = searching ? indices.Count + "/" + sourceGroup.Count() : indices.Count.ToString();
                var group = new Foldout { name = "动作分类-" + category, text = CategoryName(category) + "（" + count + "）",
                    value = searching || layout?.collapsedActionCategories?.Contains(category) != true,
                    tooltip = "动作分类，仅用于整理列表。点击展开或收起；在分类内拖动动作行调整显示顺序。" };
                group.style.flexShrink = 0; group.style.marginBottom = 4;
                group.contentContainer.style.marginLeft = 12;
                group.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target == group && !searching) SetActionCategoryCollapsed(owner, category, !evt.newValue);
                });
                actionCategoryViews.Add(category, group); assets.Add(group);
                foreach (int index in indices) AddActionListRow(group, owner, index, category);
            }
            if (actionCategoryViews.Count == 0)
                assets.Add(new Label(searching ? "没有匹配的动作，请调整搜索词。" : "还没有动作，点击“新建动作”开始配置。"));
            assets.scrollOffset = scroll;
        }

        void AddActionListRow(Foldout group, CombatActionSet owner, int index, string category)
        {
            var action = owner.actions[index]; string id = action.id;
            var row = new VisualElement { name = "动作列表行-" + id };
            row.style.flexDirection = FlexDirection.Row; row.style.flexShrink = 0; row.style.minHeight = 30;
            row.style.marginBottom = 2;
            var grip = new Label("≡") { name = "动作排序手柄-" + id, pickingMode = PickingMode.Ignore };
            grip.style.width = 14; grip.style.unityTextAlign = TextAnchor.MiddleCenter; grip.style.opacity = .5f;
            row.Add(grip);
            var button = new Button(() => SelectListAction(owner, action)) { name = "动作列表项-" + id, text = action.displayName,
                tooltip = action.displayName + "\n动作分类：" + CategoryName(category) + "\n英文别名：" + action.aliases + "\n左键选择；在分类内拖动排序；右键复制或删除动作" };
            button.style.flexGrow = 1; button.style.flexShrink = 1; button.style.minWidth = 0;
            button.style.minHeight = 28; button.style.height = StyleKeyword.Auto;
            button.style.whiteSpace = WhiteSpace.Normal; button.style.overflow = Overflow.Hidden;
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            if (index == selected) button.style.backgroundColor = new Color(.22f, .4f, .55f);
            button.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                evt.menu.AppendAction("复制动作", _ =>
                {
                    if (!owner || owner != set || owner.actions?.Contains(action) != true) return;
                    SelectListAction(owner, action);
                    Duplicate();
                }, _ => owner && set == owner && owner.actions?.Contains(action) == true
                    ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                evt.menu.AppendAction("删除动作", _ => RequestDeleteAction(owner, id),
                    _ => set == owner && owner && owner.actions?.Any(item => item != null && item.id == id) == true
                        ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                evt.StopPropagation();
            }));
            row.Add(button); group.Add(row); actionListRows.Add((action, category, row));
            row.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0 || set != owner) return;
                EndActionListDrag(); actionDragOwner = owner; actionDragId = id; actionDragCategory = category;
                actionDragView = row; actionDragPointer = evt.pointerId;
                actionDragStart = actionDragPosition = evt.position;
                button.Focus(); row.CapturePointer(evt.pointerId); evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            row.RegisterCallback<PointerMoveEvent>(evt =>
            {
                if (actionDragView != row || evt.pointerId != actionDragPointer) return;
                actionDragPosition = evt.position;
                if (!actionDragging && (actionDragPosition - actionDragStart).sqrMagnitude < 25) return;
                if (!actionDragging)
                {
                    actionDragging = true; row.style.opacity = .55f;
                    actionDragScroll = assets.schedule.Execute(ScrollActionListDrag).Every(16);
                }
                UpdateActionListDrop(); evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
            row.RegisterCallback<PointerUpEvent>(evt =>
            {
                if (actionDragView != row || evt.button != 0) return;
                bool dragged = actionDragging; string targetId = actionDropId; bool after = actionDropAfter;
                EndActionListDrag(); evt.StopImmediatePropagation();
                if (dragged) ReorderActionList(owner, id, targetId, after);
                else SelectListAction(owner, action);
            }, TrickleDown.TrickleDown);
            row.RegisterCallback<PointerCaptureOutEvent>(_ => { if (actionDragView == row) EndActionListDrag(); });
            row.RegisterCallback<PointerCancelEvent>(_ => EndActionListDrag());
            row.RegisterCallback<DetachFromPanelEvent>(_ => { if (actionDragView == row) EndActionListDrag(); });
            row.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Escape || actionDragView != row) return;
                EndActionListDrag(); evt.StopImmediatePropagation();
            }, TrickleDown.TrickleDown);
        }

        void SelectListAction(CombatActionSet owner, CombatAction action)
        {
            if (!owner || set != owner) return;
            int index = owner.actions?.IndexOf(action) ?? -1;
            if (index >= 0) Select(index);
        }

        void ClearActionListDrop()
        {
            if (actionDropView != null) { actionDropView.style.borderTopWidth = 0; actionDropView.style.borderBottomWidth = 0; }
            actionDropView = null; actionDropId = null;
        }

        void UpdateActionListDrop()
        {
            ClearActionListDrop();
            if (!actionDragging || actionDragOwner != set || assets == null || !assets.contentViewport.worldBound.Contains(actionDragPosition)) return;
            foreach (var item in actionListRows)
            {
                if (item.action.id == actionDragId || item.category != actionDragCategory || !actionCategoryViews[item.category].value ||
                    !item.view.worldBound.Contains(actionDragPosition)) continue;
                actionDropId = item.action.id; actionDropView = item.view;
                actionDropAfter = actionDragPosition.y >= item.view.worldBound.center.y;
                item.view.style.borderTopColor = item.view.style.borderBottomColor = new Color(.35f, .65f, 1);
                if (actionDropAfter) item.view.style.borderBottomWidth = 2; else item.view.style.borderTopWidth = 2;
                break;
            }
        }

        void ScrollActionListDrag()
        {
            if (!actionDragging || assets == null) return;
            var view = assets.contentViewport.worldBound;
            if (actionDragPosition.x < view.xMin || actionDragPosition.x > view.xMax ||
                actionDragPosition.y < view.yMin - 40 || actionDragPosition.y > view.yMax + 40) return;
            float direction = actionDragPosition.y < view.yMin + 20 ? -1 : actionDragPosition.y > view.yMax - 20 ? 1 : 0;
            if (direction != 0) { assets.scrollOffset += new Vector2(0, direction * 8); UpdateActionListDrop(); }
        }

        bool ReorderActionList(CombatActionSet owner, string sourceId, string targetId, bool after)
        {
            if (!owner || set != owner || string.IsNullOrEmpty(sourceId) || string.IsNullOrEmpty(targetId) || sourceId == targetId) return false;
            var source = owner.Find(sourceId); var target = owner.Find(targetId);
            if (source == null || target == null || ActionCategory(source) != ActionCategory(target)) return false;
            var existing = ActionListLayout(owner);
            var ids = OrderedActionListIndices(owner, existing).Select(i => owner.actions[i].id).ToList();
            var reordered = new List<string>(ids); reordered.Remove(sourceId);
            reordered.Insert(reordered.IndexOf(targetId) + (after ? 1 : 0), sourceId);
            if (ids.SequenceEqual(reordered)) return false;
            var layout = ActionListLayout(owner, true);
            Undo.RegisterCompleteObjectUndo(layout, "调整分类内动作顺序");
            layout.actionListOrder = reordered;
            SaveActionListLayout(layout); RefreshList(); Repaint();
            return true;
        }

        void EndActionListDrag()
        {
            actionDragScroll?.Pause(); actionDragScroll = null;
            var row = actionDragView; int pointer = actionDragPointer;
            actionDragView = null; actionDragPointer = -1; actionDragging = false;
            actionDragOwner = null; actionDragId = actionDragCategory = null;
            if (row != null) { row.style.opacity = 1; if (pointer >= 0 && row.HasPointerCapture(pointer)) row.ReleasePointer(pointer); }
            ClearActionListDrop();
        }

        void ReleaseActionList()
        {
            EndActionListDrag();
            foreach (var layout in temporaryActionLayouts.Values) if (layout) { Undo.ClearUndo(layout); DestroyImmediate(layout); }
            temporaryActionLayouts.Clear(); actionListRows.Clear(); actionCategoryViews.Clear();
        }
    }
}
