using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    /// <summary>Editable behavior tree canvas. Invalid references remain visible and repairable.</summary>
    public sealed partial class CombatBehaviorTreeView : VisualElement
    {
        const float Width=218, Height=92;
        readonly VisualElement viewport,canvas,edgeLabels,empty;
        readonly Label percent,emptyMessage;
        readonly Button newWindow,addRoot;
        readonly CombatGraphNavigation navigation;
        readonly List<(CombatBehaviorNode data,Button view)> views=new List<(CombatBehaviorNode,Button)>();
        readonly HashSet<string> folded=new HashSet<string>(),hiddenNodes=new HashSet<string>();
        CombatBehaviorTree tree;
        CombatActionSet actions;
        IReadOnlyDictionary<string,CombatBehaviorNodeState> runtime;
        string selectedId,connecting,focusPending;
        float zoom=1;
        Vector2 pan=new Vector2(20,20),down,start,edgeEnd;
        int pointer=-1;
        VisualElement capture;
        CombatBehaviorNode moving;
        bool moved,fitPending;
        public event Action<string> Selected;
        public event Action Changed;
        public event Action OpenInNewWindowRequested;
        public string SelectedId=>selectedId;
        public float Zoom=>zoom;
        public Vector2 Pan=>pan;
        public CombatBehaviorTree Tree=>tree;
        public CombatBehaviorTreeView()
        {
            name="敌人行为树图";style.flexGrow=1;style.minHeight=130;
            var tools=new VisualElement(){name="行为树工具栏"};tools.style.flexDirection=FlexDirection.Row;tools.style.flexWrap=Wrap.Wrap;Add(tools);
            tools.Add(new Button(()=>SetZoom(zoom/1.2f,viewport.contentRect.center)){text="缩小"});
            percent=new Label("100%");percent.style.minWidth=42;percent.style.unityTextAlign=TextAnchor.MiddleCenter;tools.Add(percent);
            tools.Add(new Button(()=>SetZoom(zoom*1.2f,viewport.contentRect.center)){text="放大"});
            tools.Add(new Button(FitAll){text="查看全貌",name="行为树查看全貌"});
            var find=new Button(){text="查找",name="行为树节点查找",tooltip="用中文名称、英文别名、节点类型或动作查找并定位"};
            find.clicked+=()=>UnityEditor.PopupWindow.Show(find.worldBound,new CombatGraphSearchPopup(SearchItems,id=>FocusNode(id)));tools.Add(find);
            tools.Add(new Button(Relayout){text="自动整理",name="行为树自动整理"});
            tools.Add(new Button(() => NewComment(selectedId, viewport.contentRect.center, true))
                { text="注释框", name="行为树添加注释", tooltip="选中节点后按 C 为该分支添加注释，未选中时在画布中央添加" });
            newWindow=new Button(()=>OpenInNewWindowRequested?.Invoke()){text="在新窗口中打开",name="行为树新窗口",tooltip="在独立窗口中放大和编辑当前行为树"};
            newWindow.SetEnabled(false);tools.Add(newWindow);
            viewport=new VisualElement(){name="行为树视口",focusable=true};viewport.style.flexGrow=1;viewport.style.overflow=Overflow.Hidden;
            viewport.style.backgroundColor=new Color(.065f,.08f,.105f);Add(viewport);
            canvas=new VisualElement(){name="行为树画布"};canvas.style.position=Position.Absolute;canvas.style.transformOrigin=new TransformOrigin(0,0);
            canvas.style.width=8000;canvas.style.height=8000;viewport.Add(canvas);canvas.generateVisualContent+=DrawEdges;
            edgeLabels=new VisualElement(){name="行为树执行顺序",pickingMode=PickingMode.Ignore};edgeLabels.style.position=Position.Absolute;
            empty = new VisualElement { name = "行为树空提示", pickingMode = PickingMode.Ignore };
            empty.style.position = Position.Absolute;
            empty.style.left = 16;
            empty.style.right = 16;
            empty.style.top = 20;
            emptyMessage = new Label { pickingMode = PickingMode.Ignore };
            emptyMessage.style.whiteSpace = WhiteSpace.Normal;
            empty.Add(emptyMessage);
            addRoot = new Button(() =>
            {
                if (!tree || tree.nodes?.Count > 0) return;
                AddNode(CombatBehaviorNodeKind.Selector, Vector2.zero);
                FitAll();
            }) { text = "添加 Selector 根节点", name = "行为树添加根节点" };
            addRoot.style.alignSelf = Align.FlexStart;
            empty.Add(addRoot);
            viewport.Add(empty);
            tooltip="同级节点按连线序号执行。从底部横条拖到空白处新建子节点，拖到已有节点直接连接。右键拖动画布平移，滚轮缩放。选中连线按 Delete 断开，按 C 添加注释框。";
            viewport.RegisterCallback<WheelEvent>(e=>{SetZoom(zoom*Mathf.Exp(-e.delta.y*.08f),e.localMousePosition);e.StopPropagation();});
            navigation=new CombatGraphNavigation(viewport,()=>pan,value=>{pan=value;ApplyTransform();},EndGesture,ShowContextMenu);
            viewport.RegisterCallback<PointerCancelEvent>(_=>EndGesture());
            viewport.RegisterCallback<PointerDownEvent>(SelectCanvasItem);
            viewport.RegisterCallback<KeyDownEvent>(CanvasKey);
            viewport.RegisterCallback<GeometryChangedEvent>(_=>{if(!string.IsNullOrEmpty(focusPending))FocusSelection();else if(fitPending)FitAll();});
            RegisterCallback<DetachFromPanelEvent>(_=>{navigation.Cancel();EndGesture();});
            SetupDecisionTools(tools);
            var legend=new Label("黄 运行　绿 成功　红 失败　蓝 冷却　橙 中断　右键添加修饰节点或服务　F 聚焦"){name="行为树状态图例"};legend.style.fontSize=10;legend.style.whiteSpace=WhiteSpace.Normal;Add(legend);
        }
        static readonly string[] NodeNames={"Selector","Sequence","Condition","Action","Wait","Set Blackboard","Buff","Follow",
            "随机选择 Random Selector","权重选择 Weighted Selector","概率选择 Probability Selector","随机顺序 Random Sequence","简单并行 Simple Parallel","并行 Parallel","轮询 Round Robin",
            "随机等待 Random Wait","转向 Face Target","停止移动 Stop Movement","远离 Move Away","横移 Strafe","保持距离 Maintain Distance",
            "移除 Buff","选择目标 Select Target","运算 Modify Blackboard","调用子树 Run Subtree"};
        static readonly string[] NodeSearchAliases={"优先选择 选择器","顺序执行 顺序器 序列","条件判断 条件","执行动作 动作","等待","设置黑板 黑板","施加 给予 增益 状态","追踪 跟随 追击 移动"};
        public static string KindName(CombatBehaviorNodeKind kind)=>(int)kind>=0&&(int)kind<NodeNames.Length?NodeNames[(int)kind]:"未知节点";
        internal static string KindSearchAliases(CombatBehaviorNodeKind kind)=>(int)kind>=0&&(int)kind<NodeSearchAliases.Length?NodeSearchAliases[(int)kind]:"";
        public static bool Composite(CombatBehaviorNodeKind kind)=>CombatBehaviorNode.Composite(kind);

        [MenuItem("Assets/Create/战斗编辑器/敌人与队伍/敌人行为树")]
        static void CreateTreeInProject()
        {
            ProjectWindowUtil.CreateAsset(CreateTree(), "新敌人行为树.asset");
        }

        internal static CombatBehaviorTree CreateTree()
        {
            var asset = ScriptableObject.CreateInstance<CombatBehaviorTree>();
            var root = CreateNode(CombatBehaviorNodeKind.Selector, Vector2.zero);
            asset.nodes.Add(root);
            asset.rootId = root.id;
            return asset;
        }

        static CombatBehaviorNode CreateNode(CombatBehaviorNodeKind kind, Vector2 position) =>
            new CombatBehaviorNode { displayName = KindName(kind), kind = kind, position = position };

        public void Bind(CombatBehaviorTree value,CombatActionSet actionSet,string selection=null)
        {
            navigation.Cancel();EndGesture();bool changed=tree!=value;tree=value;actions=actionSet;
            newWindow.SetEnabled(tree);
            selectedId=selection;
            selectedWire = default; selectedComment = null;
            if(changed){ResetViewState();fitPending=true;folded.Clear();focusPending=null;}
            folded.RemoveWhere(id=>Find(id)==null||!Composite(Find(id).kind));
            ExpandAncestors(selectedId);
            canvas.Clear();views.Clear();
            BuildComments();
            if(tree)foreach(var data in tree.nodes??new List<CombatBehaviorNode>())if(data!=null)BuildNode(data);
            canvas.Add(edgeLabels);RefreshVisibility();
            bool canAddRoot = tree && (tree.nodes?.Count ?? 0) == 0;
            emptyMessage.text = !tree ? "请在“敌人概要”中指定或创建行为树。" :
                canAddRoot ? CombatEnemyValidation.EmptyTreeMessage + "。" : "行为树中没有可显示的节点。";
            addRoot.style.display = canAddRoot ? DisplayStyle.Flex : DisplayStyle.None;
            empty.style.display = views.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshState();ApplyTransform();if(fitPending)schedule.Execute(FitAll);
        }
        public void SetRuntime(IReadOnlyDictionary<string,CombatBehaviorNodeState> states){runtime=states;RefreshState();}
        public void SelectNode(string id){SetSelectionWithoutNotify(id);Selected?.Invoke(id);}
        internal void SetSelectionWithoutNotify(string id){ClearCanvasSelection();selectedId=id;ExpandAncestors(id);RefreshVisibility();RefreshState();}
        IEnumerable<CombatGraphSearchItem> SearchItems()
        {
            var allActions=CombatConfigurationValidation.CollectActions(actions,new List<string>());
            foreach(var node in tree?.nodes??new List<CombatBehaviorNode>())if(node!=null)
            {
                var action=allActions.Find(item=>item!=null&&item.id==node.actionId);
                var details = node.kind == CombatBehaviorNodeKind.Buff || node.kind == CombatBehaviorNodeKind.Follow ? NodeSummary(node) : "";
                yield return new CombatGraphSearchItem(node.id,string.IsNullOrWhiteSpace(node.displayName)?KindName(node.kind):node.displayName,
                    node.aliases+" "+KindName(node.kind)+" "+KindSearchAliases(node.kind)+" "+node.kind+" "+node.id+" "+action?.displayName+" "+action?.aliases+" "+node.blackboardKey+" "+details);
            }
        }
        public IReadOnlyList<string> SearchNodes(string query)=>CombatGraphSearchPopup.Match(SearchItems(),query).Select(item=>item.Id).ToList();
        public bool FocusNode(string id)
        {if(Find(id)==null)return false;SelectNode(id);FocusSelection();return true;}
        public void FocusSelection()
        {
            var node=Find(selectedId);if(node==null){focusPending=null;return;}
            ExpandAncestors(selectedId);RefreshVisibility();
            var rect=viewport.contentRect;
            if(viewport.panel==null||!CombatValidation.Finite(rect.width)||!CombatValidation.Finite(rect.height)||rect.width<20||rect.height<20)
            {focusPending=selectedId;return;}
            focusPending=null;fitPending=false;zoom=Mathf.Clamp(zoom,.65f,1.25f);
            pan=rect.center-(SafePosition(node.position)+new Vector2(Width*.5f,CardHeight(node)*.5f))*zoom;ApplyTransform();
        }
        public bool IsNodeVisible(string id)=>Find(id)!=null&&!hiddenNodes.Contains(id);
        public bool IsSubtreeCollapsed(string id)=>folded.Contains(id);
        public bool SetSubtreeCollapsed(string id,bool collapse)
        {
            var node=Find(id);if(node==null||!Composite(node.kind))return false;
            bool changed=collapse?folded.Add(id):folded.Remove(id);if(!changed)return false;
            EndGesture();RefreshVisibility();
            if(!string.IsNullOrEmpty(selectedId)&&hiddenNodes.Contains(selectedId)){selectedId=id;RefreshState();Selected?.Invoke(id);}
            return true;
        }
        public void ExpandAllSubtrees(){folded.Clear();RefreshVisibility();}
        HashSet<string> Descendants(string id)
        {
            var result=new HashSet<string>();var seen=new HashSet<string>{id};var pending=new Stack<string>();
            foreach(var child in Find(id)?.children??new List<string>())if(!string.IsNullOrEmpty(child))pending.Push(child);
            while(pending.Count>0){var child=pending.Pop();if(!seen.Add(child))continue;var node=Find(child);if(node==null)continue;result.Add(child);
                foreach(var next in node.children??new List<string>())if(!string.IsNullOrEmpty(next))pending.Push(next);}
            return result;
        }
        void ExpandAncestors(string id)
        {
            if(string.IsNullOrEmpty(id))return;var seen=new HashSet<string>{id};var pending=new Queue<string>();pending.Enqueue(id);
            while(pending.Count>0){var child=pending.Dequeue();foreach(var parent in tree?.nodes??new List<CombatBehaviorNode>())
                if(parent!=null&&parent.children?.Contains(child)==true&&seen.Add(parent.id)){folded.Remove(parent.id);pending.Enqueue(parent.id);}}
        }
        void RefreshVisibility()
        {
            hiddenNodes.Clear();foreach(var id in folded)hiddenNodes.UnionWith(Descendants(id));
            if (selectedWire.parent != null && (folded.Contains(selectedWire.parent) ||
                hiddenNodes.Contains(selectedWire.parent) || hiddenNodes.Contains(selectedWire.child))) selectedWire = default;
            foreach(var item in views)
            {
                item.view.style.display=hiddenNodes.Contains(item.data.id)?DisplayStyle.None:DisplayStyle.Flex;
                bool collapse=folded.Contains(item.data.id);int count=Descendants(item.data.id).Count;
                item.view.Q<Label>("行为节点摘要").text=collapse?"已折叠 "+count+" 个节点":NodeSummary(item.data);
                var toggle=item.view.Q<Button>("行为子树折叠");if(toggle!=null){toggle.text=collapse?"＋":"－";toggle.tooltip=collapse?"展开子树（仅影响视图）":"折叠子树（仅影响视图）";toggle.SetEnabled(count>0);}
                var output=item.view.Q("行为输出端口");if(output!=null)output.style.display=collapse?DisplayStyle.None:DisplayStyle.Flex;
            }
            RefreshEdgeLabels();canvas.MarkDirtyRepaint();
        }
        Button FindView(VisualElement element)
        {while(element!=null&&element!=viewport){if(element is Button button&&views.Any(item=>item.view==button))return button;element=element.parent;}return null;}
        CombatBehaviorNode Find(string id)=>tree?.nodes?.Find(node=>node!=null&&node.id==id);
        Vector2 GraphPoint(Vector2 screen)=>(viewport.WorldToLocal(screen)-pan)/zoom;
        void AddNodeMenuItems(GenericMenu menu, string prefix, Vector2 position, string parentId = null)
        {
            var targetTree = tree;
            for (int i = 0; i < NodeNames.Length; i++)
            {
                var kind = (CombatBehaviorNodeKind)i;
                if (kind == CombatBehaviorNodeKind.Condition) continue;
                menu.AddItem(new GUIContent(prefix + Category(kind) + "/" + MenuName(kind)), false, () =>
                {
                    if (!targetTree || tree != targetTree) return;
                    if (parentId != null && (Find(parentId) is not CombatBehaviorNode parent || !Composite(parent.kind))) return;
                    AddNode(kind, position, parentId);
                });
            }
        }
        void ShowContextMenu(VisualElement target,Vector2 position)
        {
            var menu=new GenericMenu();
            var view=FindView(target);
            var data=view==null?null:Find(view.userData as string);
            if(data==null)
            {
                if (ShowCanvasMenu(menu, target, position)) return;
                if (clipboard.Count > 0) menu.AddItem(new GUIContent("粘贴节点"), false, () => PasteNodes((position-pan)/zoom));
                AddNodeMenuItems(menu, "添加节点/", (position - pan) / zoom);
                menu.AddItem(new GUIContent("添加注释框"), false, () => NewComment(null, position));
                menu.AddSeparator("");menu.AddItem(new GUIContent("自动整理"),false,Relayout);menu.AddItem(new GUIContent("查看全貌"),false,FitAll);
                if(folded.Count>0)menu.AddItem(new GUIContent("展开全部子树"),false,ExpandAllSubtrees);
            }
            else
            {
                string previousSelection=selectedId;
                SelectNode(data.id);
                if (target?.userData is CombatEnemyCondition attachment)
                {
                    AttachmentMenu(menu, data, attachment);
                    menu.ShowAsContext();
                    return;
                }
                AddDecisionMenu(menu, data);
                menu.AddItem(new GUIContent("设为根节点"),false,()=>SetRoot(data.id));
                if (Composite(data.kind)) AddNodeMenuItems(menu, "添加子节点/", data.position + new Vector2(0, CardHeight(data) + 75), data.id);
                menu.AddItem(new GUIContent("为此分支添加注释框"), false, () => NewComment(data.id, position));
                if(Composite(data.kind)&&Descendants(data.id).Count>0)menu.AddItem(new GUIContent(folded.Contains(data.id)?"展开子树":"折叠子树"),false,()=>SetSubtreeCollapsed(data.id,!folded.Contains(data.id)));
                if(!string.IsNullOrEmpty(previousSelection)&&previousSelection!=data.id)menu.AddItem(new GUIContent("连接为所选节点的子节点"),false,()=>Connect(previousSelection,data.id));
                menu.AddItem(new GUIContent("断开父节点连接"),false,()=>DetachNode(data.id));menu.AddSeparator("");
                menu.AddItem(new GUIContent("删除节点"),false,()=>DeleteNode(data.id));
            }
            menu.ShowAsContext();
        }
        void BuildNode(CombatBehaviorNode data)
        {
            var view=new Button(){name="行为节点-"+data.id,userData=data.id};view.style.position=Position.Absolute;
            // Keep the portion of the output handle below the button visible and pickable.
            view.style.overflow = Overflow.Visible;
            Vector2 position=SafePosition(data.position);view.style.left=position.x;view.style.top=position.y;view.style.width=Width;view.style.height=CardHeight(data);
            view.style.marginLeft=view.style.marginRight=view.style.marginTop=view.style.marginBottom=0;
            view.style.paddingLeft=view.style.paddingRight=9;view.style.paddingTop=6;view.style.borderLeftWidth=view.style.borderRightWidth=view.style.borderTopWidth=view.style.borderBottomWidth=2;
            BuildAttachments(view, data);
            var title=new Label((data.id==tree.rootId?"根 · ":"")+(string.IsNullOrEmpty(data.displayName)?KindName(data.kind):data.displayName)){name="行为节点名称",pickingMode=PickingMode.Ignore};
            title.style.unityFontStyleAndWeight=FontStyle.Bold;title.style.textOverflow=TextOverflow.Ellipsis;title.style.overflow=Overflow.Hidden;title.style.flexGrow=1;
            var header=new VisualElement();header.style.flexDirection=FlexDirection.Row;header.Add(title);view.Add(header);
            if(Composite(data.kind))
            {
                var fold=new Button(()=>SetSubtreeCollapsed(data.id,!folded.Contains(data.id))){name="行为子树折叠",text="－"};fold.AddToClassList("子树折叠控件");
                fold.style.width=21;fold.style.height=19;fold.style.marginLeft=3;fold.style.marginTop=0;header.Add(fold);
            }
            var description=new Label(NodeSummary(data)){name="行为节点摘要",pickingMode=PickingMode.Ignore};description.style.fontSize=10;description.style.textOverflow=TextOverflow.Ellipsis;description.style.overflow=Overflow.Hidden;view.Add(description);
            var state=new Label("未执行"){name="行为节点状态",pickingMode=PickingMode.Ignore};state.style.fontSize=10;view.Add(state);
            AddPort(view,data,false);if(Composite(data.kind))AddPort(view,data,true);
            view.RegisterCallback<PointerDownEvent>(e=>
            {
                if(e.button!=0||NodeControl(e.target as VisualElement))return;
                BeginMultiDrag(data, e.ctrlKey || e.commandKey);
                EndGesture();moving=data;capture=view;pointer=e.pointerId;down=GraphPoint(e.position);start=data.position;moved=false;
                view.Focus();view.CapturePointer(pointer);SelectNode(data.id);e.StopImmediatePropagation();
            },TrickleDown.TrickleDown);
            view.RegisterCallback<PointerMoveEvent>(e=>
            {
                if(capture!=view||moving!=data||pointer!=e.pointerId)return;
                var delta=GraphPoint(e.position)-down;if(!moved&&delta.sqrMagnitude*zoom*zoom<16)return;
                if(!moved){Undo.RecordObject(tree,"移动行为树节点");moved=true;}
                MoveSelection(delta);RefreshEdgeLabels();canvas.MarkDirtyRepaint();e.StopImmediatePropagation();
            },TrickleDown.TrickleDown);
            view.RegisterCallback<PointerUpEvent>(e=>
            {
                if(capture!=view||e.button!=0)return;
                bool changed=moved;if(changed)EditorUtility.SetDirty(tree);
                EndGesture();e.StopImmediatePropagation();
                if(changed){ SortParents(); RefreshEdgeLabels(); NotifyChanged(); }
            },TrickleDown.TrickleDown);
            view.RegisterCallback<PointerCaptureOutEvent>(_=>{if(capture==view)EndGesture();});
            views.Add((data,view));canvas.Add(view);
        }
        static bool NodeControl(VisualElement target)
        {while(target!=null){if(target.userData is CombatEnemyCondition||target.ClassListContains("行为树端口")||target.ClassListContains("子树折叠控件"))return true;if((target.name??"").StartsWith("行为节点-",StringComparison.Ordinal))break;target=target.parent;}return false;}
        string NodeSummary(CombatBehaviorNode node)
        {
            if(node.kind==CombatBehaviorNodeKind.Action)return "执行 · "+(CombatConfigurationValidation.CollectActions(actions,new List<string>()).Find(a=>a!=null&&a.id==node.actionId)?.displayName??"未指定动作");
            if(node.kind==CombatBehaviorNodeKind.Wait)return "等待 "+node.waitSeconds.ToString("0.##")+" 秒";
            if(node.kind==CombatBehaviorNodeKind.Condition)return "全部条件满足 · "+(node.conditions?.Count??0)+" 项";
            if(node.kind==CombatBehaviorNodeKind.SetBlackboard)return "设置 · "+node.blackboardKey;
            if(node.kind==CombatBehaviorNodeKind.Buff)return "自身 · "+(actions?.abilityLibrary?.FindEffect(node.effectId)?.displayName??"未指定 Buff")+" ×"+node.buffStacks;
            if(node.kind==CombatBehaviorNodeKind.Follow)
                return ((uint)node.followTarget < CombatEnemyGUI.FollowTargets.Length ? CombatEnemyGUI.FollowTargets[(int)node.followTarget] : "未知目标")
                    + " · " + node.stopDistance.ToString("0.##") + " 米";
            if (!node.IsComposite) return KindName(node.kind);
            return KindName(node.kind)+" · "+(node.children?.Count??0)+" 个子节点";
        }
        void AddPort(Button view,CombatBehaviorNode node,bool output)
        {
            var port=new VisualElement(){name=output?"行为输出端口":"行为输入端口"};port.AddToClassList("行为树端口");
            port.style.position = Position.Absolute;
            port.style.borderTopLeftRadius = port.style.borderTopRightRadius = port.style.borderBottomLeftRadius = port.style.borderBottomRightRadius = 7;
            port.tooltip=output?"拖到空白处选择并新建子节点，拖到已有节点直接连接。执行顺序可在右侧调整。":"父节点连接入口";view.Add(port);
            var teal = new Color(.35f, .73f, .77f);
            if (!output)
            {
                port.style.left = port.style.right = (Width - 4 - 14) * .5f;
                port.style.top = -7;
                port.style.height = 14;
                port.style.backgroundColor = teal;
                return;
            }

            // The whole lower strip starts a connection. Only its grip is drawn at rest.
            port.style.left = port.style.right = 10;
            port.style.bottom = -14;
            port.style.height = 30;
            port.style.alignItems = Align.Center;
            port.style.justifyContent = Justify.Center;
            var grip = new VisualElement { pickingMode = PickingMode.Ignore };
            grip.style.width = 108;
            grip.style.height = 10;
            grip.style.borderTopLeftRadius = grip.style.borderTopRightRadius = grip.style.borderBottomLeftRadius = grip.style.borderBottomRightRadius = 5;
            grip.style.backgroundColor = teal;
            port.Add(grip);
            port.RegisterCallback<PointerEnterEvent>(_ =>
            {
                port.style.backgroundColor = new Color(.27f, .8f, .84f, .23f);
                grip.style.backgroundColor = new Color(.52f, .96f, 1f);
            });
            port.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                port.style.backgroundColor = Color.clear;
                grip.style.backgroundColor = teal;
            });
            port.RegisterCallback<PointerDownEvent>(e=>
            {
                if (e.button != 0) return;
                EndGesture();
                connecting = node.id;
                capture = port;
                pointer = e.pointerId;
                down = e.position;
                edgeEnd = GraphPoint(down);
                viewport.Focus();
                port.CapturePointer(pointer);
                e.StopImmediatePropagation();
            });
            port.RegisterCallback<PointerMoveEvent>(e=>{if(capture!=port||pointer!=e.pointerId)return;edgeEnd=GraphPoint(e.position);canvas.MarkDirtyRepaint();e.StopImmediatePropagation();});
            port.RegisterCallback<PointerUpEvent>(FinishConnection);
            port.RegisterCallback<PointerCaptureOutEvent>(_=>{if(capture==port)EndGesture();});
        }
        void FinishConnection(PointerUpEvent e)
        {
            if (capture != e.currentTarget || pointer != e.pointerId || e.button != 0) return;
            string source = connecting;
            Vector2 position = e.position;
            bool dragged = (position - down).sqrMagnitude >= 16 && !capture.worldBound.Contains(position);
            EndGesture();
            e.StopImmediatePropagation();
            if (!dragged || !viewport.worldBound.Contains(position)) return;

            // Pointer capture routes the release to the source even when another node is under the cursor.
            var target = viewport.panel.Pick(position);
            var destination = FindView(target);
            if (destination != null)
            {
                Connect(source, destination.userData as string);
                return;
            }
            if (target != canvas && target != viewport) return;

            var topLeft = GraphPoint(position) - new Vector2(Width * .5f, 0);
            ShowPicker(position, topLeft, source);
        }
        void EndGesture()
        {
            var old = capture;
            int id = pointer;
            capture = null; pointer = -1; connecting = null; moving = null;
            cancelCommentDrag?.Invoke();
            cancelCommentDrag = null;
            if (old != null && id >= 0 && old.HasPointerCapture(id)) old.ReleasePointer(id);
            canvas?.MarkDirtyRepaint();
        }
        void RefreshState()
        {
            foreach(var item in views)
            {
                Color border=item.data.id==selectedId || multi.Contains(item.data.id)?new Color(.4f,.72f,1):new Color(.25f,.3f,.36f);string state="未执行",reason="";
                if(runtime!=null&&runtime.TryGetValue(item.data.id??"",out var value))
                {
                    state=StateName(value.Status);reason=value.Reason??"";
                    if (value.Status == CombatBehaviorNodeStatus.Running) border = new Color(1,.79f,.27f);
                    else if (value.Status == CombatBehaviorNodeStatus.Success) border = new Color(.26f,.84f,.52f);
                    else if (value.Status == CombatBehaviorNodeStatus.Failure) border = new Color(.95f,.32f,.31f);
                    else if (value.Status == CombatBehaviorNodeStatus.Paused || reason.Contains("中断")) border = new Color(1,.52f,.22f);
                    if (reason.Contains("冷却")) border = new Color(.25f,.55f,1);
                }
                item.view.style.backgroundColor=item.data.id==tree.rootId ? new Color(.25f,.29f,.34f) :
                    item.data.IsComposite ? new Color(.085f,.17f,.28f) : new Color(.21f,.14f,.29f);
                RefreshAttachments(item.view,item.data);
                item.view.style.opacity = item.data.disabled ? .45f : 1;
                if (item.data.disabled) state = "已禁用";
                if (BreakAt(item.data.id) != CombatBreakpoint.None) state = "● 断点  " + state;
                item.view.style.borderLeftColor=item.view.style.borderRightColor=item.view.style.borderTopColor=item.view.style.borderBottomColor=border;
                item.view.Q<Label>("行为节点状态").text=state;item.view.tooltip=KindName(item.data.kind)+"\n"+item.data.aliases+(string.IsNullOrEmpty(reason)?"":"\n"+reason);
            }
            canvas.MarkDirtyRepaint();
        }
        public static string StateName(CombatBehaviorNodeStatus value)
        {switch(value){case CombatBehaviorNodeStatus.Running:return "运行中";case CombatBehaviorNodeStatus.Success:return "成功";case CombatBehaviorNodeStatus.Failure:return "失败";case CombatBehaviorNodeStatus.Paused:return "暂停";default:return "未执行";}}
        void DrawEdges(MeshGenerationContext context)
        {
            if(!tree)return;var painter=context.painter2D;painter.lineWidth=2;
            foreach(var node in tree.nodes??new List<CombatBehaviorNode>())
            {
                if(node==null||!IsNodeVisible(node.id)||folded.Contains(node.id))continue;var children=node.children??new List<string>();
                for(int i=0;i<children.Count;i++)
                {
                    var child=Find(children[i]);if(child==null||!IsNodeVisible(child.id))continue;
                    Vector2 a=SafePosition(node.position)+new Vector2(Width*.5f,CardHeight(node)),b=SafePosition(child.position)+new Vector2(Width*.5f,0);
                    bool highlight = selectedWire == (node.id, child.id, i);
                    painter.lineWidth = highlight ? 4 : 2;
                    painter.strokeColor=highlight ? WireColor : node.id==selectedId?new Color(.35f,.8f,.77f):new Color(.4f,.46f,.54f);
                    bool active = runtime != null && runtime.TryGetValue(child.id, out var childState) && childState.Status == CombatBehaviorNodeStatus.Running;
                    if (active && !highlight) { painter.strokeColor = new Color(1,.79f,.27f); painter.lineWidth=3; }
                    Line(painter,a,b);
                    if (active) DrawFlow(painter,a,b);
                }
            }
            if(!string.IsNullOrEmpty(connecting)&&Find(connecting)!=null){painter.lineWidth=2;painter.strokeColor=new Color(.35f,.9f,.8f);Line(painter,SafePosition(Find(connecting).position)+new Vector2(Width*.5f,CardHeight(Find(connecting))),edgeEnd);}
        }
        static Vector2 WireTangent(Vector2 a, Vector2 b) => Vector2.up * Mathf.Max(45, Mathf.Abs(b.y - a.y) * .5f);
        static void Line(Painter2D painter,Vector2 a,Vector2 b)
        {var tangent=WireTangent(a,b);painter.BeginPath();painter.MoveTo(a);painter.BezierCurveTo(a+tangent,b-tangent,b);painter.Stroke();}
        static Vector2 SafePosition(Vector2 value)=>CombatValidation.Finite(value.x)&&CombatValidation.Finite(value.y)?value:Vector2.zero;
        void RefreshEdgeLabels()
        {
            edgeLabels.Clear();if(!tree)return;
            foreach(var node in tree.nodes??new List<CombatBehaviorNode>())
            {
                if(node==null||!IsNodeVisible(node.id)||folded.Contains(node.id))continue;var children=node.children??new List<string>();
                for(int i=0;i<children.Count;i++)
                {
                    var child=Find(children[i]);if(child==null||!IsNodeVisible(child.id))continue;
                    Vector2 midpoint=(SafePosition(node.position)+new Vector2(Width*.5f,CardHeight(node))+SafePosition(child.position)+new Vector2(Width*.5f,0))*.5f;
                    var label=new Label(EdgeText(node,child,i)){name="行为连线序号-"+node.id+"-"+i,pickingMode=PickingMode.Ignore};
                    label.style.position=Position.Absolute;float width = label.text.Length > 2 ? 76 : 20;
                    label.style.left=midpoint.x-width/2;label.style.top=midpoint.y-8;label.style.width=width;
                    label.style.backgroundColor=new Color(.08f,.1f,.13f);label.style.color=selectedWire==(node.id,child.id,i)?WireColor:new Color(.82f,.88f,.95f);label.style.unityTextAlign=TextAnchor.MiddleCenter;label.style.fontSize=10;edgeLabels.Add(label);
                }
            }
        }
        public void SetZoom(float value,Vector2 anchor)
        {value=Mathf.Clamp(value,.15f,2.5f);var point=(anchor-pan)/zoom;pan=anchor-point*value;zoom=value;ApplyTransform();}
        void ApplyTransform(){canvas.style.translate=new Translate(pan.x,pan.y);canvas.style.scale=new Scale(new Vector3(zoom,zoom,1));percent.text=Mathf.RoundToInt(zoom*100)+"%";}
        public void FitAll()
        {
            if(!string.IsNullOrEmpty(focusPending)){FocusSelection();return;}
            if(viewport.contentRect.width<20||viewport.contentRect.height<20){fitPending=true;return;}fitPending=false;
            var min=new Vector2(float.PositiveInfinity,float.PositiveInfinity);var max=new Vector2(float.NegativeInfinity,float.NegativeInfinity);
            foreach(var item in views){if(!IsNodeVisible(item.data.id))continue;var p=SafePosition(item.data.position);min=Vector2.Min(min,p);max=Vector2.Max(max,p+new Vector2(Width,CardHeight(item.data)));}
            foreach (var item in commentViews)
            {
                min = Vector2.Min(min, item.Key.bounds.min);
                max = Vector2.Max(max, item.Key.bounds.max);
            }
            if(float.IsPositiveInfinity(min.x))return;
            zoom=Mathf.Clamp(Mathf.Min((viewport.contentRect.width-48)/(max.x-min.x),(viewport.contentRect.height-48)/(max.y-min.y)),.15f,1.25f);
            pan=viewport.contentRect.center-(min+max)*.5f*zoom;ApplyTransform();
        }
        public CombatBehaviorNode AddNode(CombatBehaviorNodeKind kind,Vector2 position,string parentId=null)
        {
            if(!tree)return null;Undo.RecordObject(tree,"添加行为树节点");tree.nodes??=new List<CombatBehaviorNode>();
            var node=CreateNode(kind,position);
            if(tree.nodes.Count==0||string.IsNullOrEmpty(tree.rootId))tree.rootId=node.id;
            tree.nodes.Add(node);
            var parent=Find(parentId);if(parent!=null&&Composite(parent.kind)){parent.children??=new List<string>();parent.children.Add(node.id); SortChildren(parent);}
            selectedId=node.id;Commit();Selected?.Invoke(node.id);return node;
        }
        public bool Connect(string parentId,string childId)
        {
            var parent=Find(parentId);var child=Find(childId);
            if(parent==null||child==null||parent==child||!Composite(parent.kind)||childId==tree.rootId)return false;
            if(tree.nodes.Any(node=>node?.children?.Contains(childId)==true))return false;
            var visited=new HashSet<string>();var pending=new Stack<string>();pending.Push(childId);
            while(pending.Count>0){string id=pending.Pop();if(id==parentId)return false;if(!visited.Add(id))continue;foreach(string descendant in Find(id)?.children??new List<string>())pending.Push(descendant);}
            Undo.RecordObject(tree,"连接行为树节点");parent.children??=new List<string>();parent.children.Add(childId);SortChildren(parent);Commit();return true;
        }
        public void DeleteNode(string id)
        {
            if(!tree||Find(id)==null)return;Undo.RecordObject(tree,"删除行为树节点");tree.nodes.RemoveAll(node=>node!=null&&node.id==id);
            foreach(var node in tree.nodes)node?.children?.RemoveAll(child=>child==id);if(tree.rootId==id)tree.rootId="";selectedId=null;Commit();Selected?.Invoke(null);
        }
        public void SetRoot(string id)
        {if(!tree||Find(id)==null)return;Undo.RecordObject(tree,"设置行为树根节点");foreach(var node in tree.nodes)node?.children?.RemoveAll(child=>child==id);tree.rootId=id;Commit();}
        public void DetachNode(string id)
        {if(!tree)return;Undo.RecordObject(tree,"断开行为树父节点");foreach(var node in tree.nodes??new List<CombatBehaviorNode>())node?.children?.RemoveAll(child=>child==id);Commit();}
        public void MoveChild(string parentId,int index,int direction)
        {var node=Find(parentId);int target=index+direction;if(node?.children==null||index<0||index>=node.children.Count||target<0||target>=node.children.Count)return;Undo.RecordObject(tree,"调整行为树执行顺序");var id=node.children[index];node.children.RemoveAt(index);node.children.Insert(target,id);Commit();}
        public void Relayout()
        {
            if(!tree)return;Undo.RecordObject(tree,"整理行为树节点");var seen=new HashSet<string>();var levels=new Dictionary<int,List<CombatBehaviorNode>>();
            void Visit(CombatBehaviorNode first,int depth)
            {
                var queue=new Queue<(CombatBehaviorNode node,int depth)>();if(first!=null)queue.Enqueue((first,depth));
                while(queue.Count>0){var item=queue.Dequeue();var node=item.node;if(node==null||!seen.Add(node.id??""))continue;
                    if(!levels.ContainsKey(item.depth))levels[item.depth]=new List<CombatBehaviorNode>();levels[item.depth].Add(node);
                    foreach(var id in node.children??new List<string>()){var child=Find(id);if(child!=null)queue.Enqueue((child,item.depth+1));}}
            }
            Visit(Find(tree.rootId),0);int orphan=(levels.Count==0?0:levels.Keys.Max()+1);foreach(var node in tree.nodes??new List<CombatBehaviorNode>())Visit(node,orphan);
            float y=0;
            foreach(var level in levels.OrderBy(pair => pair.Key))
            {
                for(int i=0;i<level.Value.Count;i++)
                    level.Value[i].position=new Vector2((i-(level.Value.Count-1)*.5f)*(Width+54),y);
                y += level.Value.Max(CardHeight)+95;
            }
            Commit();FitAll();
        }
        void Commit(){EditorUtility.SetDirty(tree);Bind(tree,actions,selectedId);NotifyChanged();}
        void NotifyChanged()
        {
            var changedTree=tree;
            Changed?.Invoke();CombatGraphChanges.Publish(changedTree,this);
        }
    }
}
