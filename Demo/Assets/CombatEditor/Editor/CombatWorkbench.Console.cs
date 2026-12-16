using System.Linq;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        CombatWorkbenchConsoleWindow externalConsole;
        float consoleWindowGrowth;
        [SerializeField] float pendingConsoleWindowShrink;
        bool applyingConsoleLayout,buildingConsole;
        const float CollapsedConsoleHeight=50;

        // EditorWindow.maximized refers to a docked-tab layout, not the OS title-bar maximize button.
        static bool ConsoleRectFillsDesktop(Rect window,Rect desktop)
            // Native title/tab bars and the OS task bar are excluded from the client rectangle.
            =>desktop.width>0&&desktop.height>0&&window.width>=desktop.width-24&&window.height>=desktop.height-140
                &&window.yMin<=desktop.yMin+80;
        bool ConsoleWindowMaximized=>maximized||ConsoleRectFillsDesktop(position,ConsoleDesktop());

        internal static bool TryExpandConsoleRect(Rect current,Rect desktop,bool isDocked,bool isMaximized,float growth,out Rect expanded)
        {
            expanded=current;expanded.height+=growth;
            // Keep room for the native title bar and desktop task bar. All values use editor points.
            return !isDocked&&!isMaximized&&expanded.yMax<=desktop.yMax-40&&expanded.height>=600;
        }

        Rect ConsoleDesktop()=>InternalEditorUtility.GetBoundsOfDesktopAtPoint(position.center);

        void FinishConsoleBuild()
        {
            buildingConsole=false;
            // CreateGUI may run before Unity finishes attaching the native container window.
            var shell=logsSplit;
            rootVisualElement.schedule.Execute(()=>
            {if(this&&shell==logsSplit){CheckConsoleWindowMode();UpdateBottomHeight();}});
        }

        void CheckConsoleWindowMode()
        {
            if(buildingConsole||applyingConsoleLayout)return;
            if(pendingConsoleWindowShrink>0&&!docked&&!ConsoleWindowMaximized)
            {
                float shrink=pendingConsoleWindowShrink;pendingConsoleWindowShrink=0;
                var current=position;current.height=Mathf.Max(600,current.height-shrink);minSize=new Vector2(860,600);position=current;
            }
            if(bottomExpanded&&!externalConsole&&consoleWindowGrowth>0&&(docked||ConsoleWindowMaximized))
            {
                applyingConsoleLayout=true;
                try{RestoreConsoleWindowHeight();OpenExternalConsole();}
                finally{applyingConsoleLayout=false;}
            }
        }

        void UpdateConsolePresentation(bool expanded)
        {
            if(applyingConsoleLayout)return;
            applyingConsoleLayout=true;
            try
            {
                if(!expanded)
                {
                    CloseExternalConsole();RestoreConsoleWindowHeight();
                    SetConsolePaneHeight(false);
                }
                else if(externalConsole)
                {
                    SetConsolePaneHeight(false);
                    externalConsole.SetExecutionVisible(showLogs,!showLocomotion);
                }
                else if(!bottomExpanded)
                {
                    expandedBottomHeight=Mathf.Max(160,expandedBottomHeight);
                    float growth=expandedBottomHeight-CollapsedConsoleHeight;
                    if(rootVisualElement.panel!=null&&TryExpandConsoleRect(position,ConsoleDesktop(),docked,ConsoleWindowMaximized,growth,out var expandedRect))
                    {
                        consoleWindowGrowth=growth;minSize=new Vector2(860,600+growth);position=expandedRect;
                        SetConsolePaneHeight(true);
                    }
                    else OpenExternalConsole();
                }
                collapseConsole.style.display=expanded?DisplayStyle.Flex:DisplayStyle.None;
            }
            finally{applyingConsoleLayout=false;}
        }

        void SetConsolePaneHeight(bool inline)
        {
            bottomPane.style.minHeight=inline?160:CollapsedConsoleHeight;
            bottomPane.style.maxHeight=inline?new StyleLength(StyleKeyword.None):new StyleLength(CollapsedConsoleHeight);
            float height=inline?expandedBottomHeight:CollapsedConsoleHeight;
            if(!Mathf.Approximately(logsSplit.fixedPaneInitialDimension,height))logsSplit.fixedPaneInitialDimension=height;
            // Descendant queries can return the nested preview divider and hide it when the console collapses.
            var handle=logsSplit.hierarchy.Children().FirstOrDefault(child=>child.ClassListContains("unity-two-pane-split-view__dragline-anchor"));
            if(handle!=null)handle.style.display=inline?DisplayStyle.Flex:DisplayStyle.None;
        }

        void RememberConsoleHeight()
        {
            if(applyingConsoleLayout||!bottomExpanded||externalConsole||bottomPane==null)return;
            float height=bottomPane.resolvedStyle.height;
            if(float.IsNaN(height)||height<160)return;
            float growth=height-CollapsedConsoleHeight;
            float delta=growth-consoleWindowGrowth;
            if(Mathf.Abs(delta)<.5f)return;
            expandedBottomHeight=height;
            applyingConsoleLayout=true;
            try
            {
                if(TryExpandConsoleRect(position,ConsoleDesktop(),docked,ConsoleWindowMaximized,delta,out var expandedRect))
                {consoleWindowGrowth=growth;minSize=new Vector2(860,600+growth);position=expandedRect;}
                else{RestoreConsoleWindowHeight();OpenExternalConsole();}
            }
            finally{applyingConsoleLayout=false;}
        }

        void OpenExternalConsole()
        {
            var previousFocus=focusedWindow;
            externalConsole=CreateInstance<CombatWorkbenchConsoleWindow>();
            externalConsole.Initialize(logs=>
            {
                showLogs=logs;if(!logs)diagnostics.SetExpanded(true);UpdateLogVisibility();
            },OnExternalConsoleClosed);
            var desktop=ConsoleDesktop();float width=Mathf.Min(position.width,desktop.width-40);
            float height=Mathf.Clamp(expandedBottomHeight+28,180,desktop.height-80);
            float x=Mathf.Clamp(position.x,desktop.xMin+12,desktop.xMax-width-12);
            float y=position.yMax+6;
            if(y+height>desktop.yMax-40)y=desktop.yMax-height-40;
            externalConsole.position=new Rect(x,Mathf.Max(desktop.yMin+32,y),width,height);
            externalConsole.ShowUtility();
            diagnostics.SetDetailHost(externalConsole.DiagnosticHost);
            externalConsole.ExecutionHost.Add(executionLog);
            externalConsole.SetExecutionVisible(showLogs,!showLocomotion);
            SetConsolePaneHeight(false);
            if(previousFocus)previousFocus.Focus();
        }

        void OnExternalConsoleClosed()
        {
            if(externalConsole)expandedBottomHeight=Mathf.Max(160,externalConsole.position.height-28);
            externalConsole=null;
            diagnostics?.SetDetailHost(null);
            if(executionLog!=null)bottomPane?.Add(executionLog);
            CollapseConsole();
        }

        void CloseExternalConsole()
        {
            if(!externalConsole)return;
            expandedBottomHeight=Mathf.Max(160,externalConsole.position.height-28);
            externalConsole.Disconnect();
            diagnostics?.SetDetailHost(null);
            if(executionLog!=null)bottomPane?.Add(executionLog);
            externalConsole.Close();externalConsole=null;
        }

        void RestoreConsoleWindowHeight()
        {
            // Lower the native minimum first, otherwise Unity clamps the requested collapse height.
            minSize=new Vector2(860,600);
            if(consoleWindowGrowth>0&&!docked&&!ConsoleWindowMaximized)
            {
                var current=position;current.height=Mathf.Max(600,current.height-consoleWindowGrowth);position=current;
            }
            else if(consoleWindowGrowth>0)pendingConsoleWindowShrink+=consoleWindowGrowth;
            consoleWindowGrowth=0;
        }

        void CollapseConsole()
        {showLogs=false;diagnostics?.SetExpanded(false);UpdateLogVisibility();}

        void RevealLocatedConfiguration()
        {
            var console = externalConsole;
            if (!console) return;
            var destination = focusedWindow;
            rootVisualElement.schedule.Execute(() =>
            {
                if (!this || externalConsole != console) return;
                CollapseConsole();
                if (destination && destination != console && destination != this) destination.Focus();
                else Focus();
            });
        }

        void ReleaseConsolePresentation()
        {
            applyingConsoleLayout=true;
            try{CloseExternalConsole();RestoreConsoleWindowHeight();}
            finally{applyingConsoleLayout=false;}
        }
    }
}
