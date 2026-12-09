using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    // Store the user's requested size, independently of native split sizes clamped while hidden.
    [Serializable]
    sealed class CombatPaneLayout
    {
        [Serializable]
        sealed class Pane { public string name; public float size; }
        [SerializeField] List<Pane> panes = new List<Pane>();

        public float Size(string name, float fallback)
        {
            var pane = panes?.Find(item => item.name == name);
            return pane != null && CombatValidation.Finite(pane.size) && pane.size > 0 ? pane.size : fallback;
        }

        public void Remember(string name, float size)
        {
            if (!CombatValidation.Finite(size) || size <= 0) return;
            panes ??= new List<Pane>();
            var pane = panes.Find(item => item.name == name);
            if (pane == null) { pane = new Pane { name = name }; panes.Add(pane); }
            pane.size = size;
        }

        public static string PreferenceKey(string scope)
            => "CombatEditor.PaneLayout.v1." + Hash128.Compute(Application.dataPath) + "." + scope;

        public static CombatPaneLayout Load(string scope)
        {
            string json = EditorPrefs.GetString(PreferenceKey(scope), "");
            try { return string.IsNullOrEmpty(json) ? new CombatPaneLayout() : JsonUtility.FromJson<CombatPaneLayout>(json) ?? new CombatPaneLayout(); }
            catch (ArgumentException) { return new CombatPaneLayout(); }
        }

        public void Save(string scope) => EditorPrefs.SetString(PreferenceKey(scope), JsonUtility.ToJson(this));
    }

    sealed class CombatPaneLayoutBinding : IDisposable
    {
        readonly TwoPaneSplitView split;
        readonly Func<CombatPaneLayout> layout;
        readonly Func<bool> active;
        readonly Action save;
        readonly float defaultSize;
        readonly VisualElement handle;
        IVisualElementScheduledItem restoreTask;
        bool pending, dragging, disposed;

        public CombatPaneLayoutBinding(TwoPaneSplitView split, Func<CombatPaneLayout> layout, Func<bool> active, Action save)
        {
            this.split = split; this.layout = layout; this.active = active; this.save = save;
            defaultSize = split.fixedPaneInitialDimension;
            // Native view data records temporary clamped sizes; this binding owns persistence instead.
            split.viewDataKey = null;
            handle = split.hierarchy.Children().FirstOrDefault(child => child.ClassListContains("unity-two-pane-split-view__dragline-anchor"));
            split.RegisterCallback<GeometryChangedEvent>(OnGeometry);
            foreach (var pane in split.contentContainer.Children()) pane.RegisterCallback<GeometryChangedEvent>(OnGeometry);
            split.RegisterCallback<AttachToPanelEvent>(OnAttach);
            handle?.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            split.RegisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            split.RegisterCallback<PointerCaptureOutEvent>(OnCaptureOut, TrickleDown.TrickleDown);
            Restore();
        }

        bool Horizontal => split.orientation == TwoPaneSplitViewOrientation.Horizontal;
        float Dimension(Rect rect) => Horizontal ? rect.width : rect.height;
        float Minimum(VisualElement pane)
        {
            var value = Horizontal ? pane.resolvedStyle.minWidth.value : pane.resolvedStyle.minHeight.value;
            return CombatValidation.Finite(value) ? Mathf.Max(0, value) : 0;
        }

        bool Visible()
        {
            if (disposed || split.panel == null || !active() || Dimension(split.contentRect) <= 1) return false;
            for (VisualElement element = split; element != null; element = element.parent)
                if (element.resolvedStyle.display == DisplayStyle.None || element.style.display.value == DisplayStyle.None) return false;
            return true;
        }

        void OnAttach(AttachToPanelEvent evt) => Restore();
        void OnGeometry(GeometryChangedEvent evt) => Restore();
        public void Restore(bool immediately = false)
        {
            if (disposed || dragging) return;
            // Page changes can reuse visible geometry without emitting a geometry event.
            // Apply their layout now rather than waiting for the editor's scheduled repaint.
            if (immediately) ApplySize();
            if (pending) return;
            pending = true;
            restoreTask = split.schedule.Execute(() =>
            {
                pending = false;
                ApplySize();
            });
        }

        void ApplySize()
        {
            if (!Visible() || dragging || split.fixedPane == null || split.flexedPane == null) return;
            float preferred = layout().Size(split.name, defaultSize);
            float minimum = Minimum(split.fixedPane);
            // The native split reserves the handle's width/height in its content container.
            float maximum = Mathf.Max(minimum, Dimension(split.contentContainer.contentRect) - Minimum(split.flexedPane));
            float effective = Mathf.Clamp(preferred, minimum, maximum);
            if (Mathf.Abs(Dimension(split.fixedPane.layout) - effective) <= .5f) return;
            // A native drag changes its internal dimension without changing this public property.
            // Toggle it when necessary so restoring the same requested size reinitializes the split.
            if (Mathf.Approximately(split.fixedPaneInitialDimension, effective)) split.fixedPaneInitialDimension = effective + 1;
            split.fixedPaneInitialDimension = effective;
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (evt.button != 0 || !Visible()) return;
            dragging = true; restoreTask?.Pause(); pending = false;
        }

        void OnPointerUp(PointerUpEvent evt) { if (evt.button == 0) FinishResize(); }
        void OnCaptureOut(PointerCaptureOutEvent evt) => FinishResize();
        public void FinishResize()
        {
            if (!dragging) return;
            dragging = false;
            if (!Visible() || split.fixedPane == null) return;
            // Inline size is updated by the native manipulator before the next layout pass.
            var style = Horizontal ? split.fixedPane.style.width : split.fixedPane.style.height;
            float size = style.keyword == StyleKeyword.Undefined ? style.value.value : Dimension(split.fixedPane.layout);
            layout().Remember(split.name, size); save();
            Restore();
        }

        public void Dispose()
        {
            FinishResize(); disposed = true; restoreTask?.Pause();
            split.UnregisterCallback<GeometryChangedEvent>(OnGeometry);
            foreach (var pane in split.contentContainer.Children()) pane.UnregisterCallback<GeometryChangedEvent>(OnGeometry);
            split.UnregisterCallback<AttachToPanelEvent>(OnAttach);
            handle?.UnregisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            split.UnregisterCallback<PointerUpEvent>(OnPointerUp, TrickleDown.TrickleDown);
            split.UnregisterCallback<PointerCaptureOutEvent>(OnCaptureOut, TrickleDown.TrickleDown);
        }
    }
}
