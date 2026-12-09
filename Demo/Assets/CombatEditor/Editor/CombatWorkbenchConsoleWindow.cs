using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    // An overflow surface for the owner's existing console, never a separate diagnostic data source.
    internal sealed class CombatWorkbenchConsoleWindow:EditorWindow
    {
        Action<bool> select;
        Action closed;
        ToolbarToggle information,execution;
        internal VisualElement DiagnosticHost{get;private set;}
        internal VisualElement ExecutionHost{get;private set;}

        internal void Initialize(Action<bool> selectPage,Action onClose)
        {
            select=selectPage;closed=onClose;titleContent=new GUIContent("战斗工作台 · Console");
            minSize=new Vector2(480,180);rootVisualElement.Clear();
            var toolbar=new Toolbar();rootVisualElement.Add(toolbar);
            information=new ToolbarToggle(){text="Console",name="外部信息与问题"};
            execution=new ToolbarToggle(){text="执行记录",name="外部执行记录"};
            information.RegisterValueChangedCallback(_=>select?.Invoke(false));
            execution.RegisterValueChangedCallback(_=>select?.Invoke(true));
            toolbar.Add(information);toolbar.Add(execution);
            toolbar.Add(new ToolbarButton(Close){text="收起",name="收起外部信息"});
            CombatWindowControls.Add(this,toolbar);
            DiagnosticHost=new VisualElement(){name="外部诊断内容"};DiagnosticHost.style.flexGrow=1;rootVisualElement.Add(DiagnosticHost);
            ExecutionHost=new VisualElement(){name="外部执行内容"};ExecutionHost.style.flexGrow=1;rootVisualElement.Add(ExecutionHost);
        }

        internal void SetExecutionVisible(bool logs,bool available)
        {
            information.SetValueWithoutNotify(!logs);execution.SetValueWithoutNotify(logs);execution.SetEnabled(available);
            DiagnosticHost.style.display=logs?DisplayStyle.None:DisplayStyle.Flex;
            ExecutionHost.style.display=logs?DisplayStyle.Flex:DisplayStyle.None;
        }
        internal void Disconnect(){select=null;closed=null;}
        void OnInspectorUpdate()=>Repaint();
        void OnDisable(){var notify=closed;Disconnect();notify?.Invoke();}
    }
}
