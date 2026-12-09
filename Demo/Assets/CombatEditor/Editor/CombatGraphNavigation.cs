using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    // Reserve right drag for navigation; show editing menus only after a right click.
    internal sealed class CombatGraphNavigation
    {
        readonly VisualElement viewport;
        readonly Func<Vector2> getPan;
        readonly Action<Vector2> setPan;
        readonly Action cancelEditingGesture;
        readonly Action<VisualElement, Vector2> contextClick;
        int pointer = -1;
        Vector2 down, initialPan;
        VisualElement target;
        bool dragging;

        internal CombatGraphNavigation(VisualElement viewport, Func<Vector2> getPan, Action<Vector2> setPan,
            Action cancelEditingGesture, Action<VisualElement, Vector2> contextClick)
        {
            this.viewport = viewport; this.getPan = getPan; this.setPan = setPan;
            this.cancelEditingGesture = cancelEditingGesture; this.contextClick = contextClick;
            viewport.RegisterCallback<PointerDownEvent>(Down, TrickleDown.TrickleDown);
            viewport.RegisterCallback<PointerMoveEvent>(Move, TrickleDown.TrickleDown);
            viewport.RegisterCallback<PointerUpEvent>(Up, TrickleDown.TrickleDown);
            viewport.RegisterCallback<PointerCancelEvent>(evt => { if (evt.pointerId == pointer) Cancel(); });
            viewport.RegisterCallback<PointerCaptureOutEvent>(evt => { if (evt.target == viewport && evt.pointerId == pointer) Cancel(); });
            viewport.RegisterCallback<DetachFromPanelEvent>(_ => Cancel());
            viewport.RegisterCallback<ContextClickEvent>(evt => evt.StopImmediatePropagation(), TrickleDown.TrickleDown);
        }

        void Down(PointerDownEvent evt)
        {
            if (evt.button != 1) return;
            Cancel(); cancelEditingGesture?.Invoke();
            pointer = evt.pointerId; down = evt.position; initialPan = getPan();
            target = evt.target as VisualElement; dragging = false;
            viewport.Focus(); viewport.CapturePointer(pointer);
            evt.StopImmediatePropagation();
        }

        void Track(Vector2 position)
        {
            Vector2 delta = position - down;
            if (!dragging && delta.sqrMagnitude < 16) return;
            dragging = true; setPan(initialPan + delta);
        }

        void Move(PointerMoveEvent evt)
        {
            if (evt.pointerId != pointer || !viewport.HasPointerCapture(pointer)) return;
            Track(evt.position); evt.StopImmediatePropagation();
        }

        void Up(PointerUpEvent evt)
        {
            if (evt.button != 1 || evt.pointerId != pointer) return;
            Track(evt.position);
            bool click = !dragging;
            var clickedTarget = target;
            Vector2 point = viewport.WorldToLocal(down);
            evt.StopImmediatePropagation();
            Cancel();
            if (click) contextClick?.Invoke(clickedTarget, point);
        }

        internal void Cancel()
        {
            int captured = pointer; pointer = -1; target = null; dragging = false;
            if (captured >= 0 && viewport.HasPointerCapture(captured)) viewport.ReleasePointer(captured);
        }
    }
}
