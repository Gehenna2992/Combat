using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] bool showLocomotion;
        [SerializeField] string locomotionWorkspaceState;
        [SerializeField] bool diagnosticsExpanded;
        VisualElement combatPage, locomotionPage, bottomPane;
        CombatDiagnosticsPanel diagnostics;
        IMGUIContainer executionLog;
        ToolbarToggle combatPageTab, locomotionPageTab, enemyPageTab, diagnosticsTab, executionTab;
        ToolbarButton collapseConsole;
        CombatFootstepWindow locomotionWorkspace;
        HashSet<string> visibleSevere = new HashSet<string>(StringComparer.Ordinal);
        bool bottomExpanded;
        [SerializeField] float expandedBottomHeight=200;

        public static void OpenLocomotion(CombatLocomotionProfile profile=null,
            CombatFootstepProfile footstep=null,bool network=false)
            => OpenLocomotionWorkspace(profile, footstep, network);

        internal static void OpenLocomotionRule(CombatLocomotionProfile profile, string ruleId)
            => OpenLocomotionWorkspace(profile, null, false, ruleId);

        static void OpenLocomotionWorkspace(CombatLocomotionProfile profile, CombatFootstepProfile footstep,
            bool network, string ruleId = null)
        {
            var window=GetWindow<CombatWorkbench>();
            window.titleContent=new GUIContent("战斗工作台");
            if(window.combatPage==null)window.CreateGUI();
            window.SetWorkbenchPage(true);
            if (!string.IsNullOrEmpty(ruleId))
                window.locomotionWorkspace.LocateTransitionConfiguration(profile, ruleId);
            else if(profile||footstep||network)
                window.locomotionWorkspace.ConfigureWorkspace(profile,footstep,network);
            window.Show();CombatWindowControls.Restore(window);
        }

        void BuildWorkbenchShell()
        {
            ReleasePaneLayouts();
            ReleaseWorkspaceViews();
            buildingConsole=true;
            bottomExpanded=false;
            rootVisualElement.Clear();rootVisualElement.style.flexDirection=FlexDirection.Column;
            var navigation=WrappingToolbar();navigation.name="工作台导航";
            combatPageTab=new ToolbarToggle(){text="战斗动作",name="战斗动作页面",value=!showLocomotion&&!showEnemy};
            locomotionPageTab=new ToolbarToggle(){text="移动衔接",name="移动衔接页面",value=showLocomotion};
            enemyPageTab=new ToolbarToggle(){text="敌人配置",name="敌人配置页面",value=showEnemy};
            combatPageTab.RegisterValueChangedCallback(_=>SetWorkbenchPage(false));
            locomotionPageTab.RegisterValueChangedCallback(_=>SetWorkbenchPage(true));
            enemyPageTab.RegisterValueChangedCallback(_=>SetEnemyPage());
            navigation.Add(combatPageTab);navigation.Add(locomotionPageTab);navigation.Add(enemyPageTab);
            var simulation=new ToolbarButton(OpenPlaySimulation){text="▶ Play 模拟",name="打开Play模拟",
                tooltip="在独立 Play 窗口操作角色；战斗动作、移动衔接和敌人配置共用此入口"};
            simulation.style.marginLeft=8;navigation.Add(simulation);
            CombatWindowControls.Add(this,navigation);rootVisualElement.Add(navigation);

            logsSplit=Split("底部信息分隔",1,50,TwoPaneSplitViewOrientation.Vertical,showDivider:false);
            // The expanded height belongs to this workspace, not UI Toolkit's persisted split state.
            logsSplit.viewDataKey=null;rootVisualElement.Add(logsSplit);
            logsSplit.RegisterCallback<GeometryChangedEvent>(_=>CheckConsoleWindowMode());
            var pages=new VisualElement(){name="工作台页面"};pages.style.flexGrow=1;pages.style.minHeight=410;logsSplit.Add(pages);
            pages.RegisterCallback<GeometryChangedEvent>(_=>UpdateStatus());
            combatPage=new VisualElement(){name="战斗动作内容"};combatPage.style.flexGrow=1;pages.Add(combatPage);
            locomotionPage=new VisualElement(){name="移动衔接内容"};locomotionPage.style.flexGrow=1;pages.Add(locomotionPage);

            bottomPane=new VisualElement(){name="工作台底部信息"};bottomPane.style.flexGrow=1;logsSplit.Add(bottomPane);
            // The two console toolbars must fit inside the compact 50-point summary strip.
            bottomPane.style.paddingTop=0;
            bottomPane.RegisterCallback<GeometryChangedEvent>(_=>RememberConsoleHeight());
            var tabs=WrappingToolbar();tabs.name="底部信息标签";tabs.style.borderTopWidth=0;bottomPane.Add(tabs);
            diagnosticsTab=new ToolbarToggle(){text="Console",name="信息与问题标签",value=!showLogs};
            executionTab=new ToolbarToggle(){text="执行记录",name="显示执行记录",value=showLogs};
            diagnosticsTab.RegisterValueChangedCallback(_=>{showLogs=false;diagnostics.SetExpanded(true);UpdateLogVisibility();});
            executionTab.RegisterValueChangedCallback(_=>{showLogs=true;UpdateLogVisibility();});
            tabs.Add(diagnosticsTab);tabs.Add(executionTab);
            collapseConsole=new ToolbarButton(CollapseConsole){text="收起",name="收起底部信息",tooltip="收起 Console 并恢复编辑窗口高度"};tabs.Add(collapseConsole);
            diagnostics=new CombatDiagnosticsPanel(){name="工作台诊断面板",AutoExpandOnProblems=false};diagnostics.style.flexGrow=1;bottomPane.Add(diagnostics);
            diagnostics.SetScope(showLocomotion?"locomotion.":showEnemy?"enemy.":"combat.");
            diagnostics.SetExpanded(diagnosticsExpanded);diagnostics.ExpandedChanged+=OnDiagnosticsExpanded;
            visibleSevere.Clear();diagnostics.EntriesChanged+=OnDiagnosticEntriesChanged;
            executionLog=new IMGUIContainer(DrawLogs){name="工作台执行记录"};executionLog.style.flexGrow=1;executionLog.style.minHeight=65;bottomPane.Add(executionLog);
            UpdateLogVisibility();
        }

        ToolbarMenu BuildCombatToolsMenu()
        {
            var menu=new ToolbarMenu(){text="配置与工具",name="战斗工具菜单"};
            AddCommonConfigurationTools(menu);
            menu.menu.AppendAction("维护/迁移旧技能配置到动作时间轴",_=>{MigrateLegacySkillBuffs();RefreshAll();},
                _=>set&&CombatActionTimelineMigration.HasLegacyConfiguration(set.abilityLibrary,set)?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Hidden);
            menu.menu.AppendAction("定位当前动作集",_=>{if(set){Selection.activeObject=set;EditorGUIUtility.PingObject(set);}},
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendSeparator();
            menu.menu.AppendAction("使用手册",_=>CombatUserManualWindow.Open());
            return menu;
        }

        void ConfigureWorkbenchGraphTools()
        {
            var toolbar=relationships.Children().First();toolbar.name="关系图工作台工具";toolbar.style.flexWrap=Wrap.Wrap;
            foreach(var button in toolbar.Query<Button>().ToList())
                if(button.text=="原始比例"||button.text=="聚焦所选"||button.text=="重新布局")button.style.display=DisplayStyle.None;
            var related=relationships.Q<Toggle>("仅看关联动作");related.style.display=DisplayStyle.None;
            var hint=relationships.Q<Label>("关系图操作说明");
            if(hint!=null){relationships.tooltip=hint.text;hint.style.display=DisplayStyle.None;}
            var more=new ToolbarMenu(){text="更多",name="关系图更多工具"};
            more.menu.AppendAction("原始比例",_=>relationships.SetZoom(1,relationships.Q("关系图视口").contentRect.center));
            more.menu.AppendAction("聚焦所选动作",_=>relationships.FocusSelected());
            more.menu.AppendAction("重新布局",_=>relationships.Relayout());
            more.menu.AppendAction("仅看关联动作",_=>related.value=!related.value,
                _=>related.value?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            toolbar.Add(more);relationships.Q("关系图视口").style.minHeight=110;
        }

        void SetWorkbenchPage(bool locomotion)
            =>SetWorkbenchPageCore(locomotion,false);
        void SetEnemyPage()=>SetWorkbenchPageCore(false,true);
        void SetWorkbenchPageCore(bool locomotion,bool enemyPage)
        {
            FinishPaneResizes();
            if(locomotion!=showLocomotion||enemyPage!=showEnemy)EndCameraShotPlacement();
            bool previousEnemy=showEnemy;
            preview?.Pause();preview?.PauseTransition();preview?.CancelInteraction();
            if(enemyPage&&!previousEnemy){CapturePlayerWorkspace();showEnemy=true;showLocomotion=false;BindEnemyWorkspace();}
            else if(!enemyPage&&previousEnemy){showEnemy=false;RestorePlayerWorkspace();}
            showEnemy=enemyPage;showLocomotion=locomotion;
            if(combatPage==null)return;
            CancelTransitionScrub();lastUpdate=EditorApplication.timeSinceStartup;
            if(locomotion){preview?.Pause();preview?.PauseTransition();preview?.CancelInteraction();}
            combatPage.style.display=locomotion?DisplayStyle.None:DisplayStyle.Flex;
            locomotionPage.style.display=locomotion?DisplayStyle.Flex:DisplayStyle.None;
            combatPageTab.SetValueWithoutNotify(!locomotion&&!enemyPage);locomotionPageTab.SetValueWithoutNotify(locomotion);enemyPageTab.SetValueWithoutNotify(enemyPage);
            if(locomotion&&locomotionWorkspace==null)
            {
                locomotionWorkspace=CombatFootstepWindow.CreateEmbedded(locomotionPage,diagnostics,Repaint,PreviewSuspended,PaneLayoutScope("locomotion"));
                if(!string.IsNullOrEmpty(locomotionWorkspaceState))locomotionWorkspace.RestoreWorkspaceState(locomotionWorkspaceState);
            }
            locomotionWorkspace?.SetWorkspaceActive(locomotion);
            diagnostics.SetScope(locomotion?"locomotion.":enemyPage?"enemy.":"combat.");
            executionTab.SetEnabled(!locomotion);
            if(locomotion)showLogs=false;
            if(previousEnemy!=enemyPage){UpdateEnemyWorkspaceUI();RefreshAll();}
            else UpdateEnemyWorkspaceUI();
            UpdateLogVisibility();UpdateStatus();RestorePaneLayouts();Repaint();
        }

        void OnDiagnosticsExpanded(bool expanded)
        {diagnosticsExpanded=expanded;UpdateBottomHeight();}

        void OnDiagnosticEntriesChanged()
        {
            var current=new HashSet<string>(diagnostics.Entries.Where(entry=>entry.Severity!=CombatDiagnosticSeverity.Information)
                .Select(entry=>diagnostics.Scope+"\n"+entry.Id+"\n"+entry.Severity+"\n"+entry.Source+"\n"+entry.Message),StringComparer.Ordinal);
            bool fresh=current.Any(value=>!visibleSevere.Contains(value));visibleSevere=current;
            // Report new problems in the compact summary until the user opens the Console.
            if(fresh&&(showLogs||diagnostics.Expanded)){showLogs=false;diagnostics.SetExpanded(true);UpdateLogVisibility();}
        }

        void UpdateLogVisibility()
        {
            if(diagnostics==null)return;
            diagnosticsTab.SetValueWithoutNotify(!showLogs);executionTab.SetValueWithoutNotify(showLogs);
            diagnostics.style.display=showLogs?DisplayStyle.None:DisplayStyle.Flex;
            executionLog.style.display=showLogs?DisplayStyle.Flex:DisplayStyle.None;
            UpdateBottomHeight();
        }

        void UpdateBottomHeight()
        {
            if(logsSplit==null||bottomPane==null)return;
            if(buildingConsole){SetConsolePaneHeight(false);return;}
            bool expanded=showLogs||diagnostics?.Expanded==true;
            UpdateConsolePresentation(expanded);
            bottomExpanded=expanded;
        }

        void ReleaseWorkspaceViews()
        {
            ReleaseConsolePresentation();
            if(diagnostics!=null){diagnosticsExpanded=diagnostics.Expanded;diagnostics.ExpandedChanged-=OnDiagnosticsExpanded;diagnostics.EntriesChanged-=OnDiagnosticEntriesChanged;}
            if(locomotionWorkspace)
            {
                locomotionWorkspaceState=locomotionWorkspace.CaptureWorkspaceState();
                DestroyImmediate(locomotionWorkspace);locomotionWorkspace=null;
            }
        }

        void SetCombatDiagnostic(string group,CombatDiagnosticEntry entry)
        {diagnostics?.SetGroup(DiagnosticGroup(group),new[]{entry});}

        void ClearCombatOperationDiagnostics()
        {
            diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));diagnostics?.ClearGroup(DiagnosticGroup("combat.simulation"));
            diagnostics?.ClearGroup(DiagnosticGroup("combat.motion.bake"));
            diagnostics?.ClearGroup(DiagnosticGroup("combat.buff-migration"));
        }

        void SaveAndRefresh()
        {
            AssetDatabase.SaveAssets();motionMessage=null;ClearCombatOperationDiagnostics();
            diagnostics?.ClearGroup(DiagnosticGroup("combat.preview.model"));
            RefreshAll();
        }

        void ApplyActionSet(CombatActionSet asset,string actionId)
        {
            if(EnemyMode){SetWorkbenchPage(false);}
            set=asset;selected=Mathf.Max(0,asset?.actions?.FindIndex(action=>action!=null&&action.id==actionId)??0);
            motionMessage=null;ClearCombatOperationDiagnostics();
            rootVisualElement.Q<ObjectField>("战斗动作集")?.SetValueWithoutNotify(set);
            MigrateLegacySkillBuffs();
            RefreshAll();
        }

        void MigrateLegacySkillBuffs()
        {
            if(!set||!CombatActionTimelineMigration.HasLegacyConfiguration(set.abilityLibrary,set))return;
            var migration=CombatActionTimelineMigration.MigrateLibrary(set.abilityLibrary,set);
            if(migration.Errors.Count>0)
                diagnostics?.SetGroup(DiagnosticGroup("combat.buff-migration"),migration.Errors.Select((message,index)=>
                    CombatDiagnosticEntry.Error("migration-"+index,"动作时间轴迁移",message,set)));
            else if(migration.Changed)
                SetCombatDiagnostic("combat.buff-migration",CombatDiagnosticEntry.Info("migrated","动作时间轴迁移",
                    "已迁移 "+migration.AddedItems+" 项启动配置、条件强化与命中规则；支持撤销，原资产已备份。",set));
        }
    }
}
