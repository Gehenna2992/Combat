using System;
using System.Reflection;
#if UNITY_EDITOR_WIN
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
#endif
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    // Unity exposes native floating-window operations on ContainerWindow rather
    // than EditorWindow. Keep that optional API boundary in one place.
    internal static class CombatWindowControls
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly FieldInfo Parent = typeof(EditorWindow).GetField("m_Parent", Instance);
        static readonly PropertyInfo Container = typeof(EditorWindow).Assembly.GetType("UnityEditor.View")?.GetProperty("window", Instance);
        static readonly Type ContainerType = typeof(EditorWindow).Assembly.GetType("UnityEditor.ContainerWindow");
        static readonly MethodInfo IsMain = ContainerType?.GetMethod("IsMainWindow", Instance, null, Type.EmptyTypes, null);
        static readonly MethodInfo Minimize = ContainerType?.GetMethod("Minimize", Instance, null, Type.EmptyTypes, null);
        static readonly MethodInfo ToggleMaximize = ContainerType?.GetMethod("ToggleMaximize", Instance, null, Type.EmptyTypes, null);
        static readonly PropertyInfo Maximized = ContainerType?.GetProperty("maximized", Instance);
#if UNITY_EDITOR_WIN
        static readonly PropertyInfo DisplayedTitle = ContainerType?.GetProperty("displayedTitle", Instance);
        static readonly PropertyInfo WindowTitle = ContainerType?.GetProperty("title", Instance);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);

        static string HandleKey(UnityEngine.Object container)
            => "CombatEditor.FloatingWindowHandle." + container.GetInstanceID();

        static bool MatchesContainer(IntPtr handle, object container)
        {
            if (handle == IntPtr.Zero || !IsWindow(handle) || IsMainContainer(container)) return false;
            GetWindowThreadProcessId(handle, out uint process);
            if (process != (uint)Process.GetCurrentProcess().Id) return false;
            // GUIView.nativeHandle is a C++ GUIView pointer in Unity 6, not an HWND.
            // Only accept the active floating container with its exact Unity title.
            var title = DisplayedTitle?.GetValue(container) as string;
            if (string.IsNullOrEmpty(title)) title = WindowTitle?.GetValue(container) as string;
            if (string.IsNullOrEmpty(title)) return false;
            var text = new StringBuilder(512);
            return GetWindowText(handle, text, text.Capacity) > 0 && text.ToString() == title;
        }

        static IntPtr FloatingHandle(EditorWindow owner)
        {
            var container = GetContainer(owner) as UnityEngine.Object;
            if (!container || IsMainContainer(container)) return IntPtr.Zero;
            try
            {
                if (!long.TryParse(SessionState.GetString(HandleKey(container), ""), out long value)) return IntPtr.Zero;
                var handle = new IntPtr(value);
                return MatchesContainer(handle, container) ? handle : IntPtr.Zero;
            }
            catch (TargetInvocationException) { return IntPtr.Zero; }
            catch (MemberAccessException) { return IntPtr.Zero; }
        }

        static IntPtr ResolveFloatingHandle(EditorWindow owner)
        {
            var handle = FloatingHandle(owner);
            if (handle != IntPtr.Zero) return handle;
            var container = GetContainer(owner) as UnityEngine.Object;
            if (!container || IsMainContainer(container)) return IntPtr.Zero;
            try
            {
                owner.Focus();
                if (EditorWindow.focusedWindow != owner || (GetContainer(owner) as UnityEngine.Object) != container) return IntPtr.Zero;
                // GetActiveWindow is confined to Unity's UI thread. Never follow GA_ROOTOWNER,
                // which leads from an owned floating editor to the Unity main window.
                handle = GetAncestor(GetActiveWindow(), 2); // GA_ROOT
                if (!MatchesContainer(handle, container)) return IntPtr.Zero;
                SessionState.SetString(HandleKey(container), handle.ToInt64().ToString());
                return handle;
            }
            catch (TargetInvocationException) { return IntPtr.Zero; }
            catch (MemberAccessException) { return IntPtr.Zero; }
        }
