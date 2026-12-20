using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Serialization;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench : EditorWindow
    {
        [SerializeField] CombatActionSet set;
        [SerializeField] int selected;
        [SerializeField, FormerlySerializedAs("previewModel")] GameObject playerPreviewModel;
        [SerializeField] GameObject enemyPreviewModel;
        [SerializeField] GameObject simulationPlayerPrefab;
        [SerializeField] float targetDistance=1.5f;
        [SerializeField] float targetFacingDegrees=180;
        [SerializeField] float previewLightIntensity=1;
        [SerializeField] float previewGroundSize=CombatPreview.DefaultGroundSize;
        [SerializeField] Vector3 previewActorOffset;
        [SerializeField] CombatPreviewCamera previewCamera=new CombatPreviewCamera();
        TextField search;
        ScrollView assets;
        CombatTimeline timeline;
        CombatRelationshipView relationships;
        Label status, mode, validation;
        Label detailTitle, rangeTitle;
        VisualElement rangeEditor, simulationInput;
        FloatField startField, endField;
        ToolbarButton pauseButton, stepButton, stopButton;
        TwoPaneSplitView logsSplit;
        [SerializeField] bool showLogs;
        bool motionExpanded, identityExpanded, transitionExpanded, feedbackExpanded;
        Slider scrub;
        VisualElement playbackToolbar, transitionTools;
        ScrollView previewHeader, previewControls;
        ToolbarToggle transitionToggle;
        FloatField sourceCutField;
        IMGUIContainer transitionStrip;
        Label transitionMessage;
        ToolbarButton transitionPlay, transitionStep;
        bool transitionViewing;
        int transitionScrubControl;
        string transitionEdgeId;
        float sourceCut;
        string motionMessage;
        CombatPreview preview;
        // Preserve the pause across the window's Domain Reload restoration.
        [SerializeField] bool previewSuspended;
        bool previewLifecycleActive;
        bool PreviewSuspended => previewSuspended || EditorApplication.isPlayingOrWillChangePlaymode;
        const string PlayPreviewHint = "Play 运行或切换期间暂停编辑器预览。时间轴仍可编辑；结束 Play 后自动恢复。";
        IMGUIContainer detail;
        double lastUpdate;
        float accumulator;
        Vector2 inspectorScroll,logScroll;
        string filter="";
        CombatAction Selected => set && selected>=0 && selected<(set.actions?.Count??0) ? set.actions[selected] : null;
        GameObject ActionPreviewModel => EnemyMode ? enemyPreviewModel : playerPreviewModel;
        [MenuItem("战斗编辑器/打开战斗工作台")]
        public static void OpenMenu() => Open(null);
        public static void Open(CombatActionSet asset,string actionId=null)
        {
            var window=GetWindow<CombatWorkbench>();window.titleContent=new GUIContent("战斗工作台");
            window.SetWorkbenchPage(false);if(asset)window.ApplyActionSet(asset,actionId);window.Show();CombatWindowControls.Restore(window);
        }
        void OnEnable()
        {
            previewLifecycleActive=true;previewSuspended|=EditorApplication.isPlayingOrWillChangePlaymode;
            showLogs=false;diagnosticsExpanded=false;AssemblyReloadEvents.beforeAssemblyReload+=BeforePreviewReload;
            EditorApplication.playModeStateChanged+=OnPreviewPlayModeChanged;
            EditorApplication.update+=UpdateSimulation;Undo.undoRedoPerformed+=OnGraphUndoRedo;
            ChineseInspector.ReferenceChanged+=OnReferenceChanged;CombatGraphChanges.Changed+=OnGraphAssetChanged;
            lastUpdate=EditorApplication.timeSinceStartup;
            if(previewSuspended&&!EditorApplication.isPlayingOrWillChangePlaymode)QueuePreviewRestore();
        }
        void OnDisable()
        {
            previewLifecycleActive=false;EditorApplication.delayCall-=RestoreEditPreview;
            EditorApplication.playModeStateChanged-=OnPreviewPlayModeChanged;
            ReleaseActionList();ReleasePaneLayouts();previewLayoutTask?.Pause();AssemblyReloadEvents.beforeAssemblyReload-=BeforePreviewReload;
            CancelTransitionScrub();ReleaseWorkspaceViews();EditorApplication.update-=UpdateSimulation;
            Undo.undoRedoPerformed-=OnGraphUndoRedo;ChineseInspector.ReferenceChanged-=OnReferenceChanged;
            CombatGraphChanges.Changed-=OnGraphAssetChanged;ReleaseEditPreview();
        }
        void ReleaseEditPreview(){CancelTransitionScrub();preview?.Dispose();preview=null;accumulator=0;}
        void BeforePreviewReload(){previewSuspended=true;ReleaseEditPreview();ReleaseConsolePresentation();}
        void OnPreviewPlayModeChanged(PlayModeStateChange state)
        {
            EditorApplication.delayCall-=RestoreEditPreview;
            previewSuspended=true;ReleaseEditPreview();
            // Destroy graphs before Unity tears down the Play world, even with Domain Reload disabled.
            if(state==PlayModeStateChange.EnteredEditMode)QueuePreviewRestore();
            UpdateStatus();Repaint();
        }
        void QueuePreviewRestore(){EditorApplication.delayCall-=RestoreEditPreview;EditorApplication.delayCall+=RestoreEditPreview;}
        void RestoreEditPreview()
        {
            if(!this||!previewLifecycleActive)return;
            // EnteredEditMode can arrive before Unity clears its switching flag. Keep the
            // pending restore until an editor update is safe, rather than losing a one-shot callback.
            if(EditorApplication.isPlayingOrWillChangePlaymode){QueuePreviewRestore();return;}
            previewSuspended=false;lastUpdate=EditorApplication.timeSinceStartup;
            if(assets==null)return;
            RebuildPreview(scrub?.value??0);
            locomotionWorkspace?.RestoreEditPreview();
            UpdateStatus();Repaint();
        }
        void DrawPreviewViewport()
        {
            var rect=GUILayoutUtility.GetRect(100,100,GUILayout.ExpandWidth(true),GUILayout.ExpandHeight(true));
            if(PreviewSuspended)
            {
                var message=new GUIStyle(EditorStyles.centeredGreyMiniLabel){wordWrap=true};
                GUI.Label(new Rect(rect.x+12,rect.y+8,Mathf.Max(0,rect.width-24),Mathf.Max(0,rect.height-16)),PlayPreviewHint,message);
                return;
            }
            preview?.Draw(rect);
        }
        void OnLostFocus(){EndActionListDrag();CancelTransitionScrub();preview?.CancelInteraction();locomotionWorkspace?.CancelWorkspaceNavigation();}
        void CancelTransitionScrub()
        {
            if(transitionScrubControl!=0&&GUIUtility.hotControl==transitionScrubControl)GUIUtility.hotControl=0;
            transitionScrubControl=0;
        }
        public void CreateGUI()
        {
            CancelTransitionScrub();
            minSize=new Vector2(860,600);
            if(showEnemy)set=enemy?enemy.actionSet:null;
            BuildWorkbenchShell();
            var toolbar=WrappingToolbar();toolbar.name="战斗资产工具栏";combatPage.Add(toolbar);
            var selector=new ObjectField("动作集"){name="战斗动作集",objectType=typeof(CombatActionSet),value=set,allowSceneObjects=false};selector.style.flexGrow=1;selector.style.minWidth=230;selector.style.maxWidth=480;
            selector.RegisterValueChangedCallback(evt=>ApplyActionSet((CombatActionSet)evt.newValue,null));toolbar.Add(selector);
            toolbar.Add(new ToolbarButton(SaveAndRefresh){text="保存与校验"});
            toolbar.Add(BuildCombatToolsMenu());
            BuildEnemyToolbar();
            validation=new Label(){name="战斗校验摘要"};validation.style.display=DisplayStyle.None;toolbar.Add(validation);
            // Pad wrapper panes instead of nested split views: native sizing includes a split's padding twice.
            var bodyPane=new VisualElement();bodyPane.style.minHeight=382;bodyPane.style.flexGrow=1;combatPage.Add(bodyPane);
            var body=Split("列表分隔",0,220,TwoPaneSplitViewOrientation.Horizontal);bodyPane.Add(body);
            var left=new VisualElement();left.style.minWidth=150;body.Add(left);
            left.Add(new Label("战斗动作"){name="动作列表标题"});search=new TextField(){name="动作搜索",value=filter};search.tooltip="按中文名称、英文别名、动作分类或连招组搜索；多个词用空格分隔";
            search.RegisterValueChangedCallback(evt=>{filter=evt.newValue;RefreshList();});left.Add(search);
            var add=new VisualElement();add.style.flexDirection=FlexDirection.Row;
            add.Add(new Button(AddAction){text="新建动作"});add.Add(new Button(Duplicate){text="复制动作",tooltip="复制为独立动作，保留有效派生，不占用原连招组的段数"});left.Add(add);
            assets=new ScrollView(){name="动作列表"};assets.style.flexGrow=1;left.Add(assets);
            var detailsPane=new VisualElement();detailsPane.style.minWidth=650;body.Add(detailsPane);
            var detailsSplit=Split("配置分隔",1,310,TwoPaneSplitViewOrientation.Horizontal);detailsPane.Add(detailsSplit);
            var centerPane=new VisualElement();centerPane.style.minWidth=350;detailsSplit.Add(centerPane);
            var center=Split("预览分隔",0,480,TwoPaneSplitViewOrientation.Vertical);
            centerPane.Add(center);
            var previewArea=new VisualElement(){name="预览区域"};previewArea.style.minHeight=170;center.Add(previewArea);
            var editArea=new VisualElement(){name="轨道区域"};editArea.style.minHeight=200;center.Add(editArea);
            previewHeader=new ScrollView(ScrollViewMode.Vertical){name="预览设置滚动区"};previewHeader.style.flexShrink=0;previewHeader.style.height=24;previewArea.Add(previewHeader);
            previewHeader.horizontalScrollerVisibility=ScrollerVisibility.Hidden;previewHeader.contentContainer.style.width=Length.Percent(100);
            previewHeader.contentContainer.style.flexShrink=0;
            var previewToolbar=WrappingToolbar();previewToolbar.name="预览视图工具栏";previewHeader.Add(previewToolbar);
            mode=new Label("姿态查看");mode.style.flexGrow=1;previewToolbar.Add(mode);
            previewToolbar.Add(BuildPreviewViewMenu());
            var settingsToggle=new ToolbarToggle(){text="预览设置",name="显示预览设置"};previewToolbar.Add(settingsToggle);
            var previewSettings=WrappingToolbar();previewSettings.name="预览设置";previewSettings.style.display=DisplayStyle.None;previewHeader.Add(previewSettings);
            settingsToggle.RegisterValueChangedCallback(evt=>{previewSettings.style.display=evt.newValue?DisplayStyle.Flex:DisplayStyle.None;UpdateStatus();});
            previewSettings.Add(BuildPreviewModelField("玩家预览模型",playerPreviewModel,model=>playerPreviewModel=model));
            previewSettings.Add(BuildPreviewModelField("敌人预览模型",enemyPreviewModel,model=>enemyPreviewModel=model));
            var playPrefab=new ObjectField("试打角色 Prefab"){objectType=typeof(GameObject),allowSceneObjects=false,value=simulationPlayerPrefab};playPrefab.style.width=280;
            playPrefab.tooltip="可选：保留玩家自身的 Animator Controller、碰撞与运行脚本；未指定时使用玩家预览模型，没有模型则使用胶囊占位。";
            playPrefab.RegisterValueChangedCallback(evt=>simulationPlayerPrefab=evt.newValue as GameObject);previewSettings.Add(playPrefab);
            var distance=new FloatField("目标距离"){value=targetDistance};distance.style.width=160;
            distance.RegisterValueChangedCallback(evt=>{targetDistance=Mathf.Clamp(evt.newValue,.5f,8);distance.SetValueWithoutNotify(targetDistance);RebuildPreview();});previewSettings.Add(distance);
            BuildTargetFacingControl(previewSettings);
            BuildPreviewPlacementControls(previewSettings);
            previewSettings.Add(CombatPreviewLighting.Build(previewLightIntensity,"预览光源强度",value=>
            {previewLightIntensity=value;if(preview!=null)preview.LightIntensity=value;Repaint();}));
            var viewport=new IMGUIContainer(DrawPreviewViewport)
            {name="角色预览视口",focusable=true,tooltip="右键拖动：转动镜头；右键＋WASD：前后左右移动，Q／E：下降／上升；Shift：加速；滚轮：缩放；Alt＋左键：绕角色旋转；中键：平移；F：聚焦角色。\n选中演出镜头片段或关键帧时，右键调整构图，松开右键写入，Esc 取消。"};
            viewport.style.flexGrow=1;viewport.style.minHeight=100;previewArea.Add(viewport);
            previewControls=new ScrollView(ScrollViewMode.Vertical){name="预览播放控制滚动区"};previewControls.style.flexShrink=0;previewControls.style.height=52;previewArea.Add(previewControls);
            previewControls.horizontalScrollerVisibility=ScrollerVisibility.Hidden;previewControls.contentContainer.style.width=Length.Percent(100);
            previewControls.contentContainer.style.flexShrink=0;
            scrub=new Slider("动作时间（秒）",0,1);scrub.style.flexShrink=0;scrub.RegisterValueChangedCallback(evt=>Seek(evt.newValue));previewControls.Add(scrub);
            transitionTools=new VisualElement(){name="衔接预览控制"};transitionTools.style.flexShrink=0;transitionTools.style.display=DisplayStyle.None;previewControls.Add(transitionTools);
            var transitionToolbar=WrappingToolbar();transitionTools.Add(transitionToolbar);
            transitionToggle=new ToolbarToggle(){text="衔接查看",name="查看所选衔接"};transitionToolbar.Add(transitionToggle);
            transitionToggle.RegisterValueChangedCallback(evt=>
            {
                transitionViewing=evt.newValue;
                if(transitionViewing)RefreshTransitionPreview(0);else Seek(scrub.value);
                UpdateStatus();
            });
            interruptPreviewMenu=new ToolbarMenu(){name="打断预览目标",tooltip="选择要查看的打断动作或普通移动。"};transitionToolbar.Add(interruptPreviewMenu);
            sourceCutField=new FloatField("切换时刻（秒）"){name="衔接源切点",isDelayed=true};sourceCutField.style.width=200;
            sourceCutField.RegisterValueChangedCallback(evt=>
            {
                var edge=timeline?.SelectedTransition;var window=SelectedInterruptForPreview;
                if(edge==null&&window==null)return;
                float start=window?.start??edge.start,end=window?.end??edge.ExecutionEnd;
                sourceCut=CombatValidation.Finite(evt.newValue)?Mathf.Clamp(evt.newValue,start,Mathf.Min(end,Selected.duration)):start;
                sourceCutField.SetValueWithoutNotify(sourceCut);if(transitionViewing)RefreshTransitionPreview(preview?.TransitionCursor??0);
            });transitionToolbar.Add(sourceCutField);
            transitionPlay=new ToolbarButton(()=>{if(preview?.TransitionPlaying==true)preview.PauseTransition();else preview?.PlayTransition();UpdateStatus();}){text="播放衔接",name="播放衔接"};transitionToolbar.Add(transitionPlay);
            transitionStep=new ToolbarButton(()=>{preview?.PauseTransition();preview?.SeekTransition((preview?.TransitionCursor??0)+1f/Mathf.Max(1,set.authoringFps));UpdateStatus();Repaint();}){text="步进一帧",name="衔接步进"};transitionToolbar.Add(transitionStep);
            transitionMessage=new Label(){name="衔接预览说明"};transitionMessage.style.whiteSpace=WhiteSpace.Normal;transitionMessage.style.fontSize=11;transitionMessage.style.flexShrink=0;transitionTools.Add(transitionMessage);
            transitionStrip=new IMGUIContainer(DrawTransitionStrip){name="双动作衔接时间轴",focusable=true};transitionStrip.style.height=68;transitionStrip.style.flexShrink=0;transitionStrip.style.display=DisplayStyle.None;transitionTools.Add(transitionStrip);
            RegisterPreviewLayout(previewArea,center,editArea);
            var tabs=new Toolbar();editArea.Add(tabs);
            timeline=new CombatTimeline();editArea.Add(timeline);
            relationships=new CombatRelationshipView();relationships.style.display=DisplayStyle.None;editArea.Add(relationships);relationships.Selected+=Select;
            relationships.OpenInNewWindowRequested+=OpenRelationshipWindow;
            relationships.SelectionCleared+=()=>timeline.ClearSelection();
            ConfigureWorkbenchGraphTools();
            relationships.TransitionSelected+=(source,id)=>
            {
                if(selected!=source)Select(source);
                timeline.SelectTransition(id);UpdateDetails();
            };
            relationships.Changed+=()=>{RefreshList();RefreshSelection();};
            relationships.ExternalTargetNameResolver=id=>CombatConfigurationValidation.CollectActions(set,new System.Collections.Generic.List<string>()).Find(a=>a!=null&&a.id==id)?.displayName;
            relationships.ExternalTargetDescriptionResolver=id=>"跨资产目标。点击连接编辑派生，点击打开进入来源动作集。";
            relationships.ExternalTargetRequested+=id=>
            {
                var module=set.modules?.Find(m=>m&&m.actionSet&&m.actionSet.actions!=null&&m.actionSet.actions.Exists(a=>a!=null&&a.id==id));
                if(module)Open(module.actionSet,id);
            };
            BuildEnemyGraph(editArea);
            timelineTab=new ToolbarToggle(){text="动作时间轴",name="时间轴标签",value=true};tabs.Add(timelineTab);
            graphTab=new ToolbarToggle(){text="动作关系图",name="关系图标签"};tabs.Add(graphTab);graphShown=false;
            timelineTab.RegisterValueChangedCallback(_=>ShowEditorTab(true));graphTab.RegisterValueChangedCallback(_=>ShowEditorTab(false));
            timeline.SelectionChanged += () =>
            {
                EndCameraShotPlacement();
                ClearEnemyDetailContext();
                reactionProfileViewing = false;
                targetSelectionViewing = false;
                inspectorScroll = Vector2.zero;
                if (hitBranchConditions != null) hitBranchConditions.scrollOffset = Vector2.zero;
                feedbackExpanded = false;
                feedbackEditorOutcome = -1;
                if (timeline.SelectionKind == CombatTimelineItem.CameraShot) SetCameraShotPreview(true);
                UpdateDetails();
                HandlePresentationSelection();
            };
            timeline.Scrubbed+=Seek;timeline.Changed+=()=>{EndCameraShotPlacement();relationships.Bind(set,selected);UpdateDetails();if(Selected!=null){scrub.highValue=Selected.duration;if(transitionViewing)RefreshTransitionPreview(preview?.TransitionCursor??0);else Seek(Mathf.Min(scrub.value,Selected.duration));}Validate();PublishGraphEdits();};
            status=new Label();status.style.whiteSpace=WhiteSpace.Normal;status.style.fontSize=11;editArea.Add(status);
            var right=new VisualElement(){name="配置区域"};right.style.minWidth=260;detailsSplit.Add(right);
            BuildInspectorNavigation(right);
            detailTitle=new Label(){name="当前配置标题"};detailTitle.style.unityFontStyleAndWeight=FontStyle.Bold;
            detailTitle.style.marginTop=6;detailTitle.style.marginBottom=6;detailTitle.style.whiteSpace=WhiteSpace.Normal;right.Add(detailTitle);
            rangeEditor=new VisualElement(){name="所选区间"};rangeEditor.style.marginBottom=8;right.Add(rangeEditor);
            rangeTitle=new Label();rangeTitle.style.fontSize=11;rangeEditor.Add(rangeTitle);
            startField=new FloatField("开始（秒）"){name="轨道开始",isDelayed=true};
            endField=new FloatField("结束（秒）"){name="轨道结束",isDelayed=true};
            foreach(var field in new[]{startField,endField}){field.formatString="0.#####";field.labelElement.style.minWidth=90;rangeEditor.Add(field);}
            startField.RegisterValueChangedCallback(evt=>timeline.EditSelectionRange(timeline.FromDisplayTime(evt.newValue),timeline.FromDisplayTime(endField.value),true));
            endField.RegisterValueChangedCallback(evt=>timeline.EditSelectionRange(timeline.FromDisplayTime(startField.value),timeline.FromDisplayTime(evt.newValue),false));
            timeline.TimeUnitChanged+=UpdateDetails;
            timeline.BatchFeedback+=message=>
            {
                string group=DiagnosticGroup("combat.timeline.batch");
                if(string.IsNullOrEmpty(message))diagnostics?.ClearGroup(group);
                else{diagnostics?.SetGroup(group,new[]{CombatDiagnosticEntry.Error("batch","时间轴成组编辑",message,set)});diagnostics?.ShowSeverity(CombatDiagnosticSeverity.Error);}
            };
            BuildHitInspector(right);
            detail=new IMGUIContainer(DrawDetails){name="所选项配置"};detail.style.flexGrow=1;right.Add(detail);
            RefreshAll();SetWorkbenchPageCore(showLocomotion,showEnemy);if(EnemyMode)ShowEnemyOverview();
            FinishConsoleBuild();BindPaneLayouts();
        }
        static Toolbar WrappingToolbar()
        {
            var toolbar=new Toolbar();toolbar.style.flexWrap=Wrap.Wrap;toolbar.style.height=StyleKeyword.Auto;toolbar.style.minHeight=22;toolbar.style.flexShrink=0;return toolbar;
        }
        internal static TwoPaneSplitView Split(string name,int fixedIndex,float size,TwoPaneSplitViewOrientation orientation,bool showDivider=true)
        {
            var split=new TwoPaneSplitView(fixedIndex,size,orientation){name=name,viewDataKey="战斗工作台-"+name};
            split.style.flexGrow=1;split.style.flexShrink=1;
            // Keep the native resize target wide, but paint only a one-pixel line at the pane boundary.
            var anchor=split.hierarchy.Children().FirstOrDefault(child=>child.ClassListContains("unity-two-pane-split-view__dragline-anchor"));
            var line=anchor?.Q(className:"unity-two-pane-split-view__dragline");
            if(anchor!=null&&line!=null)
            {
                bool horizontal=orientation==TwoPaneSplitViewOrientation.Horizontal;
                anchor.style.backgroundColor=Color.clear;
                anchor.style.marginLeft=0;anchor.style.marginTop=0;
                anchor.style.translate=new Translate(horizontal?-5:0,horizontal?0:-5);
                line.pickingMode=PickingMode.Ignore;line.style.position=Position.Absolute;
                line.style.visibility=showDivider?Visibility.Visible:Visibility.Hidden;
                line.style.marginLeft=0;line.style.marginRight=0;line.style.marginTop=0;line.style.marginBottom=0;
                line.style.right=StyleKeyword.Auto;line.style.bottom=StyleKeyword.Auto;
                if(horizontal)
                {
                    anchor.style.width=10;anchor.style.top=0;anchor.style.height=Length.Percent(100);
                    line.style.left=5;line.style.top=0;line.style.width=1;line.style.height=Length.Percent(100);
                }
                else
                {
                    anchor.style.height=10;anchor.style.left=0;anchor.style.width=Length.Percent(100);
                    line.style.left=0;line.style.top=5;line.style.width=Length.Percent(100);line.style.height=1;
                }
                bool hovered=false,active=false;
                // Keep the preview/timeline boundary distinguishable from the editor background.
                var idleColor=name=="预览分隔"?new Color(.36f,.36f,.36f):new Color(.2f,.2f,.2f);
                void UpdateLine()=>line.style.backgroundColor=active?new Color(.5f,.5f,.5f):hovered?new Color(.42f,.42f,.42f):idleColor;
                anchor.RegisterCallback<PointerEnterEvent>(_=>{hovered=true;UpdateLine();});
                anchor.RegisterCallback<PointerLeaveEvent>(_=>{hovered=false;UpdateLine();});
                anchor.RegisterCallback<PointerDownEvent>(evt=>{if(evt.button==0){active=true;UpdateLine();}},TrickleDown.TrickleDown);
                anchor.RegisterCallback<PointerUpEvent>(_=>{active=false;UpdateLine();},TrickleDown.TrickleDown);
                anchor.RegisterCallback<PointerCaptureOutEvent>(_=>{active=false;UpdateLine();});
                UpdateLine();
            }
            split.RegisterCallback<GeometryChangedEvent>(_=>
            {
                if(split.contentContainer.childCount!=2)return;
                if(orientation==TwoPaneSplitViewOrientation.Horizontal)
                {split.contentContainer[0].style.paddingRight=6;split.contentContainer[1].style.paddingLeft=6;}
                else
                {split.contentContainer[0].style.paddingBottom=6;split.contentContainer[1].style.paddingTop=6;}
            });
            return split;
        }
        void DrawDetails()
        {
            using var moduleContext=ChineseInspector.BeginModuleContext(ObservedPlayRunner() ?? (EnemyMode?preview?.World?.target?.runner:preview?.World?.player?.runner));
            if(TryDrawEnemyDetails())return;
            if(playerOverviewViewing){DrawPlayerOverview();return;}
            if(cameraProfileViewing){DrawCameraSettings();return;}
            if(targetSelectionViewing){DrawTargetSelectionSettings();return;}
            if(reactionProfileViewing){DrawReactionProfileDetails();return;}
            if(Selected==null){EditorGUILayout.HelpBox(set?"请在左侧新建或选择动作。":"请选择动作集；也可在 Project 中右键“Create → 战斗编辑器 → 战斗配置 → 动作集”创建。",MessageType.Info);return;}
            using var hierarchy=ChineseInspector.BeginHierarchy();
            inspectorScroll=EditorGUILayout.BeginScrollView(inspectorScroll);
            // Keep nested controls inside the inspector instead of widening its scroll content.
            EditorGUILayout.BeginVertical(GUILayout.Width(Mathf.Max(180,detail.resolvedStyle.width-22)));
            float previousLabelWidth=EditorGUIUtility.labelWidth;EditorGUIUtility.labelWidth=Mathf.Clamp(detail.resolvedStyle.width*.4f,105,135);
            var serialized=new SerializedObject(set);serialized.Update();var property=serialized.FindProperty("actions").GetArrayElementAtIndex(selected);
            bool bakeMotion=false;
            switch(timeline.SelectionKind)
            {
                case CombatTimelineItem.Sustain:
                    DrawSustainDetails(property.FindPropertyRelative("sustain"));
                    break;
                case CombatTimelineItem.Tracking:
                    int trackingIndex = Selected.trackingWindows?.FindIndex(window => window?.enabled == true && window.id == timeline.SelectionId) ?? -1;
                    if (trackingIndex >= 0)
                        DrawTrackingDetails(property.FindPropertyRelative("trackingWindows").GetArrayElementAtIndex(trackingIndex));
                    break;
                case CombatTimelineItem.ComboRecordPoint:
                case CombatTimelineItem.ComboResumeWindow:
                    DrawComboDetails(property,serialized,true);
                    break;
                case CombatTimelineItem.Animation:
                    DrawFields(property,"clip","playbackSpeed","mask");
                    EditorGUILayout.LabelField("动画区间时长",Selected.duration.ToString("F3")+" 秒");
                    if(Selected.sustain?.enabled!=true&&Selected.playbackSpeed>0)
                        EditorGUILayout.LabelField("实际播放时长",(Selected.duration/Selected.playbackSpeed).ToString("F3")+" 秒");
                    EditorGUILayout.HelpBox("窗口从取样起点计时，跟随动作播放速度。输入缓存和姿态混合按游戏秒计。缩短取样区间会收拢窗口与派生。",MessageType.None);
                    if(Selected.clip&&Selected.clip.length>0&&GUILayout.Button("使用完整动画区间"))
                    {serialized.ApplyModifiedProperties();timeline.EditSelectionRange(0,Selected.clip.length,false);serialized.Update();}
                    motionExpanded=EditorGUILayout.Foldout(motionExpanded,"位移制作",true);
                    if(motionExpanded)
                        using(new CombatInspectorIndentScope())bakeMotion=DrawMotion(property);
                    break;
                case CombatTimelineItem.SyncMarker:
                    int markerIndex=Selected.syncMarkers?.FindIndex(item=>item!=null&&item.id==timeline.SelectionId)??-1;
                    if(markerIndex>=0)
                    {
                        var marker=property.FindPropertyRelative("syncMarkers").GetArrayElementAtIndex(markerIndex);
                        DrawFields(marker,"displayName");
                        HighlightLastControl(timeline.SelectedSyncMarker, nameof(CombatSyncMarker.displayName));
                        DrawFields(marker,"aliases");
                        EditorGUILayout.HelpBox("在源动作和目标动作中使用相同名称或别名的标记，例如“左脚落地”。派生选择标记同步后，切入会保持相对该标记的时间偏移。",MessageType.None);
                    }
                    break;
                case CombatTimelineItem.Window:
                    int windowIndex=Selected.windows?.FindIndex(item=>item!=null&&item.id==timeline.SelectionId)??-1;
                    if(windowIndex>=0)
                    {
                        var window=property.FindPropertyRelative("windows").GetArrayElementAtIndex(windowIndex);
                        if(timeline.SelectedBuffBranch is CombatHitBuffBranch branch) DrawSelectedHitBuffBranch(window, branch);
                        else
                        {
                            DrawFields(window,"displayName","kind");
                            if(window.FindPropertyRelative("kind").intValue==(int)CombatWindowKind.Hit)
                                DrawHitPage(window);
                            else DrawSelectedDefenseWindow(window);
                        }
                    }
                    break;
                case CombatTimelineItem.Transition:
                    DrawSelectedTransition(property,serialized);
                    break;
                case CombatTimelineItem.InterruptWindow:
                    DrawSelectedInterrupt(property);
                    break;
                case CombatTimelineItem.Buff:
                    DrawSelectedBuff(property);
                    break;
                case CombatTimelineItem.Audio:
                    DrawSelectedAudio(property);
                    break;
                case CombatTimelineItem.Effect:
                    DrawSelectedEffect(property);
                    break;
                case CombatTimelineItem.CameraShot:
                    DrawSelectedCameraShot(property);
                    break;
                case CombatTimelineItem.Activation:
                    DrawActionActivation(property);
                    break;
                default:
                    bakeMotion=DrawActionOverview(property,serialized);
                    break;
            }
            if (serialized.ApplyModifiedProperties()) RefreshAfterDetailsEdit();
            if(bakeMotion)
            {
                if(CombatRootMotionBaker.TryBake(ActionPreviewModel,Selected,Mathf.Clamp(set.authoringFps,1,240),out var data,out var reason))
                {Undo.RecordObject(set,"烘焙动作根运动");Selected.rootMotion=data;EditorUtility.SetDirty(set);motionMessage="根运动已烘焙，可在预览中检查轨迹。";SetCombatDiagnostic("combat.motion.bake",CombatDiagnosticEntry.Info("baked","根运动烘焙",motionMessage,set));RefreshSelection();Seek(scrub.value);}
                else {motionMessage=reason;SetCombatDiagnostic("combat.motion.bake",CombatDiagnosticEntry.Error("bake-failed","根运动烘焙",reason,set));}
            }
            EditorGUIUtility.labelWidth=previousLabelWidth;
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndScrollView();
        }

        void RefreshAfterDetailsEdit()
        {
            RefreshSelection();
            RefreshList();
            if (transitionViewing) RefreshTransitionPreview(preview?.TransitionCursor ?? 0);
            else Seek(Mathf.Min(scrub.value, Selected.duration));
        }

        bool DrawMotion(SerializedProperty action)
        {
            DrawFields(action,"motionSource");
            var source=(CombatMotionSource)action.FindPropertyRelative("motionSource").enumValueIndex;
            if(source!=CombatMotionSource.BakedRootMotion)HighlightLastControl(Selected,nameof(CombatAction.rootMotion));
            bool bake=false;
            if(source==CombatMotionSource.AuthoredCurve)
            {
                DrawFields(action,"displacement","turnDegrees","movementCurve");
                EditorGUILayout.HelpBox("按策划曲线应用局部总位移和总转向。局部总位移为零时，动作在原地播放。",MessageType.None);
            }
            else if(source==CombatMotionSource.BakedRootMotion)
            {
                var data=Selected.rootMotion;
                if(data!=null&&CombatMotion.Matches(Selected,data))
                {
                    var last=CombatMotion.Sample(Selected,Selected.duration);
                    EditorGUILayout.LabelField("根运动采样",$"{data.samples?.Count??0} 点 · {data.sampleRate} 帧／秒");
                    EditorGUILayout.LabelField("总位移／转向",$"{last.position.magnitude:F2} 米／{last.yaw:F1}°");
                    if(Selected.clip&&!Selected.clip.humanMotion&&!CombatMotion.TryValidatePoseCompensation(Selected,out var reason))
                        EditorGUILayout.HelpBox(reason,MessageType.Warning);
                }
                bake=GUILayout.Button("从预览模型烘焙根运动");
                HighlightLastControl(Selected,nameof(CombatAction.rootMotion));
                EditorGUILayout.HelpBox("提取动画根位移与水平转向，并检查骨架中的重复位移。烘焙不会修改模型、动画或当前场景。",MessageType.None);
            }
            else EditorGUILayout.HelpBox("基础位移保持位置与朝向。",MessageType.None);
            int trackingCount = Selected.trackingWindows?.Count(window => window?.enabled == true) ?? 0;
            if(trackingCount>0)
            {
                EditorGUILayout.LabelField("目标修正",$"已配置 {trackingCount} 段攻击追踪",EditorStyles.wordWrappedMiniLabel);
                if(GUILayout.Button("编辑攻击追踪")){action.serializedObject.ApplyModifiedProperties();timeline.SelectTracking();action.serializedObject.Update();}
            }
            else EditorGUILayout.LabelField("需要转向或靠近敌人时，在时间轴右键添加“攻击追踪”。",EditorStyles.wordWrappedMiniLabel);
            return bake;
        }
        void DrawFields(SerializedProperty parent,params string[] fields)
        {foreach(string field in fields)ChineseInspector.Draw(parent.FindPropertyRelative(field),set);}
        void DrawFields(SerializedObject parent,params string[] fields)
        {foreach(string field in fields)ChineseInspector.Draw(parent.FindProperty(field),set);}
        void UpdateDetails()
        {
            if(detailTitle==null)return;
            controlHighlight.Clear();
            var cameraKey=timeline.SelectedCameraKeyframe;
            if(preview!=null)preview.PreviewedCameraShot=cameraKey!=null?timeline.SelectedCameraShot:null;
            UpdateInspectorNavigation();
            UpdateEffectEditor();
            UpdateHitEditor();
            UpdateHitInspectorTabs();
            if(UpdateEnemyDetailHeader())return;
            if(playerOverviewViewing)
            {
                detailTitle.text="玩家概要";
                rangeEditor.style.display=DisplayStyle.None;transitionTools.style.display=DisplayStyle.None;detail?.MarkDirtyRepaint();Repaint();return;
            }
            if(cameraProfileViewing)
            {
                detailTitle.text=set?"摄像机镜头 · "+(set.cameraProfile?set.cameraProfile.displayName:"默认镜头"):"摄像机镜头";
                rangeEditor.style.display=DisplayStyle.None;transitionTools.style.display=DisplayStyle.None;detail?.MarkDirtyRepaint();Repaint();return;
            }
            if(targetSelectionViewing)
            {
                detailTitle.text=set?"选敌设置 · "+set.displayName:"选敌设置";
                rangeEditor.style.display=DisplayStyle.None;detail?.MarkDirtyRepaint();Repaint();return;
            }
            if(reactionProfileViewing)
            {
                detailTitle.text=set?"角色受击响应 · "+set.displayName:"角色受击响应";
                rangeEditor.style.display=DisplayStyle.None;detail?.MarkDirtyRepaint();Repaint();return;
            }
            var kind=timeline.SelectionKind;
            detailTitle.text=Selected==null?"未选择动作":kind==CombatTimelineItem.Animation?"动画片段":
                kind==CombatTimelineItem.Activation?timeline.ActivationTitle+" · "+Selected.displayName:
                kind==CombatTimelineItem.Window?CombatText.WindowName(timeline.SelectedWindow.kind)+"窗口 · "+timeline.SelectedWindow.displayName:
                kind==CombatTimelineItem.Transition?(timeline.SelectedTransitionIsInherited?"组内共享跳转 · ":"动作跳转 · ")+timeline.SelectedTransition?.displayName:
                kind==CombatTimelineItem.InterruptWindow?"打断窗口 · "+timeline.SelectedInterruptWindow?.displayName:
                kind==CombatTimelineItem.Buff?"Buff · "+timeline.SelectedBuff?.displayName:
                kind==CombatTimelineItem.Audio?"音效 · "+timeline.SelectedAudio?.name:
                kind==CombatTimelineItem.Effect?"特效 · "+timeline.SelectedEffect?.name:
                kind==CombatTimelineItem.CameraShot?(cameraKey==null?"演出镜头 · ":"镜头关键帧 · ")+CombatTimeline.CameraShotName(timeline.SelectedCameraShot):
                kind==CombatTimelineItem.SyncMarker?"同步标记 · "+timeline.SelectedSyncMarker.displayName:
                kind==CombatTimelineItem.Sustain?"持续维持段 · "+Selected.displayName:
                kind==CombatTimelineItem.Tracking?"攻击追踪 · "+Selected.displayName:
                kind==CombatTimelineItem.ComboRecordPoint?"连招记录点 · "+Selected.displayName:
                kind==CombatTimelineItem.ComboResumeWindow?"连招恢复窗口 · "+Selected.displayName:"动作概要 · "+Selected.displayName;
            if(timeline.SelectedBuffBranch!=null)detailTitle.text="Buff 分支 · "+timeline.SelectedBuffBranch.displayName;
            rangeEditor.style.display=Selected!=null&&kind!=CombatTimelineItem.Action&&kind!=CombatTimelineItem.Activation?DisplayStyle.Flex:DisplayStyle.None;
            rangeTitle.text=kind==CombatTimelineItem.Animation?"源动画取样区间":
                kind==CombatTimelineItem.SyncMarker?"动作同步标记时间点":
                kind==CombatTimelineItem.ComboRecordPoint?"连招进度记录时间点":
                kind==CombatTimelineItem.Sustain?"持续维持区间":
                kind==CombatTimelineItem.Tracking?"攻击追踪生效区间":
                kind==CombatTimelineItem.ComboResumeWindow?"连招恢复生效区间":timeline.SelectedTransitionIsInherited?"共享窗口映射到本动作的时间（只读）":"本动作内生效区间";
            if(kind==CombatTimelineItem.Buff)rangeTitle.text=timeline.SelectedBuffIsStart?"Buff 动作启动事件":timeline.SelectedBuffIsPoint?"Buff 触发时间点":"Buff 区间触发";
            if(kind==CombatTimelineItem.Audio)rangeTitle.text="音效触发时间点";
            if(kind==CombatTimelineItem.Effect)rangeTitle.text="特效显示与跟随区间";
            if(kind==CombatTimelineItem.CameraShot)rangeTitle.text=cameraKey==null?"镜头生效区间":"";
            rangeTitle.style.display=cameraKey==null?DisplayStyle.Flex:DisplayStyle.None;
            if(timeline.SelectedBuffBranch!=null) rangeTitle.text="继承原时间轴条目的时间";
            bool rangeEditable=timeline.SelectedBuffBranch==null&&!timeline.SelectedTransitionIsInherited&&!timeline.SelectedBuffIsStart&&timeline.SelectionCount<=1;
            startField.SetEnabled(rangeEditable);endField.SetEnabled(rangeEditable);
            if(timeline.SelectionCount>1)rangeTitle.text="已选 "+timeline.SelectionCount+" 项；在时间轴拖动整组，单选后可编辑起止时间";
            bool point=kind==CombatTimelineItem.SyncMarker||kind==CombatTimelineItem.ComboRecordPoint||kind==CombatTimelineItem.Audio||
                timeline.SelectedBuffIsPoint||timeline.SelectedTransitionIsPoint||cameraKey!=null;
            if(timeline.SelectedTransitionIsPoint&&timeline.SelectionCount<=1)
                rangeTitle.text=timeline.SelectedTransitionIsInherited?"共享跳转时间点（只读）":"自动跳转时间点";
            endField.style.display=point?DisplayStyle.None:DisplayStyle.Flex;
            startField.label=kind==CombatTimelineItem.SyncMarker?"标记时间（秒）":
                kind==CombatTimelineItem.ComboRecordPoint?"记录时间（秒）":
                kind==CombatTimelineItem.Sustain?"维持开始（秒）":
                kind==CombatTimelineItem.Tracking?"追踪开始（秒）":
                kind==CombatTimelineItem.ComboResumeWindow?"恢复开始（秒）":"开始（秒）";
            if(kind==CombatTimelineItem.Buff)startField.label=timeline.SelectedBuffIsStart?"启动事件标记（秒）":point?"触发时间（秒）":"触发开始（秒）";
            if(kind==CombatTimelineItem.Audio)startField.label="触发时间（秒）";
            if(timeline.SelectedTransitionIsPoint)startField.label="跳转时间（秒）";
            if(cameraKey!=null)startField.label="关键帧时间（秒）";
            endField.label=kind==CombatTimelineItem.Sustain?"维持结束（秒）":
                kind==CombatTimelineItem.Tracking?"追踪结束（秒）":
                kind==CombatTimelineItem.ComboResumeWindow?"恢复结束（秒）":"结束（秒）";
            if(kind==CombatTimelineItem.Buff)endField.label="触发结束（秒）";
            if(timeline.DisplayInFrames){startField.label=startField.label.Replace("（秒）","（帧）");endField.label=endField.label.Replace("（秒）","（帧）");}
            Vector2 range=timeline.SelectedRange;startField.SetValueWithoutNotify(timeline.ToDisplayTime(range.x));endField.SetValueWithoutNotify(timeline.ToDisplayTime(range.y));
            UpdateTransitionSelection();detail?.MarkDirtyRepaint();Repaint();
        }
        void DrawLogs()
        {
            if(EnemyMode){DrawEnemyLogs();return;}
            EditorGUILayout.LabelField("执行记录／判定证据",EditorStyles.boldLabel);
            showTrace=EditorGUILayout.ToggleLeft("显示输入、执行与未触发原因",showTrace);
            logScroll=EditorGUILayout.BeginScrollView(logScroll);
            var runner=ObservedPlayRunner()??preview?.World?.player?.runner;
            if(runner!=null)
            {
                if(showTrace)DrawExecutionRecords(runner.Diagnostics);
                else foreach(string message in runner.Logs.Reverse())EditorGUILayout.LabelField(message,EditorStyles.wordWrappedMiniLabel);
            }
            else EditorGUILayout.LabelField("点击顶部“▶ Play 模拟”，操作角色后查看执行记录。",EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.EndScrollView();
        }
        bool showTrace=true;
        static string TraceName(CombatTraceKind kind)
        {
            switch(kind)
            {
                case CombatTraceKind.Input:return "输入";
                case CombatTraceKind.Candidate:return "候选派生";
                case CombatTraceKind.ConditionFailed:return "条件未满足";
                case CombatTraceKind.Requested:return "动作请求";
                case CombatTraceKind.Rejected:return "拒绝";
                case CombatTraceKind.Committed:return "执行动作";
                case CombatTraceKind.Completed:return "完成";
                case CombatTraceKind.Cancelled:return "取消";
                case CombatTraceKind.ModuleChanged:return "模组切换";
                case CombatTraceKind.Diagnostic:return "执行信息";
                case CombatTraceKind.RuleSkipped:return "规则未执行";
                default:return "判定说明";
            }
        }
        void RefreshAll(){CancelTransitionScrub();if(assets==null)return;if(EnemyMode)set=enemy?enemy.actionSet:null;RefreshList();RefreshSelection();RebuildPreview();}
        void RefreshList()
        {
            RefreshCategorizedActionList();
        }
        void Select(int index){ClearEnemyDetailContext();reactionProfileViewing=false;targetSelectionViewing=false;selected=index;motionMessage=null;ClearCombatOperationDiagnostics();timeline?.ClearSelection();RefreshList();RefreshSelection();if(Selected!=null)Seek(0);}
        void RefreshSelection(){if(EnemyMode)set=enemy?enemy.actionSet:null;timeline?.Bind(set,Selected);relationships?.Bind(set,selected);RefreshEnemyTree();if(Selected!=null&&scrub!=null)scrub.highValue=Selected.duration;Validate();UpdateDetails();PublishGraphEdits();}
        ObjectField BuildPreviewModelField(string label,GameObject value,Action<GameObject> assignModel)
        {
            var field=new ObjectField(label)
            {
                name=label, objectType=typeof(GameObject), allowSceneObjects=false, value=value,
                tooltip="选择导入的模型资源。此选择在「战斗动作」和「敌人配置」中共用。"
            };
            field.style.width=250;
            string group="combat.preview.model."+label;
            field.RegisterValueChangedCallback(evt=>
            {
                if(evt.newValue&&!(AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(evt.newValue)) is ModelImporter))
                {
                    SetCombatDiagnostic(group,CombatDiagnosticEntry.Error("invalid-model",label,"请选择导入的模型资源，例如 FBX。",evt.newValue));
                    field.SetValueWithoutNotify(evt.previousValue);
                    return;
                }
                diagnostics?.ClearGroup(DiagnosticGroup(group));
                assignModel(evt.newValue as GameObject);
                RebuildPreview(scrub?.value??0);
            });
            return field;
        }

        void BuildPreviewPlacementControls(VisualElement parent)
        {
            previewGroundSize=CombatPreview.NormalizeGroundSize(previewGroundSize);
            var groundSize=new FloatField("地面边长（米）")
            {
                name="预览地面边长", value=previewGroundSize, isDelayed=true,
                tooltip="预览地面的 X、Z 边长，单位为米。"
            };
            groundSize.style.width=200;
            groundSize.RegisterValueChangedCallback(evt=>
            {
                previewGroundSize=CombatPreview.NormalizeGroundSize(evt.newValue);
                groundSize.SetValueWithoutNotify(previewGroundSize);
                preview?.SetGroundSize(previewGroundSize);Repaint();
            });
            parent.Add(groundSize);

            var offset=new Vector3Field("预览角色偏移（米）")
            {
                name="预览角色偏移", value=previewActorOffset,
                tooltip="沿预览场景的 X、Y、Z 轴一起移动预览中的角色，保持角色间距。"
            };
            offset.style.width=320;
            offset.Query<FloatField>().ForEach(field=>field.isDelayed=true);
            offset.RegisterValueChangedCallback(evt=>
            {
                var value=evt.newValue;
                if(!CombatValidation.Finite(value.x)||!CombatValidation.Finite(value.y)||!CombatValidation.Finite(value.z))
                {offset.SetValueWithoutNotify(previewActorOffset);return;}
                previewActorOffset=value;
                preview?.SetActorOffset(previewActorOffset);Repaint();
            });
            parent.Add(offset);
        }
        void RebuildPreview(float poseTime=0)
        {
            CancelTransitionScrub();
            if(PreviewSuspended){ReleaseEditPreview();UpdateStatus();Repaint();return;}
            if(!set||Selected==null&&!EnemyMode){preview?.Dispose();preview=null;return;}
            if(preview==null){previewCamera??=new CombatPreviewCamera();preview=new CombatPreview(previewCamera){BeginCameraShotDrag=BeginCameraShotDrag};preview.ViewChanged+=Repaint;
                preview.PresentationWarning+=reason=>SetCombatDiagnostic("combat.presentation",CombatDiagnosticEntry.Warning("preview-warning","表现预览",reason,set));}
            preview.ShowTrajectory=showPreviewTrajectory;
            preview.ShowCameraShot=showPreviewCameraShot;
            preview.PreviewedCameraShot=timeline?.SelectedCameraKeyframe!=null?timeline.SelectedCameraShot:null;
            preview.SoundEnabled=previewSoundEnabled;
            preview.LightIntensity=previewLightIntensity;
            preview.SetGroundSize(previewGroundSize);
            preview.SetActorOffset(previewActorOffset);
            bool keepTransition=transitionViewing;float time=preview.TransitionCursor;
            if(EnemyMode)preview.ConfigureEnemy(enemy,enemyTestPlayerSet,playerPreviewModel,enemyPreviewModel,targetDistance,targetFacingDegrees);
            else preview.Configure(set,playerPreviewModel,enemyPreviewModel,targetDistance,targetFacingDegrees);
            if(keepTransition)RefreshTransitionPreview(time);else Seek(poseTime);
        }
        void Seek(float time)
        {
            CancelTransitionScrub();
            diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));
            if(Selected==null)return;transitionViewing=false;transitionToggle?.SetValueWithoutNotify(false);
            diagnostics?.ClearGroup(DiagnosticGroup("combat.presentation"));
            var effectBranch = timeline?.SelectedBuffBranch as CombatEffectBuffBranch;
            var effect = effectBranch == null ? null : timeline.SelectedEffect?.ApplyBranch(effectBranch);
            preview?.Seek(Selected,time,effect);UpdateEffectEditor();UpdateHitEditor();scrub?.SetValueWithoutNotify(time);timeline?.SetCursor(time);UpdateStatus();Repaint();
        }
        void UpdateTransitionSelection()
        {
            if(transitionTools==null)return;
            var edge=timeline?.SelectionKind==CombatTimelineItem.Transition?timeline.SelectedTransition:null;
            var window=SelectedInterruptForPreview;
            string id=window!=null?"interrupt:"+window.id:edge?.id;
            bool changed=transitionEdgeId!=id;
            bool targetChanged=UpdateInterruptPreviewTargets(window,changed);
            bool available=edge!=null||interruptPreviewTarget.label!=null;
            transitionTools.style.display=available?DisplayStyle.Flex:DisplayStyle.None;
            if(!available)
            {
                CancelTransitionScrub();
                transitionEdgeId=null;
                diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));
                if(transitionViewing)Seek(Mathf.Min(scrub?.value??0,Selected?.duration??0));
                return;
            }
            float start=window?.start??edge.start,end=window?.end??edge.ExecutionEnd;
            bool automatic=edge?.IsAutomatic==true;
            if(changed){CancelTransitionScrub();transitionEdgeId=id;sourceCut=start;}
            sourceCut=automatic?start:Mathf.Clamp(sourceCut,start,Mathf.Min(end,Selected.duration));
            sourceCutField.SetEnabled(!automatic);sourceCutField.SetValueWithoutNotify(sourceCut);
            if(!transitionViewing)
            {
                transitionMessage.style.display=DisplayStyle.Flex;
                transitionMessage.text=window!=null?$"选择窗口内的切换时刻，查看当前动作如何衔接到「{interruptPreviewTarget.label}」。":
                    automatic?"开启衔接查看，预览自动跳转时间点的姿态与位移。":
                    "选择派生窗口内的切点，开启衔接查看；这里只比较姿态与位移，不执行输入、条件和命中。";
                diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));
            }
            else if(changed||targetChanged)RefreshTransitionPreview(0);
        }
        internal bool TryCreateSelectedTransition(float cut,out CombatTransitionPreview result,out string reason)
        {
            result=null;reason="请先选择一条动作派生";
            var edge=timeline?.SelectedTransition;if(Selected==null||edge==null)return false;
            var errors=new System.Collections.Generic.List<string>();
            var definitions=CombatConfigurationValidation.CollectActions(set,errors);
            if(errors.Count>0){reason=string.Join("\n",errors);return false;}
            if(definitions.Count(a=>a!=null&&a.id==edge.targetId)!=1){reason="派生目标缺失或动作标识重复";return false;}
            CombatConfigurationValidation.ValidateTransitionExtras(edge,set,errors,"衔接：",Selected);
            if(errors.Count>0){reason=string.Join("\n",errors);return false;}
            return CombatTransitionPreview.TryCreate(Selected,definitions.Find(a=>a!=null&&a.id==edge.targetId),edge,cut,out result,out reason);
        }
        void RefreshTransitionPreview(float time)
        {
            CancelTransitionScrub();
            if(!transitionViewing||preview==null)return;
            var window=SelectedInterruptForPreview;
            bool movement=window!=null&&interruptPreviewTarget.action==null;
            string reason=null;
            if(movement&&preview.SetMovementExitPreview(set.locomotionProfile,Selected,window,sourceCut,time,out reason))
            {
                diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));transitionMessage.style.display=DisplayStyle.Flex;
                transitionMessage.text=$"{Selected.displayName} → {preview.MovementExitTargetName} · 目标素材 {preview.MovementExitTargetStart:F3} 秒起播";
                if(window.movementExit.speedMode==CombatMovementInterruptSpeedMode.Inherit)
                    transitionMessage.tooltip="预览使用目标控制速度。运行时继承开始动作前的控制速度。";
                else transitionMessage.tooltip="";
            }
            else if(!movement&&(window!=null
                ?CombatTransitionPreview.TryCreateInterrupt(Selected,interruptPreviewTarget.action,window,interruptPreviewTarget.entry,sourceCut,out var value,out reason)
                :TryCreateSelectedTransition(sourceCut,out value,out reason)))
            {
                preview.SetTransition(value,time);
                diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));transitionMessage.style.display=DisplayStyle.Flex;
                transitionMessage.text=$"{value.Source.displayName} → {value.Target.displayName} · 目标起播 {value.TargetStart:F3} 秒；青色为源轨迹，金色为目标轨迹。";
                transitionMessage.tooltip="";
            }
            else
            {
                preview.Seek(Selected,Mathf.Min(sourceCut,Selected.duration));
                transitionMessage.text="无法预览衔接："+reason;
                transitionMessage.style.display=DisplayStyle.Flex;
                transitionMessage.tooltip="";
                SetCombatDiagnostic("combat.transition",CombatDiagnosticEntry.Error("preview-failed","衔接预览",reason,set));
            }
            transitionToggle.SetValueWithoutNotify(true);UpdateStatus();Repaint();
        }
        void DrawTransitionStrip()
        {
            if(preview?.HasTransitionPreview!=true)return;
            var value=preview.Transition;
            float duration=preview.TransitionDuration,cut=value?.CutSeconds??preview.MovementExitCutSeconds;
            float blend=value?.Transition.blendSeconds??preview.MovementExitBlendSeconds;
            var rect=GUILayoutUtility.GetRect(100,68,GUILayout.ExpandWidth(true));
            const float left=76;float width=Mathf.Max(1,rect.width-left-8);
            float X(float seconds)=>rect.x+left+width*Mathf.Clamp01(seconds/duration);
            EditorGUI.LabelField(new Rect(rect.x,rect.y,72,18),"源动作",EditorStyles.miniLabel);
            EditorGUI.LabelField(new Rect(rect.x,rect.y+22,72,18),"目标动作",EditorStyles.miniLabel);
            var from=new Rect(X(0),rect.y+2,X(cut)-X(0),16);
            var to=new Rect(X(cut),rect.y+24,X(duration)-X(cut),16);
            EditorGUI.DrawRect(from,new Color(.12f,.43f,.42f));EditorGUI.DrawRect(to,new Color(.52f,.35f,.14f));
            var blendRect=new Rect(X(cut),rect.y+2,X(cut+blend)-X(cut),38);
            if(blendRect.width>0)
            {
                EditorGUI.DrawRect(new Rect(blendRect.x,rect.y+2,blendRect.width,16),new Color(.12f,.43f,.42f,.35f));
                EditorGUI.DrawRect(blendRect,new Color(.8f,.8f,.85f,.12f));
                GUI.Label(new Rect(blendRect.x,rect.y+2,blendRect.width,16),new GUIContent("混合", "源动作逐渐淡出，目标动作按所选曲线切入"),EditorStyles.whiteMiniLabel);
            }
            GUI.Label(from,value?.Source.displayName??Selected?.displayName,EditorStyles.whiteMiniLabel);
            GUI.Label(to,value?.Target.displayName??preview.MovementExitTargetName,EditorStyles.whiteMiniLabel);
            if(value==null)EditorGUI.DrawRect(new Rect(X(cut),rect.y,2,42),new Color(.98f,.68f,.33f));
            float cursor=X(preview.TransitionCursor);EditorGUI.DrawRect(new Rect(cursor,rect.y,1,42),Color.white);
            float weight=value?.TargetWeight(preview.TransitionCursor)??preview.MovementExitTargetWeight;
            EditorGUI.LabelField(new Rect(rect.x,rect.y+44,rect.width,20),
                $"{preview.TransitionCursor:F3}／{duration:F3} 秒　目标权重 {weight:P0}",EditorStyles.miniLabel);
            var evt=Event.current;int id=GUIUtility.GetControlID("衔接时间轴".GetHashCode(),FocusType.Passive,rect);
            var eventType=evt.GetTypeForControl(id);
            if(eventType==EventType.MouseDown&&evt.button==0&&rect.Contains(evt.mousePosition)&&GUIUtility.hotControl==0)
            {transitionScrubControl=id;GUIUtility.hotControl=id;preview.PauseTransition();}
            if(GUIUtility.hotControl==id&&(eventType==EventType.MouseDown||eventType==EventType.MouseDrag))
            {preview.SeekTransition((evt.mousePosition.x-rect.x-left)/width*duration);evt.Use();UpdateStatus();Repaint();}
            if(GUIUtility.hotControl==id&&eventType==EventType.MouseUp&&evt.button==0){CancelTransitionScrub();evt.Use();}
            if(GUIUtility.hotControl==id&&eventType==EventType.KeyDown&&evt.keyCode==KeyCode.Escape){CancelTransitionScrub();evt.Use();}
            if(eventType==EventType.Ignore)CancelTransitionScrub();
        }
        void Begin()
        {
            CancelTransitionScrub();
            if(PreviewSuspended){UpdateStatus();return;}
            if(EnemyMode){BeginEnemySimulation();return;}
            if(Selected==null||preview==null){SetCombatDiagnostic("combat.simulation",CombatDiagnosticEntry.Info("no-action","战斗试打","请选择可预览的动作后开始试打。",set));return;}
            var errors=CombatValidation.Validate(set);Validate();
            if(errors.Count>0){diagnostics?.ShowSeverity(CombatDiagnosticSeverity.Error);return;}
            diagnostics?.ClearGroup(DiagnosticGroup("combat.simulation"));diagnostics?.ClearGroup(DiagnosticGroup("combat.transition"));
            transitionViewing=false;transitionToggle?.SetValueWithoutNotify(false);
            preview.Begin(Selected);
            accumulator=0;lastUpdate=EditorApplication.timeSinceStartup;UpdateStatus();
        }
        CombatActionSet ResolveSimulationPlayerSet()
        {
            if(EnemyMode)return enemyTestPlayerSet?enemyTestPlayerSet:enemy?.actionSet;
            var movementSet=showLocomotion?locomotionWorkspace?.LinkedActionSet:null;
            return movementSet?movementSet:set;
        }
        void OpenPlaySimulation()
        {
            var player=ResolveSimulationPlayerSet();
            var group=showLocomotion?"locomotion.simulation":"combat.simulation";
            if(!player&&!CombatSimulationSession.IsActive)
            {
                SetCombatDiagnostic(group,CombatDiagnosticEntry.Info("no-set","Play 模拟",showLocomotion
                    ?"请先在“绑定资产设置”指定“关联战斗动作集”，或在“战斗动作”页选择玩家动作集。"
                    :"请先选择玩家动作集。"));
                return;
            }
            diagnostics?.ClearGroup(DiagnosticGroup(group));
            preview?.Pause();preview?.PauseTransition();
            CombatSimulationWindow.Open(player,simulationPlayerPrefab?simulationPlayerPrefab:playerPreviewModel,
                enemy,enemyPreviewModel,targetDistance,previewLightIntensity,startWithConfiguredEnemy: EnemyMode);
        }
        internal struct CombatSimulationLaunch
        {
            public CombatActionSet set;
            public GameObject playerPrefab;
            public CombatEnemyDefinition enemy;
            public GameObject enemyPrefab;
            public float distance;
            public float lightIntensity;
            public bool withEnemy;
        }
        internal bool TryResolveSimulationLaunch(out CombatSimulationLaunch launch)
        {
            launch=default;
            var player=ResolveSimulationPlayerSet();
            if(!player)return false;
            launch.set=player;
            launch.playerPrefab=simulationPlayerPrefab?simulationPlayerPrefab:playerPreviewModel;
            launch.enemy=enemy;
            launch.enemyPrefab=enemyPreviewModel;
            launch.distance=targetDistance;
            launch.lightIntensity=previewLightIntensity;
            launch.withEnemy=EnemyMode;
            return true;
        }
        CombatActionRunner ObservedPlayRunner()
        {
            var host=CombatSimulationHost.Active;if(!host)return null;
            if(!EnemyMode)return host.Player&&host.Player.actionSet==set?host.Player.Runner:null;
            foreach(var actor in host.Enemies)
                if(actor&&actor.actionSet==set&&actor.TryGetComponent<CombatEnemyActor>(out var driver)&&driver.definition==enemy)return actor.Runner;
            return null;
        }
        void UpdateSimulation()
        {
            double now=EditorApplication.timeSinceStartup;float delta=(float)Math.Min(.1,now-lastUpdate);lastUpdate=now;
            if(highlightedTarget!=null)
            {
                if(now>=highlightUntil)highlightedTarget=null;
                detail?.MarkDirtyRepaint();
            }
            if(CombatSimulationHost.Active){RefreshEnemyBrainView();detail?.MarkDirtyRepaint();}
            if(PreviewSuspended)return;
            if(showLocomotion||preview==null)return;
            if(preview.TransitionPlaying){preview.TickTransition(delta);transitionStrip.MarkDirtyRepaint();UpdateStatus();Repaint();return;}
            if(!preview.Simulating){if(preview.TickIdlePresentation(delta))Repaint();return;}
            accumulator+=delta;while(accumulator>=1f/60){preview.Tick(1f/60);accumulator-=1f/60;}
            FollowSimulatedAction();UpdateStatus();Repaint();
        }
        void UpdateStatus()
        {
            if(mode==null)return;mode.text=PreviewSuspended?"Play 预览暂停":transitionViewing?"衔接查看":preview?.PlacingCameraShot==true?"摆放镜头":preview?.World==null?"姿态查看":preview.Simulating?"实战模拟":"模拟暂停";
            previewControls?.SetEnabled(!PreviewSuspended);
            scrub.style.display=transitionViewing?DisplayStyle.None:DisplayStyle.Flex;
            bool hasTransition=transitionViewing&&preview?.HasTransitionPreview==true;
            transitionStrip.style.display=hasTransition?DisplayStyle.Flex:DisplayStyle.None;
            if(!hasTransition)CancelTransitionScrub();
            var pages=rootVisualElement.Q("工作台页面");
            bool compact=position.height<700||(pages!=null&&pages.contentRect.height>0&&pages.contentRect.height<554);
            rootVisualElement.Q("角色预览视口").style.minHeight=hasTransition&&!compact?180:90;
            rootVisualElement.Q("轨道区域").style.minHeight=hasTransition?180:(compact?200:280);
            transitionPlay.SetEnabled(hasTransition);transitionStep.SetEnabled(hasTransition);
            transitionPlay.text=preview?.TransitionPlaying==true?"暂停衔接":"播放衔接";
            RefreshEnemyBrainView();
            if(PreviewSuspended)status.text=PlayPreviewHint;
            else if(preview?.World!=null)
            {
                var world=preview.World;string result=world.LastHit.HasValue?CombatText.Outcome(world.LastHit.Value.outcome):"尚未发生接触";
                status.text=EnemyMode?$"玩家生命 {world.player.health:F0}　敌人生命 {world.target.health:F0}　敌人资源 {world.target.runner.Resource:F0}　{result}　敌人卡肉剩余 {world.target.runner.FreezeRemaining:F3}秒":
                    $"攻击方生命 {world.player.health:F0}　目标生命 {world.target.health:F0}　资源 {world.player.runner.Resource:F0}　{result}　卡肉剩余 {world.player.runner.FreezeRemaining:F3}秒";
                status.text+=BehaviorStatus(EnemyMode?world.target.runner:world.player.runner);
                if(EnemyMode)status.text+="\n敌人决策："+(preview.EnemyBrain?.LastReason??"未启动");
            }else if(hasTransition&&preview.HasMovementExitPreview)
                status.text=$"{Selected?.displayName} → {preview.MovementExitTargetName}　切点 {sourceCut:F3} 秒　目标素材 {preview.MovementExitTargetTime:F3} 秒";
            else if(hasTransition)
            {var value=preview.Transition;status.text=$"{value.Source.displayName} → {value.Target.displayName}　源 {value.SourceTime(preview.TransitionCursor):F3} 秒　目标 {value.TargetTime(preview.TransitionCursor):F3} 秒　目标权重 {value.TargetWeight(preview.TransitionCursor):P0}";}
            else status.text=$"{Selected?.displayName}　{preview?.Cursor:F3} 秒";
            SchedulePreviewLayout();
        }
        void Validate()
        {
            if(validation==null)return;
            ValidateCameraSettings();
            var errors=ActionValidationErrors(set,"validation-","配置校验");
            ValidateEnemy(errors.Count==0);
            validation.text=errors.Count==0?"配置有效":"发现 "+errors.Count+" 项问题";validation.tooltip=string.Join("\n",errors.Select(error=>error.Message));
            if(!set)SetCombatDiagnostic("combat.validation",CombatDiagnosticEntry.Info("choose-set","配置校验","请选择动作集；也可在 Project 中右键“Create → 战斗编辑器 → 战斗配置 → 动作集”创建。"));
            else if(errors.Count==0)SetCombatDiagnostic("combat.validation",CombatDiagnosticEntry.Info("valid-set","配置校验","当前动作集配置校验通过。",set));
            else diagnostics?.SetGroup(DiagnosticGroup("combat.validation"),errors);
        }
        void AddAction(){if(!set)return;Undo.RecordObject(set,"新建战斗动作");set.actions??=new System.Collections.Generic.List<CombatAction>();set.actions.Add(new CombatAction{displayName=UniqueActionName(set,"新动作"),module=Selected?.module??"基础动作",motionSource=CombatMotionSource.BakedRootMotion});selected=set.actions.Count-1;EditorUtility.SetDirty(set);RefreshAll();}
        void DeleteAction(CombatActionSet owner,string actionId)
        {
            if(!owner||set!=owner||owner.actions==null)return;
            int index=owner.actions.FindIndex(action=>action!=null&&action.id==actionId);if(index<0)return;
            string selectedId=Selected?.id;
            Undo.IncrementCurrentGroup();int undoGroup=Undo.GetCurrentGroup();
            Undo.RegisterCompleteObjectUndo(new UnityEngine.Object[]{owner,this},"删除战斗动作");
            owner.actions.RemoveAt(index);
            int preserved=owner.actions.FindIndex(action=>action!=null&&action.id==selectedId);
            selected=preserved>=0?preserved:Mathf.Clamp(index,0,Mathf.Max(0,owner.actions.Count-1));
            motionMessage=null;inspectorScroll=Vector2.zero;ClearCombatOperationDiagnostics();timeline?.ClearSelection();
            EditorUtility.SetDirty(owner);RefreshAll();
            Undo.CollapseUndoOperations(undoGroup);Undo.IncrementCurrentGroup();
        }
        void Duplicate()
        {
            if(Selected==null)return;Undo.RecordObject(set,"复制战斗动作");var action=CopyIndependentAction(set,Selected);
            set.actions.Add(action);selected=set.actions.Count-1;EditorUtility.SetDirty(set);RefreshAll();
            SetCombatDiagnostic("combat.action.copy",CombatDiagnosticEntry.Info("copied","复制动作","已复制为独立动作，保留有效派生；需要作为连招新段使用时，请指定连招组和新的段数。",set));
        }
    }
}
