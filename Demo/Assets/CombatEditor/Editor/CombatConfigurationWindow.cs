using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed class CombatConfigurationWindow : EditorWindow
    {
        [SerializeField] CombatActionSet set;
        UnityEngine.Object current;
        ScrollView list;
        IMGUIContainer inspector;
        string search="", inputKey="attack", modifiers="", attribute="health", tag="empowered";
        float attributeValue=100;
        int direction, subject;
        Vector2 scroll;
        CombatActionRunner runner;
        string lastResult="";
        CombatDiagnosticSeverity lastResultSeverity=CombatDiagnosticSeverity.Information;
        CombatDiagnosticsPanel diagnostics;
        double abilityLibraryHighlightUntil;
        [MenuItem("战斗编辑器/输入与模组配置")]
        public static void OpenMenu()=>Open(Selection.activeObject as CombatActionSet);
        public static void Open(CombatActionSet value) => Open(value, false);
        static void Open(CombatActionSet value, bool highlightAbilityLibrary)
        {
            var window=GetWindow<CombatConfigurationWindow>();window.titleContent=new GUIContent("输入与模组配置");
            if (!highlightAbilityLibrary || window.set != value) window.ApplyActionSet(value);
            else if (window.current != value) window.SelectAsset(value);
            else window.scroll = Vector2.zero;
            window.minSize=new Vector2(650,480);window.Show();CombatWindowControls.Restore(window);window.RefreshList();
            if (highlightAbilityLibrary)
            {
                window.abilityLibraryHighlightUntil = EditorApplication.timeSinceStartup + 3;
                window.rootVisualElement.schedule.Execute(window.Repaint).StartingIn(3000);
                window.Focus();
                window.Repaint();
            }
        }

        internal static Action GetAbilityLibraryLocator(CombatActionSet owner, string message)
        {
            if (!owner || owner.abilityLibrary || !message.Split('\n').Contains(CombatAbilityValidation.MissingLibraryMessage))
                return null;
            return () => { if (owner) Open(owner, true); };
        }

        void OnEnable(){Undo.undoRedoPerformed+=AuthoringChanged;ChineseInspector.ReferenceChanged+=ReferenceSelectionChanged;}
        void OnDisable(){Undo.undoRedoPerformed-=AuthoringChanged;ChineseInspector.ReferenceChanged-=ReferenceSelectionChanged;}
        void ReferenceSelectionChanged(UnityEngine.Object target)
        {
            if(target!=current&&target!=set&&target!=set?.inputProfile&&!(set?.modules?.Contains(target as CombatModule)??false))return;
            EditorApplication.delayCall+=()=>{if(this)AuthoringChanged();};
        }
        void ClearSearch()
        {search="";rootVisualElement.Q<TextField>("配置搜索")?.SetValueWithoutNotify("");RefreshList();}
        void AuthoringChanged()
        {
            if (runner != null)
            {
                runner = null;
                SetResult("配置已变化，请按当前配置重建执行器。", CombatDiagnosticSeverity.Warning);
            }
            else if (lastResultSeverity == CombatDiagnosticSeverity.Error)
            {
                lastResult = "";
            }
            RefreshList();
            inspector?.MarkDirtyRepaint();
            PublishDiagnostics();
        }
        public void CreateGUI()
        {
            rootVisualElement.Clear();rootVisualElement.style.flexDirection=FlexDirection.Column;
            var toolbar=new Toolbar();toolbar.style.flexWrap=Wrap.Wrap;toolbar.style.height=StyleKeyword.Auto;rootVisualElement.Add(toolbar);
            var field=new ObjectField("装配动作集"){name="配置装配动作集",objectType=typeof(CombatActionSet),allowSceneObjects=false,value=set};field.style.width=350;
            field.RegisterValueChangedCallback(evt=>ApplyActionSet(evt.newValue as CombatActionSet));toolbar.Add(field);
            toolbar.Add(new ToolbarButton(()=>CreateAsset(true)){text="新建输入配置"});toolbar.Add(new ToolbarButton(()=>CreateAsset(false)){text="新建模组"});
            toolbar.Add(new ToolbarButton(()=>{AssetDatabase.SaveAssets();RefreshList();}){text="保存与校验"});
            CombatWindowControls.Add(this,toolbar);
            var footerSplit=CombatWorkbench.Split("配置诊断分隔",1,26,TwoPaneSplitViewOrientation.Vertical);rootVisualElement.Add(footerSplit);
            var body=new VisualElement();body.style.minHeight=210;footerSplit.Add(body);
            var split=CombatWorkbench.Split("输入与模组分隔",0,220,TwoPaneSplitViewOrientation.Horizontal);body.Add(split);
            var left=new VisualElement();left.style.minWidth=150;split.Add(left);
            var filter=new TextField("搜索"){name="配置搜索",tooltip="按中文名称、英文别名、输入标识和设备路径搜索"};
            filter.labelElement.style.minWidth=35;filter.labelElement.style.width=35;
            filter.RegisterValueChangedCallback(evt=>{search=evt.newValue;RefreshList();});left.Add(filter);
            list=new ScrollView(){name="配置资产列表"};list.style.flexGrow=1;left.Add(list);
            inspector=new IMGUIContainer(DrawInspector){name="配置资产编辑"};inspector.style.flexGrow=1;inspector.style.minWidth=350;split.Add(inspector);
            diagnostics=new CombatDiagnosticsPanel {name="配置诊断面板"};footerSplit.Add(diagnostics);
            float expandedHeight=160;
            diagnostics.style.maxHeight=26;
            diagnostics.ExpandedChanged+=expanded=>
            {
                if(!expanded&&diagnostics.resolvedStyle.height>=126)expandedHeight=diagnostics.resolvedStyle.height;
                if(expanded)diagnostics.style.maxHeight=StyleKeyword.None;else diagnostics.style.maxHeight=26;
                footerSplit.fixedPaneInitialDimension=expanded?expandedHeight:26;
            };
            if(!current)current=set;RefreshList();
        }
        void RefreshList()
        {
            if(list==null)return;list.Clear();
            void Row(UnityEngine.Object asset,string title,string aliases)
            {
                if(!asset||!ChineseInspector.MatchesReferenceSearch(title+" "+aliases,search))return;
                var button=new Button(()=>SelectAsset(asset)){text=title};button.style.height=35;
                if(current==asset)button.style.backgroundColor=new Color(.22f,.4f,.55f);list.Add(button);
            }
            if(set)
            {
                Row(set,"装配 · "+set.displayName,set.aliases);
                if(set.inputProfile)Row(set.inputProfile,"输入 · "+set.inputProfile.displayName,set.inputProfile.aliases+" "+string.Join(" ",(set.inputProfile.bindings??new List<CombatInputBinding>()).Where(b=>b!=null).Select(b=>b.displayName+" "+b.aliases+" "+b.key+" "+b.controlPath)));
                foreach(var module in set.modules??new List<CombatModule>())if(module)Row(module,"模组 · "+module.displayName,module.aliases+" "+module.id);
            }
            var hint=new Label("可将同一输入配置或模组装配到多个动作集。");hint.style.whiteSpace=WhiteSpace.Normal;hint.style.marginTop=6;list.Add(hint);
        }
        void CreateAsset(bool input)
        {
            string path=EditorUtility.SaveFilePanelInProject(input?"创建输入配置":"创建战斗模组",input?"新输入配置":"新战斗模组","asset","选择资产保存位置");
            if(string.IsNullOrEmpty(path))return;
            UnityEngine.Object asset;
            if(input)asset=CreateInstance<CombatInputProfile>();
            else
            {
                var module=CreateInstance<CombatModule>();module.actionSet=set;module.entryActionId=set?.actions?.FirstOrDefault(action=>action!=null)?.id;asset=module;
            }
            AssetDatabase.CreateAsset(asset,path);Undo.RegisterCreatedObjectUndo(asset,"创建战斗配置");
            if(set)
            {
                Undo.RecordObject(set,"装配战斗配置");
                if(input)set.inputProfile=(CombatInputProfile)asset;
                else {if(set.modules==null)set.modules=new List<CombatModule>();set.modules.Add((CombatModule)asset);if(set.modules.Count==1)set.initialModuleId=((CombatModule)asset).id;}
                EditorUtility.SetDirty(set);
            }
            SelectAsset(asset);AssetDatabase.SaveAssets();
        }
        void DrawInspector()
        {
            scroll=EditorGUILayout.BeginScrollView(scroll);
            float width=EditorGUIUtility.labelWidth;EditorGUIUtility.labelWidth=145;
            if(!current)EditorGUILayout.HelpBox("选择装配动作集，或创建输入配置与战斗模组。",MessageType.Info);
            else
            {
                var serialized=new SerializedObject(current);serialized.Update();
                var previousLibrary = set ? set.abilityLibrary : null;
                EditorGUILayout.LabelField(current is CombatActionSet?"战斗装配":current is CombatInputProfile?"输入配置":"战斗模组",EditorStyles.boldLabel);
                if(current is CombatInputProfile profile)CombatConfigurationGUI.DrawInput(serialized,profile,search,ClearSearch);
                else if(current is CombatModule module)CombatConfigurationGUI.DrawModule(serialized,module,set,search);
                else
                {
                    ChineseInspector.Draw(serialized.FindProperty("displayName"), set);
                    DrawAbilityLibrary(serialized.FindProperty(nameof(CombatActionSet.abilityLibrary)));
                    foreach(string name in new[]{"inputProfile","modules","initialModuleId","reactionProfile","idleTransitions"})ChineseInspector.Draw(serialized.FindProperty(name),set);
                    EditorGUILayout.Space();EditorGUILayout.LabelField("基础移动",EditorStyles.boldLabel);
                    var locomotion=serialized.FindProperty("locomotionProfile");
                    if(locomotion!=null)
                    {
                        EditorGUI.BeginChangeCheck();EditorGUILayout.PropertyField(locomotion,new GUIContent("移动衔接"));
                        if(EditorGUI.EndChangeCheck())
                        {
                            serialized.ApplyModifiedProperties();
                            CombatLocomotionInspectorGUI.LinkActionSet(locomotion.objectReferenceValue as CombatLocomotionProfile,set);
                            AuthoringChanged();
                        }
                        var movement=locomotion.objectReferenceValue as CombatLocomotionProfile;
                        using(new EditorGUI.DisabledScope(!movement))if(GUILayout.Button("打开移动衔接配置"))CombatWorkbench.OpenLocomotion(movement);
                        EditorGUILayout.HelpBox("指定移动状态绑定并启用其运行控制；Controller 保存待机、走路、跑步等状态，移动衔接负责选择和切换。冲刺、闪避与格挡继续在战斗动作中配置。",MessageType.None);
                    }
                    EditorGUILayout.HelpBox("未被任何模组收录的动作属于公共动作，可用于格挡、闪避与受击。原动作的模组文字是列表分类；独立模组资产决定运行时成员与切换。",MessageType.None);
                }
                if(serialized.ApplyModifiedProperties()){AuthoringChanged();}
                if (set && set.abilityLibrary != previousLibrary) ChineseInspector.NotifyReferenceChanged(set);
                if(set)
                {
                    EditorGUILayout.Space();DrawSimulation();
                }
            }
            EditorGUIUtility.labelWidth=width;EditorGUILayout.EndScrollView();PublishDiagnostics();
        }
        void DrawAbilityLibrary(SerializedProperty property)
        {
            Rect row = EditorGUILayout.GetControlRect();
            if (Event.current.type == EventType.Repaint && EditorApplication.timeSinceStartup < abilityLibraryHighlightUntil)
            {
                var gold = new Color(1f, .76f, .23f);
                EditorGUI.DrawRect(new Rect(row.x - 3, row.y, 2, row.height), gold);
                EditorGUI.DrawRect(row, new Color(gold.r, gold.g, gold.b, .22f));
            }
            EditorGUI.PropertyField(row, property, new GUIContent(ChineseInspector.Label(property.name)));
        }
        void DrawSimulation()
        {
            EditorGUILayout.LabelField("配置执行检查",EditorStyles.boldLabel);
            if(GUILayout.Button("按当前配置重建执行器"))
            {
                try
                {
                    runner=new CombatActionRunner(set,100);
                    var target=new CombatConditionValues();target.SetAttribute(CombatAttributeKeys.Health,100);runner.Context.Target=target;
                    SetResult("执行器已建立；按下、松开和步进检查实际输入规则。",CombatDiagnosticSeverity.Information);
                }
                catch(ArgumentException exception){runner=null;SetResult(exception.Message,CombatDiagnosticSeverity.Error);}
            }
            if(runner!=null)
            {
                string moduleName=set.modules.Find(m=>m&&m.id==runner.ActiveModuleId)?.displayName??"未启用独立模组";
                EditorGUILayout.LabelField($"{runner.InputTime:F2} 秒 · {moduleName} · {runner.Current?.Definition.displayName??"待机"} · 资源 {runner.Resource:F0}",EditorStyles.wordWrappedMiniLabel);
                inputKey=EditorGUILayout.TextField("输入标识",inputKey);
                direction=EditorGUILayout.Popup("输入方向",direction,new[]{"无方向","向前","向后","向左","向右","左前","右前","左后","右后"});
                runner.Inputs.SetDirection((CombatInputDirection)(direction+1));
                using(new EditorGUILayout.HorizontalScope())
                {
                    if(GUILayout.Button("按下"))runner.Inputs.Press(inputKey,runner.InputTime);
                    if(GUILayout.Button("松开"))runner.Inputs.Release(inputKey,runner.InputTime);
                    if(GUILayout.Button("前进 0.1 秒"))for(int i=0;i<6;i++)runner.Tick(1f/60);
                }
                modifiers=EditorGUILayout.TextField("模拟组合键（空格分隔）",modifiers);
                using(new EditorGUILayout.HorizontalScope())
                {
                    if(GUILayout.Button("注入短按"))Simulate(InputGesture.Tap);
                    if(GUILayout.Button("注入长按"))Simulate(InputGesture.Hold);
                }
                foreach(var module in set.modules)if(module&&GUILayout.Button("切换模组 · "+module.displayName))
                {bool switched=runner.TrySwitchModule(module.id,out string reason);SetResult(reason,switched?CombatDiagnosticSeverity.Information:CombatDiagnosticSeverity.Warning);}
                subject=EditorGUILayout.Popup("条件测试对象",subject,new[]{"自身","目标"});
                attribute=EditorGUILayout.TextField("属性标识",attribute);attributeValue=EditorGUILayout.FloatField("属性值",attributeValue);
                if(GUILayout.Button("设置测试属性"))SetTestAttribute();
                tag=EditorGUILayout.TextField("标签标识",tag);
                using(new EditorGUILayout.HorizontalScope())
                {if(GUILayout.Button("添加标签"))SetTag(true);if(GUILayout.Button("移除标签"))SetTag(false);}
                foreach(var item in runner.Trace.Reverse().Take(8))EditorGUILayout.LabelField($"{item.Time:F2} · {item.Reason}",EditorStyles.wordWrappedMiniLabel);
            }
        }
        void ApplyActionSet(CombatActionSet value)
        {
            set=value;runner=null;
            rootVisualElement.Q<ObjectField>("配置装配动作集")?.SetValueWithoutNotify(value);
            SelectAsset(value);
        }
        void SelectAsset(UnityEngine.Object value)
        {
            current=value;scroll=Vector2.zero;lastResult="";abilityLibraryHighlightUntil=0;
            inspector?.MarkDirtyRepaint();RefreshList();PublishDiagnostics();
        }
        void SetResult(string message,CombatDiagnosticSeverity severity){lastResult=message;lastResultSeverity=severity;PublishDiagnostics();}
        void PublishDiagnostics()
        {
            if(diagnostics==null)return;
            var entries=new List<CombatDiagnosticEntry>();
            if(!current)entries.Add(CombatDiagnosticEntry.Info("empty","配置","选择装配动作集，或创建输入配置与战斗模组。"));
            else
            {
                var locations = new CombatValidationLocations();
                var errors=current is CombatInputProfile p?p.Validate():set?CombatValidation.Validate(set, null, locations):new List<string>();
                for (int i = 0; i < errors.Count; i++)
                {
                    string message = errors[i];
                    entries.Add(CombatDiagnosticEntry.Error("validation-" + i, "配置校验", message, current,
                        locations.TryGet(i, out var target) ? CombatWorkbench.ValidationLocator(set, target) : GetAbilityLibraryLocator(set, message)));
                }
                if(current is CombatInputProfile input)
                    entries.AddRange(input.CameraBindingWarnings().Select((message,index)=>CombatDiagnosticEntry.Warning("camera-input-"+index,"镜头输入",message,input)));
                if(errors.Count==0)entries.Add(!set&&current is CombatModule
                    ?CombatDiagnosticEntry.Warning("unassembled","配置校验","尚未装配，请在动作集中检查入口与成员。",current)
                    :CombatDiagnosticEntry.Info("valid","配置校验","配置有效。",current));
            }
            diagnostics.SetGroup("configuration.execution", string.IsNullOrEmpty(lastResult) ? Array.Empty<CombatDiagnosticEntry>() :
                new[] { new CombatDiagnosticEntry("result", lastResultSeverity, "执行检查", lastResult, set, GetAbilityLibraryLocator(set, lastResult)) });
            diagnostics.SetGroup("configuration.validation",entries);
        }
        void SetTestAttribute()
        {
            if(string.IsNullOrWhiteSpace(attribute)||!CombatValidation.Finite(attributeValue))
            {SetResult("属性标识和数值需要有效。",CombatDiagnosticSeverity.Error);return;}
            if(subject!=0)((CombatConditionValues)runner.Context.Target).SetAttribute(attribute,attributeValue);
            else if(attribute==CombatAttributeKeys.Resource)runner.SetResource(attributeValue);
            else if(!runner.Effects.SetBase(attribute,attributeValue))
            {SetResult("技能与状态库中没有属性 · "+attribute+"。",CombatDiagnosticSeverity.Error);return;}
            SetResult("已设置"+(subject==0?"自身":"目标")+"测试属性 · "+attribute+"。",CombatDiagnosticSeverity.Information);
        }
        void SetTag(bool present)
        {
            if(string.IsNullOrWhiteSpace(tag)){SetResult("标签标识不能为空。",CombatDiagnosticSeverity.Error);return;}
            if(subject==0)runner.Effects.SetOwnedTag(tag,null,present);
            else ((CombatConditionValues)runner.Context.Target).SetTag(tag,present);
            SetResult("已"+(present?"添加":"移除")+(subject==0?"自身":"目标")+"测试标签 · "+tag+"。",CombatDiagnosticSeverity.Information);
        }
        void Simulate(InputGesture gesture)
        {runner.Inputs.Inject(inputKey,gesture,runner.InputTime,gesture==InputGesture.Hold?.8f:0,CombatInputDirection.Any,modifiers.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries));runner.Tick(1f/60);}
    }

    public static class CombatConfigurationGUI
    {
        static void Fields(SerializedObject serialized,CombatActionSet set,params string[] names)
        {foreach(string name in names)ChineseInspector.Draw(serialized.FindProperty(name),set);}
        public static void DrawInput(SerializedObject serialized,CombatInputProfile profile,string filter="",Action onAdded=null)
        {
            Fields(serialized,null,"displayName","aliases","tapLimit","holdThreshold","defaultBufferSeconds","historySeconds");
            EditorGUILayout.HelpBox("按下即时触发；短按在松开时生成；长按按派生阈值判断。已提交的按下或长按会抑制同次短按，按下后仍可长按升级，松开事件保留。方向与组合键在按下时记录。相同输入标识可以绑定多个设备按键。",MessageType.None);
            var bindings=serialized.FindProperty("bindings");
            for(int i=0;i<bindings.arraySize;i++)
            {
                var item=bindings.GetArrayElementAtIndex(i);
                string text=item.FindPropertyRelative("displayName").stringValue+" "+item.FindPropertyRelative("aliases").stringValue+" "+item.FindPropertyRelative("key").stringValue+" "+item.FindPropertyRelative("controlPath").stringValue;
                if(!ChineseInspector.MatchesReferenceSearch(text,filter))continue;
                using(new EditorGUILayout.HorizontalScope())
                {
                    item.isExpanded=EditorGUILayout.Foldout(item.isExpanded,item.FindPropertyRelative("displayName").stringValue+"（"+item.FindPropertyRelative("key").stringValue+"）",true);
                    if(GUILayout.Button("删除",GUILayout.Width(45))){bindings.DeleteArrayElementAtIndex(i);break;}
                }
                if(item.isExpanded)ChineseInspector.DrawChildren(item,null);
            }
            if(GUILayout.Button("添加按键映射"))
            {
                int index=bindings.arraySize++;ChineseInspector.InitializeArrayItem(bindings,index);var item=bindings.GetArrayElementAtIndex(index);
                item.FindPropertyRelative("key").stringValue=UniqueInputKey(bindings,index);onAdded?.Invoke();
            }
            EditorGUILayout.Space();EditorGUILayout.LabelField("方向输入",EditorStyles.boldLabel);
            var d=serialized.FindProperty("direction");ChineseInspector.Draw(d.FindPropertyRelative("useKeyboard"));
            if(d.FindPropertyRelative("useKeyboard").boolValue)
                foreach(string name in new[]{"forwardPath","backwardPath","leftPath","rightPath"})ChineseInspector.Draw(d.FindPropertyRelative(name));
            ChineseInspector.Draw(d.FindPropertyRelative("useVector"));
            if(d.FindPropertyRelative("useVector").boolValue)ChineseInspector.Draw(d.FindPropertyRelative("vectorPath"));
            if(d.FindPropertyRelative("useKeyboard").boolValue||d.FindPropertyRelative("useVector").boolValue)ChineseInspector.Draw(d.FindPropertyRelative("deadzone"));
            EditorGUILayout.LabelField("前后左右相对于输入坐标；第三人称镜头组件将其转换为水平世界方向，供移动与选敌使用。设备路径：<Mouse>/leftButton、<Keyboard>/e、<Gamepad>/buttonSouth。",EditorStyles.wordWrappedMiniLabel);
            var camera=serialized.FindProperty("camera");
            camera.isExpanded=EditorGUILayout.Foldout(camera.isExpanded,"镜头操作",true);
            if(camera.isExpanded)
                using(new EditorGUI.IndentLevelScope())
                {
                    void CameraField(string name,string label,string tip="")=>EditorGUILayout.PropertyField(camera.FindPropertyRelative(name),new GUIContent(label,tip));
                    CameraField("holdToLook","运行时按键转镜头","默认关闭：移动鼠标直接转动镜头。开启后，需按住下方启用按键。");
                    CameraField("lookButtonPath",camera.FindPropertyRelative("holdToLook").boolValue?"转镜头／自由观察按键":"自由观察按键","默认鼠标右键；自由观察始终按住此键操作，不影响跟随模式的格挡输入。");
                    CameraField("lookPath","转向二维控件","默认 <Mouse>/delta；留空禁用转向。灵敏度在公共配置的摄像机镜头中调整。");
                    CameraField("zoomPath","缩放二维控件","默认 <Mouse>/scroll；留空禁用缩放。");
                    CameraField("freeUpPath","自由观察上升");CameraField("freeDownPath","自由观察下降");
                    EditorGUILayout.LabelField("跟随模式默认移动鼠标转镜头。自由观察按住启用按键，前后左右复用方向按键；灵敏度与距离在“公共配置 → 摄像机镜头”中调整。",EditorStyles.wordWrappedMiniLabel);
                }
        }
        public static string UniqueInputKey(SerializedProperty bindings,int excludedIndex)
        {
            var keys=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<bindings.arraySize;i++)if(i!=excludedIndex)keys.Add(bindings.GetArrayElementAtIndex(i).FindPropertyRelative("key").stringValue);
            string key="new_input";for(int suffix=2;keys.Contains(key);suffix++)key="new_input_"+suffix;
            return key;
        }
        public static void DrawModule(SerializedObject serialized,CombatModule module,CombatActionSet assembly,string filter="")
        {
            Fields(serialized,null,"displayName","aliases","actionSet");
            var source=serialized.FindProperty("actionSet").objectReferenceValue as CombatActionSet;
            source=source?source:assembly;
            var actions=source?(source.actions??new List<CombatAction>()).Where(a=>a!=null).ToList():new List<CombatAction>();
            EditorGUILayout.HelpBox("成员为空表示使用来源动作集全部动作；入口、退出动作与不切换模组的待机入口只能从当前成员中选择。指定退出动作后，只允许在该动作执行中或自然结束后切换；需要在动作图里配置如何进入退出动作。",MessageType.None);
            var members=serialized.FindProperty("actionIds");members.isExpanded=EditorGUILayout.Foldout(members.isExpanded,"成员动作（"+members.arraySize+"）",true);
            if(members.isExpanded)
            {
                EditorGUILayout.LabelField(members.arraySize==0?"当前包含来源动作集的全部动作":"当前使用指定成员",EditorStyles.miniLabel);
                if(source&&members.arraySize==0&&GUILayout.Button("改为指定成员"))
                    foreach(var action in actions){int n=members.arraySize++;members.GetArrayElementAtIndex(n).stringValue=action.id;}
                if(source)foreach(var action in actions)
                {
                    if(!ChineseInspector.MatchesReferenceSearch(action.displayName+" "+action.aliases+" "+action.id,filter))continue;
                    int index=-1;for(int i=0;i<members.arraySize;i++)if(members.GetArrayElementAtIndex(i).stringValue==action.id)index=i;
                    bool all=members.arraySize==0;bool included=all||index>=0;bool value;
                    using(new EditorGUI.DisabledScope(included&&(all?actions.Count<=1:members.arraySize==1)))
                        value=EditorGUILayout.ToggleLeft(action.displayName,included);
                    if(all&&!value)
                    {
                        foreach(var other in actions.Where(a=>a.id!=action.id)){int n=members.arraySize++;members.GetArrayElementAtIndex(n).stringValue=other.id;}
                        continue;
                    }
                    if(value&&!included){int n=members.arraySize++;members.GetArrayElementAtIndex(n).stringValue=action.id;}
                    else if(!value&&included&&members.arraySize>1)members.DeleteArrayElementAtIndex(index);
                }
                else EditorGUILayout.HelpBox("请选择来源动作集。未指定来源时，装配工程会使用自身动作。",MessageType.Info);
                if(source)for(int i=members.arraySize-1;i>=0;i--)
                {
                    string id=members.GetArrayElementAtIndex(i).stringValue;
                    if(actions.Exists(a=>a.id==id))continue;
                    using(new EditorGUILayout.HorizontalScope()){EditorGUILayout.LabelField("缺失成员引用："+id,EditorStyles.wordWrappedMiniLabel);if(GUILayout.Button("删除",GUILayout.Width(45)))members.DeleteArrayElementAtIndex(i);}
                }
                if(GUILayout.Button("清空成员筛选（全部动作）"))members.ClearArray();
                EditorGUILayout.LabelField("指定成员至少保留一个动作；清空筛选会恢复全部动作。",EditorStyles.wordWrappedMiniLabel);
            }
            Fields(serialized,source,"entryActionId","exitActionId");
            foreach(string name in new[]{"entryConditions","exitConditions"})ChineseInspector.DrawConditions(serialized.FindProperty(name));
            ChineseInspector.Draw(serialized.FindProperty("entryTransitions"),assembly?assembly:source);
            Fields(serialized,null,"id");
            if(source&&GUILayout.Button("打开来源动作图"))CombatWorkbench.Open(source);
        }
    }
    [CustomEditor(typeof(CombatInputProfile))]
    public sealed class InputProfileInspector:Editor
    {
        public override void OnInspectorGUI(){serializedObject.Update();CombatConfigurationGUI.DrawInput(serializedObject,(CombatInputProfile)target);serializedObject.ApplyModifiedProperties();foreach(string error in ((CombatInputProfile)target).Validate())EditorGUILayout.HelpBox(error,MessageType.Warning);foreach(string warning in ((CombatInputProfile)target).CameraBindingWarnings())EditorGUILayout.HelpBox(warning,MessageType.Warning);}
    }
    [CustomEditor(typeof(CombatModule))]
    public sealed class ModuleInspector:Editor
    {public override void OnInspectorGUI(){serializedObject.Update();CombatConfigurationGUI.DrawModule(serializedObject,(CombatModule)target,null);serializedObject.ApplyModifiedProperties();}}
}