#endif

        internal static void MinimizeWindow(EditorWindow owner)
        {
#if UNITY_EDITOR_WIN
            // Support floating windows whose Unity title bar omits the minimize box.
            var handle = ResolveFloatingHandle(owner);
            if (handle != IntPtr.Zero)
            {
                ShowWindow(handle, 6); // SW_MINIMIZE
                if (IsIconic(handle)) return;
            }
            if (owner && !IsMainContainer(GetContainer(owner)))
                owner.ShowNotification(new GUIContent("未能最小化此窗口，请重试或使用窗口标题栏。"));
#else
            InvokeFloating(owner, Minimize);
#endif
        }

        internal static void Restore(EditorWindow owner)
        {
#if UNITY_EDITOR_WIN
            var handle = FloatingHandle(owner);
            if (handle != IntPtr.Zero && IsIconic(handle)) ShowWindow(handle, 9); // SW_RESTORE
#endif
        }

        static bool IsMinimized(EditorWindow owner)
        {
#if UNITY_EDITOR_WIN
            var handle = FloatingHandle(owner);
            return handle != IntPtr.Zero && IsIconic(handle);
#else
            return false;
#endif
        }

        [MenuItem("战斗编辑器/恢复最小化窗口", priority = 101)]
        static void RestoreMinimizedWindows()
        {
            var menu = new GenericMenu();
            foreach (var owner in Resources.FindObjectsOfTypeAll<EditorWindow>())
            {
                if (!IsCombatWindow(owner) || !IsMinimized(owner)) continue;
                var window = owner;
                menu.AddItem(new GUIContent(window.titleContent.text), false, () =>
                { Restore(window); window.Show(); window.Focus(); });
            }
            menu.ShowAsContext();
        }

        [MenuItem("战斗编辑器/恢复最小化窗口", true)]
        static bool HasMinimizedWindow()
        {
            foreach (var owner in Resources.FindObjectsOfTypeAll<EditorWindow>())
                if (IsCombatWindow(owner) && IsMinimized(owner)) return true;
            return false;
        }

        static bool IsCombatWindow(EditorWindow owner)
            => owner && owner.GetType().Namespace == typeof(CombatWindowControls).Namespace;

        internal static void Add(EditorWindow owner, VisualElement toolbar)
        {
            var controls = new VisualElement { name = "窗口控制" };
            controls.style.flexDirection = FlexDirection.Row;
            controls.style.flexShrink = 0;
            controls.style.marginLeft = StyleKeyword.Auto;
            controls.style.marginRight = 2;
            var minimize = Button("－", "最小化窗口", () => MinimizeWindow(owner));
            var maximize = Button("□", "最大化窗口", () =>
            {
                if (!owner) return;
                var container = GetContainer(owner);
                if (IsMainContainer(container)) owner.maximized = !owner.maximized;
                else InvokeFloating(owner, ToggleMaximize);
            });
            var close = Button("×", "关闭窗口", () => { if (owner) owner.Close(); });
            controls.Add(minimize); controls.Add(maximize); controls.Add(close); toolbar.Add(controls);

            void Refresh()
            {
                if (!owner) return;
                var container = GetContainer(owner);
                bool attached = container != null && IsMain != null;
                bool main = !attached || IsMainContainer(container);
                bool canMinimize = Minimize != null;
#if UNITY_EDITOR_WIN
                canMinimize = true;
#endif
                minimize.SetEnabled(attached && !main && canMinimize);
                minimize.tooltip = main ? "停靠在 Unity 主窗口时不能单独最小化；拖出标签成为独立窗口后可用" :
                    !canMinimize ? "当前 Unity 版本不提供独立窗口最小化操作" : "最小化此独立窗口";
                maximize.SetEnabled(attached && (main || ToggleMaximize != null));
                bool maximized = main ? owner.maximized : ReadMaximized(container);
                maximize.text = maximized ? "▣" : "□";
                maximize.tooltip = maximized ? "恢复窗口大小" : main ? "最大化此标签页" : "最大化此独立窗口";
                close.tooltip = "关闭此编辑器窗口";
            }
            Refresh();
            // Native title-bar actions and docking can happen without our buttons.
            // UI Toolkit pauses the scheduled item automatically when detached.
            controls.schedule.Execute(Refresh).Every(500);
        }

        static ToolbarButton Button(string text, string name, Action action)
        {
            var button = new ToolbarButton(action) { text = text, name = name, tooltip = name };
            button.style.width = 27; button.style.minWidth = 27;
            button.style.paddingLeft = button.style.paddingRight = 0;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            return button;
        }

        static object GetContainer(EditorWindow owner)
        {
            if (!owner || Parent == null || Container == null) return null;
            try
            {
                var parent = Parent.GetValue(owner) as UnityEngine.Object;
                if (!parent) return null;
                var value = Container.GetValue(parent) as UnityEngine.Object;
                return value ? value : null;
            }
            catch (TargetInvocationException) { return null; }
            catch (MemberAccessException) { return null; }
        }

        static bool IsMainContainer(object container)
        {
            // Failure is deliberately treated as the main window: never minimize Unity.
            if (container == null || IsMain == null) return true;
            try { return (bool)IsMain.Invoke(container, null); }
            catch (TargetInvocationException) { return true; }
            catch (MemberAccessException) { return true; }
        }

        static bool ReadMaximized(object container)
        {
            if (container == null || Maximized == null) return false;
            try { return (bool)Maximized.GetValue(container); }
            catch (TargetInvocationException) { return false; }
            catch (MemberAccessException) { return false; }
        }

        static void InvokeFloating(EditorWindow owner, MethodInfo operation)
        {
            if (!owner || operation == null) return;
            var container = GetContainer(owner);
            if (container == null || IsMainContainer(container)) return;
            try { operation.Invoke(container, null); }
            catch (TargetInvocationException) { owner.ShowNotification(new GUIContent("此 Unity 版本暂不支持该窗口操作，请使用窗口标题栏。")); }
            catch (MemberAccessException) { owner.ShowNotification(new GUIContent("此 Unity 版本暂不支持该窗口操作，请使用窗口标题栏。")); }
        }
    }
}
