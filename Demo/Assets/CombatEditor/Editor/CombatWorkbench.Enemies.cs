using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] bool showEnemy;
        [SerializeField] CombatEnemyDefinition enemy;
        [SerializeField] CombatActionSet enemyTestPlayerSet;
        [SerializeField] CombatActionSet playerWorkspaceSet;
        [SerializeField] int playerWorkspaceSelected,enemyWorkspaceSelected;
        [SerializeField] string playerWorkspaceFilter,enemyWorkspaceFilter;
        [SerializeField] bool playerContextCaptured;
        bool enemyOverviewViewing;
        bool enemyTreeSettingsExpanded,enemySimulationExpanded;
        string enemyNodeId;
        Toolbar enemyToolbar;
        CombatBehaviorTreeView behaviorTreeView;
        ToolbarToggle timelineTab,graphTab;
        bool graphShown;
        internal bool EnemyMode=>showEnemy&&!showLocomotion;
        internal CombatEnemyDefinition SelectedEnemy=>enemy;
        internal CombatActionSet EnemyTestPlayerSet=>enemyTestPlayerSet;
        string DiagnosticGroup(string group)=>EnemyMode&&group.StartsWith("combat.",StringComparison.Ordinal)?"enemy.action."+group.Substring(7):group;

        public static void OpenEnemy(CombatEnemyDefinition asset,CombatActionSet playerSet=null)
        {
            var window=GetWindow<CombatWorkbench>();window.titleContent=new GUIContent("战斗工作台");
            if(window.combatPage==null)window.CreateGUI();
            window.enemyTestPlayerSet=playerSet;window.SetEnemyWorkspace(asset);window.Show();
        }
        internal void SetEnemyWorkspace(CombatEnemyDefinition definition)
        {
            bool changed=enemy!=definition;enemy=definition;
            if(changed){enemyWorkspaceSelected=0;enemyWorkspaceFilter="";enemyNodeId=null;}
            if(!EnemyMode){SetEnemyPage();return;}
            BindEnemyWorkspace();UpdateEnemyWorkspaceUI();RefreshAll();
        }
        void CapturePlayerWorkspace()
        {
            playerWorkspaceSet=set;playerWorkspaceSelected=selected;playerWorkspaceFilter=filter;
            playerContextCaptured=true;
        }
        void BindEnemyWorkspace()
        {
            set=enemy?enemy.actionSet:null;selected=enemyWorkspaceSelected;filter=enemyWorkspaceFilter??"";
            enemyNodeId=null;
            ClearEnemyDetailContext();reactionProfileViewing=false;timeline?.ClearSelection();enemyOverviewViewing=true;search?.SetValueWithoutNotify(filter);
        }
        void RestorePlayerWorkspace()
        {
            enemyWorkspaceSelected=selected;enemyWorkspaceFilter=filter;
            if(playerContextCaptured)
            {set=playerWorkspaceSet;selected=playerWorkspaceSelected;filter=playerWorkspaceFilter??"";}
            ClearEnemyDetailContext();reactionProfileViewing=false;search?.SetValueWithoutNotify(filter);timeline?.ClearSelection();
        }
        void BuildEnemyToolbar()
        {
            enemyToolbar=WrappingToolbar();enemyToolbar.name="敌人资产工具栏";enemyToolbar.style.display=DisplayStyle.None;combatPage.Insert(0,enemyToolbar);
            var field=new ObjectField("敌人配置"){name="敌人配置资产",objectType=typeof(CombatEnemyDefinition),allowSceneObjects=false,value=enemy};
            field.style.flexGrow=1;field.style.minWidth=230;field.style.maxWidth=480;field.RegisterValueChangedCallback(e=>SetEnemyWorkspace(e.newValue as CombatEnemyDefinition));enemyToolbar.Add(field);
            enemyToolbar.Add(new ToolbarButton(SaveAndRefresh){text="保存与校验"});
            var menu=new ToolbarMenu(){text="配置与工具",name="敌人工具菜单"};enemyToolbar.Add(menu);
            menu.menu.AppendAction("新建敌人配置",_=>CreateEnemyAsset(false));
            menu.menu.AppendAction("复制为独立敌人",_=>CreateEnemyAsset(true),_=>enemy?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("定位当前敌人",_=>{if(enemy){Selection.activeObject=enemy;EditorGUIUtility.PingObject(enemy);}},_=>enemy?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendSeparator();AddCommonConfigurationTools(menu);
            menu.menu.AppendSeparator();
            menu.menu.AppendAction("使用手册",_=>CombatUserManualWindow.Open());
        }
        void BuildEnemyGraph(VisualElement parent)
        {
            behaviorTreeView=new CombatBehaviorTreeView();behaviorTreeView.style.display=DisplayStyle.None;parent.Add(behaviorTreeView);
            behaviorTreeView.OpenInNewWindowRequested+=OpenBehaviorTreeWindow;
            behaviorTreeView.Selected+=id=>
            {
                ClearEnemyDetailContext();reactionProfileViewing=false;timeline.ClearSelection();enemyNodeId=id;behaviorTreeView.SetSelectionWithoutNotify(id);inspectorScroll=Vector2.zero;UpdateDetails();
            };
            behaviorTreeView.Changed+=()=>{Validate();UpdateDetails();};
        }
        void ShowEditorTab(bool showTimeline)
        {
            timelineTab?.SetValueWithoutNotify(showTimeline);graphTab?.SetValueWithoutNotify(!showTimeline);
            timeline.style.display=showTimeline?DisplayStyle.Flex:DisplayStyle.None;
            relationships.style.display=!showTimeline&&!EnemyMode?DisplayStyle.Flex:DisplayStyle.None;
            behaviorTreeView.style.display=!showTimeline&&EnemyMode?DisplayStyle.Flex:DisplayStyle.None;
            if(showTimeline)timeline.RevealSelection();
            else if(EnemyMode)RefreshEnemyTree();
            else {relationships.Bind(set,selected);if(!graphShown){graphShown=true;relationships.schedule.Execute(relationships.FitAll);}}
        }
        void UpdateEnemyWorkspaceUI()
        {
            if(enemyToolbar==null)return;bool active=EnemyMode;
            enemyToolbar.style.display=active?DisplayStyle.Flex:DisplayStyle.None;
            rootVisualElement.Q("战斗资产工具栏").style.display=active?DisplayStyle.None:DisplayStyle.Flex;
            rootVisualElement.Q<ObjectField>("敌人配置资产").SetValueWithoutNotify(enemy);
            rootVisualElement.Q<ObjectField>("战斗动作集").SetValueWithoutNotify(set);
            rootVisualElement.Q<Label>("动作列表标题").text=active?"敌人动作":"战斗动作";
            graphTab.text=active?"行为树":"动作关系图";graphTab.tooltip=active?"编辑敌人的动作选择、追踪目标和自身 Buff，按 C 添加注释框":"查看动作跳转和连招关系";
            ShowEditorTab(timelineTab.value);RefreshEnemyTree();
        }
        void ClearEnemyDetailContext(){cameraProfileViewing=false;targetSelectionViewing=false;playerOverviewViewing=false;enemyOverviewViewing=false;enemyNodeId=null;behaviorTreeView?.SetSelectionWithoutNotify(null);}
        void ShowEnemyOverview(){if(!EnemyMode)return;ClearEnemyDetailContext();reactionProfileViewing=false;timeline.ClearSelection();enemyOverviewViewing=true;enemyNodeId=null;inspectorScroll=Vector2.zero;UpdateDetails();}
        void RefreshEnemyTree(){behaviorTreeView?.Bind(EnemyMode&&enemy?enemy.behaviorTree:null,set,enemyNodeId);RefreshEnemyBrainView();PublishGraphEdits();}
        void RefreshEnemyBrainView(){if(EnemyMode)behaviorTreeView?.Observe(CombatSimulationHost.Active,enemy,preview?.EnemyBrain);}
        bool ViewingEnemyDetails => EnemyMode && (enemyOverviewViewing || !string.IsNullOrEmpty(enemyNodeId));
        bool UpdateEnemyDetailHeader()
        {
            if(!ViewingEnemyDetails)return false;
            rangeEditor.style.display=DisplayStyle.None;transitionTools.style.display=DisplayStyle.None;
            var node=enemy?.behaviorTree?.nodes?.Find(item=>item!=null&&item.id==enemyNodeId);
            detailTitle.text=node!=null?"行为节点 · "+node.displayName:enemy?"敌人概要 · "+enemy.displayName:"敌人概要";
            detail?.MarkDirtyRepaint();Repaint();return true;
        }
        bool TryDrawEnemyDetails()
        {
            if(!ViewingEnemyDetails)return false;
            inspectorScroll=EditorGUILayout.BeginScrollView(inspectorScroll);
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(180,detail.resolvedStyle.width-22)));
            float old=EditorGUIUtility.labelWidth;EditorGUIUtility.labelWidth=Mathf.Clamp(detail.resolvedStyle.width*.4f,105,135);
            if(!enemy)EditorGUILayout.LabelField("选择敌人配置，或从上方“配置与工具”新建敌人。",EditorStyles.wordWrappedLabel);
            else if(enemyOverviewViewing)DrawEnemyOverview();
            else
            {
                var tree=enemy.behaviorTree;int index=tree?tree.nodes?.FindIndex(item=>item!=null&&item.id==enemyNodeId)??-1:-1;
                if(index<0)EditorGUILayout.LabelField("所选节点已删除，请重新选择节点。");
                else
                {
                    var serialized=new SerializedObject(tree);serialized.Update();
                    CombatEnemyGUI.DrawNode(serialized.FindProperty("nodes").GetArrayElementAtIndex(index),set,tree,behaviorTreeView,
                        field => HighlightLastControl(tree.nodes[index], field));
                    if(serialized.ApplyModifiedProperties()){EditorUtility.SetDirty(tree);RefreshEnemyTree();Validate();UpdateDetails();}
                    if(behaviorTreeView?.ObservedBrain?.NodeStates.TryGetValue(enemyNodeId,out var state)==true)
                    {EditorGUILayout.Space(8);EditorGUILayout.LabelField("当前执行状态",CombatBehaviorTreeView.StateName(state.Status));EditorGUILayout.LabelField(state.Reason,EditorStyles.wordWrappedMiniLabel);}
                }
            }
            EditorGUIUtility.labelWidth=old;EditorGUILayout.EndVertical();EditorGUILayout.EndScrollView();return true;
        }
        void DrawEnemyOverview()
        {
            var serialized=new SerializedObject(enemy);serialized.Update();var previousSet=enemy.actionSet;
            CombatEnemyGUI.DrawDefinition(serialized);
            DrawSimulationBodySettings(serialized, enemy.simulationBody);
            if(serialized.ApplyModifiedProperties())
            {
                EditorUtility.SetDirty(enemy);if(previousSet!=enemy.actionSet){set=enemy.actionSet;selected=0;RefreshAll();}
                else {RefreshEnemyTree();Validate();}
            }
            using(new EditorGUILayout.HorizontalScope())
            {
                if(GUILayout.Button(enemy.behaviorTree?"行为树独立副本":"创建行为树"))CreateEnemyTreeAsset(enemy.behaviorTree);
                if(GUILayout.Button(enemy.actionSet?"动作集独立副本":"创建动作集"))CreateEnemyActionSetAsset(enemy.actionSet);
            }
            if(enemy.behaviorTree)
            {
                EditorGUILayout.Space(5);
                enemyTreeSettingsExpanded=EditorGUILayout.Foldout(enemyTreeSettingsExpanded,"行为树与 Blackboard",true);
                EditorGUILayout.LabelField(enemy.behaviorTree.displayName+" · "+(enemy.behaviorTree.nodes?.Count??0)+" 个节点 · "+(enemy.behaviorTree.blackboard?.Count??0)+" 个 Blackboard 变量",EditorStyles.wordWrappedMiniLabel);
                if(enemyTreeSettingsExpanded)
                {
                    using(new EditorGUI.IndentLevelScope())
                    {
                        EditorGUILayout.LabelField(new GUIContent("共享资产：修改会影响引用这棵树的敌人。","需要为当前敌人单独调整时，请先创建行为树独立副本。行为节点和连线在行为树图中编辑。"),EditorStyles.wordWrappedMiniLabel);
                        var treeObject=new SerializedObject(enemy.behaviorTree);treeObject.Update();CombatEnemyGUI.DrawTree(treeObject,set);
                        if(treeObject.ApplyModifiedProperties()){EditorUtility.SetDirty(enemy.behaviorTree);RefreshEnemyTree();Validate();}
                    }
                }
            }
            EditorGUILayout.Space(8);
            enemySimulationExpanded=EditorGUILayout.Foldout(enemySimulationExpanded,new GUIContent("Play 模拟的玩家","指定测试当前敌人时使用的玩家动作集；生成敌人、待机与 Buff 调试在独立试打窗口操作。"),true);
            EditorGUILayout.LabelField(enemyTestPlayerSet?"试打玩家："+enemyTestPlayerSet.displayName:"试打玩家暂用敌人动作集",EditorStyles.wordWrappedMiniLabel);
            if(enemySimulationExpanded)using(new EditorGUI.IndentLevelScope())
            {
                var playerSet=EditorGUILayout.ObjectField("玩家动作集",enemyTestPlayerSet,typeof(CombatActionSet),false) as CombatActionSet;
                if(playerSet!=enemyTestPlayerSet)enemyTestPlayerSet=playerSet;
            }
        }
        void LocateNodeError(CombatBehaviorTree tree, CombatBehaviorNode node, string field)
        {
            if (!EnemyMode || !enemy || !tree || enemy.behaviorTree != tree) return;
            if (tree.nodes?.Find(item => item != null && item.id == node.id) != node) { ShowNotification(new GUIContent("该节点已移除，请重新校验。")); return; }
            transitionViewing = false;
            transitionToggle?.SetValueWithoutNotify(false);
            ShowEditorTab(false);
            ClearValidationHighlight();
            behaviorTreeView.FocusNode(node.id);
            behaviorTreeView.RevealField(node.id,field);
            if (field != null) HighlightConfiguration(node, field);
        }

        void ValidateEnemy(bool actionsValid)
        {
            if(!EnemyMode)return;
            if(!enemy){diagnostics?.SetGroup("enemy.validation",new[]{CombatDiagnosticEntry.Info("choose-enemy","敌人配置","请选择敌人配置，或从“配置与工具”新建敌人。")});return;}
            // The workbench already reports the action set in enemy.action.validation.
            var entries = CombatEnemyValidation.ValidateSettings(enemy).Select((message, index) =>
                CombatDiagnosticEntry.Error("enemy-" + index, "敌人配置", message, enemy, ShowEnemyOverview)).ToList();
            if (!enemy.actionSet) entries.Add(CombatDiagnosticEntry.Error("no-actions", "敌人配置", "未选择动作集", enemy, ShowEnemyOverview));
            var tree = enemy.behaviorTree;
            var locations = new Dictionary<int, Action>();
            var errors = CombatEnemyValidation.Validate(tree, enemy.actionSet, (index, node, field) =>
            {
                locations[index] = () => LocateNodeError(tree, node, field);
            });
            entries.AddRange(errors.Select((message, index) => CombatDiagnosticEntry.Error("tree-" + index, "敌人配置", message, enemy,
                locations.TryGetValue(index, out var locate) ? locate :
                message == CombatEnemyValidation.EmptyTreeMessage ? () => ShowEditorTab(false) : ShowEnemyOverview)));
            if (entries.Count == 0 && actionsValid)
                entries.Add(CombatDiagnosticEntry.Info("valid-enemy", "敌人配置", "敌人动作集与行为树校验通过。", enemy));
            diagnostics?.SetGroup("enemy.validation", entries);
        }
        void BeginEnemySimulation()
        {
            Validate();if(!enemy||preview==null)return;
            var errors=CombatEnemyValidation.Validate(enemy);
            var playerSet = enemyTestPlayerSet ? enemyTestPlayerSet : enemy.actionSet;
            var playerErrors = playerSet == enemy.actionSet ? new List<CombatDiagnosticEntry>() :
                ActionValidationErrors(playerSet, "player-", "试打玩家配置");
            diagnostics?.SetGroup("enemy.player-validation", playerErrors);
            if(errors.Count>0||playerErrors.Count>0){diagnostics?.ShowSeverity(CombatDiagnosticSeverity.Error);return;}
            transitionViewing=false;transitionToggle?.SetValueWithoutNotify(false);
            try
            {
                preview.BeginEnemy();accumulator=0;lastUpdate=EditorApplication.timeSinceStartup;
                diagnostics?.ClearGroup("enemy.simulation");UpdateStatus();
            }
            catch(Exception error)
            {SetCombatDiagnostic("enemy.simulation",CombatDiagnosticEntry.Error("begin-failed","敌人试打",error.Message,enemy));}
        }
        void DrawEnemyLogs()
        {
            EditorGUILayout.LabelField("敌人决策与动作请求",EditorStyles.boldLabel);logScroll=EditorGUILayout.BeginScrollView(logScroll);
            var playRunner=ObservedPlayRunner();
            var runner=playRunner??preview?.World?.target?.runner;
            var brain=playRunner!=null?playRunner.EnemyBrain:preview?.EnemyBrain;
            if(brain==null)EditorGUILayout.LabelField(playRunner!=null?"当前敌人尚未启动行为树，请检查敌人配置。":"点击顶部“▶ Play 模拟”后查看行为树决策记录。",EditorStyles.wordWrappedMiniLabel);
            else
            {
                EditorGUILayout.LabelField(brain.LastReason,EditorStyles.wordWrappedMiniLabel);
                if (brain.IsAutoFollowing) EditorGUILayout.LabelField("移动中 · 自动追踪玩家", EditorStyles.wordWrappedMiniLabel);
                foreach(var item in brain.RuntimeDiagnostics.Records.Reverse())DrawEnemyDecisionRecord(item);
            }
            if(runner!=null)
            {
                EditorGUILayout.Space(5);EditorGUILayout.LabelField("敌人动作请求",EditorStyles.miniBoldLabel);
                DrawExecutionRecords(runner.Diagnostics);
            }
            EditorGUILayout.EndScrollView();
        }
        string AssetPath(string title,string proposed,UnityEngine.Object owner)
        {
            string folder=owner?Path.GetDirectoryName(AssetDatabase.GetAssetPath(owner))?.Replace('\\','/'):"Assets";
            return EditorUtility.SaveFilePanelInProject(title,proposed,"asset","选择保存位置",string.IsNullOrEmpty(folder)?"Assets":folder);
        }
        void CreateEnemyAsset(bool copy)
        {
            var source=enemy;string proposed=copy&&source?source.displayName+" 副本":"新敌人";
            string path=AssetPath("保存敌人配置",proposed,source);if(string.IsNullOrEmpty(path))return;
            var asset=copy&&source?Instantiate(source):CreateInstance<CombatEnemyDefinition>();asset.displayName=proposed;
            AssetDatabase.CreateAsset(asset,path);Undo.RegisterCreatedObjectUndo(asset,"创建敌人配置");
            string stem=path.Substring(0,path.Length-6);
            var actions=copy&&source&&source.actionSet?Instantiate(source.actionSet):CreateInstance<CombatActionSet>();actions.displayName=proposed+" 动作集";
            var tree = copy && source && source.behaviorTree ? Instantiate(source.behaviorTree) : CombatBehaviorTreeView.CreateTree();
            tree.displayName = proposed + " 行为树";
            AssetDatabase.CreateAsset(actions,AssetDatabase.GenerateUniqueAssetPath(stem+"_动作集.asset"));Undo.RegisterCreatedObjectUndo(actions,"创建敌人动作集");
            AssetDatabase.CreateAsset(tree,AssetDatabase.GenerateUniqueAssetPath(stem+"_行为树.asset"));Undo.RegisterCreatedObjectUndo(tree,"创建敌人行为树");
            asset.actionSet=actions;asset.behaviorTree=tree;EditorUtility.SetDirty(asset);SetEnemyWorkspace(asset);
            if(copy&&source)SetCombatDiagnostic("combat.enemy-copy",CombatDiagnosticEntry.Info("copy-scope","复制范围",CombatReferenceImpact.EnemyCopySummary(actions),asset));
        }
        void CreateEnemyTreeAsset(CombatBehaviorTree source)
        {
            if(!enemy)return;var owner=enemy;string proposed=source?source.displayName+" 副本":enemy.displayName+" 行为树";
            string path=AssetPath("保存行为树",proposed,owner);if(string.IsNullOrEmpty(path)||enemy!=owner)return;
            var asset = source ? Instantiate(source) : CombatBehaviorTreeView.CreateTree();
            asset.displayName = proposed;
            AssetDatabase.CreateAsset(asset,path);Undo.RegisterCreatedObjectUndo(asset,"创建行为树");
            Undo.RecordObject(owner,"设置敌人行为树");owner.behaviorTree=asset;EditorUtility.SetDirty(owner);RefreshEnemyTree();Validate();
        }
        void CreateEnemyActionSetAsset(CombatActionSet source)
        {
            if(!enemy)return;var owner=enemy;string proposed=source?source.displayName+" 副本":enemy.displayName+" 动作集";
            string path=AssetPath("保存敌人动作集",proposed,owner);if(string.IsNullOrEmpty(path)||enemy!=owner)return;
            var asset=source?Instantiate(source):CreateInstance<CombatActionSet>();asset.displayName=proposed;AssetDatabase.CreateAsset(asset,path);Undo.RegisterCreatedObjectUndo(asset,"创建敌人动作集");
            Undo.RecordObject(owner,"设置敌人动作集");owner.actionSet=asset;EditorUtility.SetDirty(owner);set=asset;selected=0;RefreshAll();
        }
    }
}
