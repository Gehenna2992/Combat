using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using K = CombatEditor.CombatEnemyConditionKind;
using N = CombatEditor.CombatBehaviorNodeKind;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatBehaviorTreeView
    {
        readonly HashSet<string> collapsedCards = new(), multi = new();
        readonly Dictionary<CombatBehaviorNode, Vector2> dragOrigins = new();
        static readonly List<CombatBehaviorNode> clipboard = new();
        static CombatEnemyCondition copiedAttachment;
        static readonly List<N> recent = new();
        int inspected = -1;
        string inspectedOwner;
        CombatEnemyBrain brain;
        internal CombatEnemyBrain ObservedBrain => brain;
        CombatEnemyActor observedActor;
        CombatEnemyDefinition observedDefinition;
        readonly List<CombatEnemyActor> candidates = new();
        IMGUIContainer debugPanel;
        Vector2 debugScroll;
        VisualElement selectionBox;
        int boxPointer = -1;
        Vector2 boxOrigin;

        float CardHeight(CombatBehaviorNode n) => Height + 26 * (collapsedCards.Contains(n.id) ? 1 : n.conditions?.Count ?? 0);
        internal int AttachmentIndex(string id) => id == inspectedOwner ? inspected : -1;
        internal void InspectAttachment(string id, int index)
        {
            inspectedOwner = id; inspected = index;
            SelectNode(id);
        }
        internal void RevealField(string id, string field)
        {
            var parts = field?.Split('.');
            if (parts?.Length >= 2 && parts[0] == "conditions" && int.TryParse(parts[1], out int index))
            {
                if (collapsedCards.Remove(id)) Bind(tree,actions,id);
                InspectAttachment(id,index);
            }
            else inspected = -1;
        }

        void ResetViewState()
        {
            multi.Clear(); collapsedCards.Clear(); inspected = -1; inspectedOwner = null;
            observedActor = null; observedDefinition = null; candidates.Clear();
            brain = null;
            runtime = null;
            debugPanel?.MarkDirtyRepaint();
        }

        static string MenuName(N kind) => kind <= N.Follow ? KindSearchAliases(kind).Split(' ')[0] + "  " + KindName(kind) : KindName(kind);
        static string Category(N kind) => Composite(kind) ? "组合节点" :
            kind == N.Follow || kind >= N.FaceTarget && kind <= N.MaintainDistance ? "移动任务" :
            kind == N.SetBlackboard || kind == N.ModifyBlackboard ? "黑板任务" : "行为任务";

        void ShowPicker(Vector2 screen, Vector2 position, string parent)
        {
            var owner = tree;
            var kinds = Enum.GetValues(typeof(N)).Cast<N>().Where(k => k != N.Condition).ToList();
            IEnumerable<CombatGraphSearchItem> Items() => recent.Concat(kinds).Distinct().Select(k =>
                new CombatGraphSearchItem(k.ToString(), (recent.Contains(k) ? "最近使用" : Category(k)) + "  /  " + MenuName(k), KindSearchAliases(k)+" "+k));
            UnityEditor.PopupWindow.Show(new Rect(screen,Vector2.zero), new CombatGraphSearchPopup(Items, id =>
            {
                if (!tree || tree != owner || Find(parent)?.IsComposite != true || !Enum.TryParse(id,out N kind)) return;
                recent.Remove(kind); recent.Insert(0,kind);
                if (recent.Count > 4) recent.RemoveAt(4);
                AddNode(kind,position,parent);
            }, "添加子节点"));
        }

        void Edit(CombatBehaviorNode node, string name, Action edit)
        {
            if (!tree || Find(node.id) != node) return;
            Undo.RecordObject(tree,name);
            edit(); selectedId = node.id; Commit(); Selected?.Invoke(selectedId);
        }

        internal void AddAttachment(CombatBehaviorNode node, K kind, CombatEnemyCondition copy = null)
        {
            var c = copy?.Copy() ?? new CombatEnemyCondition { kind = kind };
            if (copy == null)
            {
                if (c.IsService) c.seconds = .25f;
                if (kind == K.HealthRatio || kind == K.UpdatePhase) c.value = .3f;
                if (kind == K.HasBuff || kind == K.CombatTime) { c.value = 1; c.comparison = CombatAttributeComparison.GreaterOrEqual; }
                if (kind == K.Distance || kind == K.HealthRatio) c.observer = CombatObserverAbort.LowerPriority;
            }
            Edit(node,"添加修饰节点或服务",() =>
            {
                node.conditions ??= new List<CombatEnemyCondition>();
                inspectedOwner = node.id; inspected = node.conditions.Count;
                node.conditions.Add(c); collapsedCards.Remove(node.id);
            });
        }

        internal void ShowAttachments(CombatBehaviorNode node)
        {
            var menu = new GenericMenu();
            AddAttachmentItems(menu,node);
            menu.ShowAsContext();
        }

        void AddAttachmentItems(GenericMenu menu, CombatBehaviorNode n)
        {
            foreach (K k in Enum.GetValues(typeof(K)))
            {
                string group = k >= K.UpdateTarget ? "添加服务节点/" : "添加修饰节点/" + (k <= K.CombatTime ? "条件判断/" :
                    k == K.Interval || k == K.TimeLimit ? "时间控制/" : k == K.Probability ? "概率控制/" : "执行控制/");
                menu.AddItem(new GUIContent(group + CombatEnemyGUI.AttachmentName(k)), false, () => AddAttachment(n,k));
            }
            if (copiedAttachment != null) menu.AddItem(new GUIContent("粘贴修饰节点或服务"),false,()=>AddAttachment(n,copiedAttachment.kind,copiedAttachment));
        }

        void AttachmentMenu(GenericMenu menu, CombatBehaviorNode node, CombatEnemyCondition c)
        {
            menu.AddItem(new GUIContent("编辑参数"),false,()=>InspectAttachment(node.id,node.conditions.IndexOf(c)));
            menu.AddItem(new GUIContent(c.disabled ? "启用" : "禁用"),false,()=>Edit(node,"切换启用",()=>c.disabled=!c.disabled));
            menu.AddItem(new GUIContent("复制"),false,()=>copiedAttachment=c.Copy());
            menu.AddItem(new GUIContent("移除"),false,()=>Edit(node,"移除修饰节点",()=>{ node.conditions.Remove(c); inspected=-1; }));
            menu.AddSeparator("");
            AddAttachmentItems(menu,node);
        }

        void AddDecisionMenu(GenericMenu menu, CombatBehaviorNode n)
        {
            AddAttachmentItems(menu,n);
            if (n.conditions?.Count > 0)
                menu.AddItem(new GUIContent(collapsedCards.Contains(n.id) ? "展开修饰区域" : "折叠修饰区域"),false,() =>
                {
                    if (!collapsedCards.Remove(n.id)) collapsedCards.Add(n.id);
                    Bind(tree,actions,n.id);
                });
            menu.AddSeparator("");
            menu.AddItem(new GUIContent(n.disabled ? "启用节点" : "禁用节点"),false,()=>Edit(n,"切换行为节点",()=>n.disabled=!n.disabled));
            menu.AddItem(new GUIContent("复制节点"),false,()=>CopyNodes(false));
            menu.AddItem(new GUIContent("复制整个分支"),false,()=>CopyNodes(true));
            menu.AddItem(new GUIContent("保存分支为子树…"),false,()=>SaveBranch(n));
            foreach (CombatBreakpoint bp in Enum.GetValues(typeof(CombatBreakpoint)))
            {
                string text = new[]{"清除断点","进入节点","执行成功","执行失败","条件变化"}[(int)bp];
                menu.AddItem(new GUIContent("Play 断点/"+text),BreakAt(n.id)==bp,() =>
                {
                    BehaviorBreakpoints.Set(tree,n.id,bp); RefreshState();
                });
            }
            menu.AddSeparator("");
        }

        void BuildAttachments(Button card, CombatBehaviorNode n)
        {
            if (n.conditions == null || n.conditions.Count == 0) return;
            if (collapsedCards.Contains(n.id))
            {
                var expand = new Button(()=> { collapsedCards.Remove(n.id); Bind(tree,actions,n.id); }) { text = "展开修饰与服务 · " + n.conditions.Count };
                expand.AddToClassList("子树折叠控件"); expand.style.height=22; card.Add(expand); return;
            }
            foreach (var c in n.conditions)
            {
                if (c == null) continue;
                var row = new Label(CombatEnemyGUI.AttachmentSummary(c,actions)) { userData=c, name="附加项-"+n.conditions.IndexOf(c) };
                row.style.height=24; row.style.flexShrink=0; row.style.marginBottom=2;
                row.style.marginLeft=row.style.marginRight=0; row.style.paddingLeft=5;
                row.style.fontSize=11; row.style.unityTextAlign=TextAnchor.MiddleLeft;
                row.style.whiteSpace=WhiteSpace.NoWrap; row.style.textOverflow=TextOverflow.Ellipsis; row.style.overflow=Overflow.Hidden;
                row.style.color=new Color(.9f,.98f,1);
                row.style.borderLeftWidth=3;
                row.style.backgroundColor=c.IsService ? new Color(.12f,.34f,.23f) : new Color(.055f,.29f,.36f);
                row.style.opacity=c.disabled ? .48f : 1;
                row.RegisterCallback<PointerDownEvent>(e =>
                {
                    if(e.button!=0)return;
                    card.Focus(); row.CapturePointer(e.pointerId);
                    InspectAttachment(n.id,n.conditions.IndexOf(c));
                    e.StopImmediatePropagation();
                });
                row.RegisterCallback<PointerUpEvent>(e =>
                {
                    if(!row.HasPointerCapture(e.pointerId))return;
                    row.ReleasePointer(e.pointerId);e.StopImmediatePropagation();
                    var other = row.panel?.Pick(e.position)?.userData as CombatEnemyCondition;
                    int index=n.conditions.IndexOf(other);
                    if(other==null || index<0 || other==c)return;
                    Edit(n,"调整修饰顺序",()=>{n.conditions.Remove(c);n.conditions.Insert(index,c);inspected=index;});
                });
                card.Add(row);
            }
        }

        void RefreshAttachments(Button card,CombatBehaviorNode n)
        {
            if(n.conditions==null || collapsedCards.Contains(n.id))return;
            for(int i=0;i<n.conditions.Count;i++)
            {
                var row=card.Q<Label>("附加项-"+i);
                if(row==null)continue;
                string summary=CombatEnemyGUI.AttachmentSummary(n.conditions[i],actions);
                string live=brain?.AttachmentState(n.id,i);
                row.text=string.IsNullOrEmpty(live)?summary:live+"  ·  "+summary;
                row.tooltip=row.text+"\n点击编辑，拖动排序，右键管理";
                row.style.borderLeftColor=n.id==selectedId && AttachmentIndex(n.id)==i ? Color.white :
                    live?.StartsWith("冷却")==true ? new Color(.2f,.6f,1) : live?.StartsWith("未通过")==true ? new Color(1,.38f,.3f) : new Color(.26f,.81f,.7f);
            }
        }

        static string EdgeText(CombatBehaviorNode parent, CombatBehaviorNode child, int i) => parent.kind switch
        {
            N.WeightedSelector => "权重 " + child.weight.ToString("0.##"),
            N.ProbabilitySelector => child.chance.ToString("0.#%"),
            N.SimpleParallel => i == 0 ? "主任务" : "后台",
            _ => (i+1).ToString()
        };

        static void DrawFlow(Painter2D painter,Vector2 a,Vector2 b)
        {
            float t=(float)(EditorApplication.timeSinceStartup%1), u=1-t;
            var tangent=WireTangent(a,b);
            var p=a*(u*u*u)+(a+tangent)*(3*u*u*t)+(b-tangent)*(3*t*t*u)+b*(t*t*t);
            painter.fillColor=new Color(1,.9f,.52f); painter.BeginPath(); painter.Arc(p,4,0,360); painter.Fill();
        }

        void SortChildren(CombatBehaviorNode n)
        {
            if(n.lockOrder || !n.IsComposite || n.children==null)return;
            n.children=n.children.OrderBy(id=>Find(id)?.position.x ?? float.MaxValue).ToList();
        }
        void SortParents()
        {
            foreach(var n in tree.nodes)
                if(n?.children?.Any(multi.Contains)==true)SortChildren(n);
        }

        void BeginMultiDrag(CombatBehaviorNode n,bool add)
        {
            if(!add && !multi.Contains(n.id))multi.Clear();
            multi.Add(n.id);dragOrigins.Clear();
            foreach(var entry in views)if(multi.Contains(entry.data.id))dragOrigins[entry.data]=entry.data.position;
        }
        void MoveSelection(Vector2 delta)
        {
            foreach(var entry in views)
                if(dragOrigins.TryGetValue(entry.data,out var origin))
                {
                    entry.data.position=origin+delta;
                    entry.view.style.left=entry.data.position.x;entry.view.style.top=entry.data.position.y;
                }
        }

        void BeginBox(PointerDownEvent e)
        {
            if(!tree)return;
            boxPointer=e.pointerId; boxOrigin=viewport.WorldToLocal(e.position);
            viewport.CapturePointer(boxPointer);
            selectionBox=new VisualElement {pickingMode=PickingMode.Ignore};
            selectionBox.style.position=Position.Absolute;
            selectionBox.style.backgroundColor=new Color(.25f,.65f,1,.18f);
            viewport.Add(selectionBox);
        }
        void UpdateBox(PointerMoveEvent e)
        {
            if(boxPointer!=e.pointerId || selectionBox==null)return;
            var end=viewport.WorldToLocal(e.position);
            Vector2 min=Vector2.Min(boxOrigin,end), size=Vector2.Max(boxOrigin,end)-min;
            selectionBox.style.left=min.x;selectionBox.style.top=min.y;
            selectionBox.style.width=size.x;selectionBox.style.height=size.y;
            var rect=new Rect((min-pan)/zoom,size/zoom);
            multi.Clear();
            foreach(var entry in views)
                if(IsNodeVisible(entry.data.id) && rect.Overlaps(new Rect(entry.data.position,new Vector2(Width,CardHeight(entry.data)))))multi.Add(entry.data.id);
            RefreshState();
        }
        void EndBox()
        {
            if(boxPointer<0)return;
            int id=boxPointer;boxPointer=-1;selectionBox?.RemoveFromHierarchy();selectionBox=null;
            if(viewport.HasPointerCapture(id))viewport.ReleasePointer(id);
            if(multi.Count>0)SelectNode(multi.First());
        }

        void CopyNodes(bool branch)
        {
            if(!tree || Find(selectedId)==null)return;
            var ids=branch ? Descendants(selectedId) : multi.Contains(selectedId) ? new HashSet<string>(multi) : new HashSet<string>();
            ids.Add(selectedId);
            clipboard.Clear();
            foreach(var n in tree.nodes.Where(n=>n!=null && ids.Contains(n.id)).OrderBy(n=>n.id==selectedId?0:1))
            {
                var clone=n.Copy(); clone.children?.RemoveAll(id=>!ids.Contains(id));
                clipboard.Add(clone);
            }
        }
        void SaveBranch(CombatBehaviorNode n)
        {
            string path=EditorUtility.SaveFilePanelInProject("保存分支为行为子树",n.displayName,"asset","新建行为树资产");
            if(string.IsNullOrEmpty(path))return;
            CopyNodes(true);
            var asset=ScriptableObject.CreateInstance<CombatBehaviorTree>();
            asset.displayName=n.displayName; asset.rootId=n.id;
            asset.nodes=clipboard.ConvertAll(item=>item.Copy());
            asset.blackboard=tree.blackboard.ConvertAll(key=>key.Copy());
            AssetDatabase.CreateAsset(asset,AssetDatabase.GenerateUniqueAssetPath(path));
            Undo.RegisterCreatedObjectUndo(asset,"保存行为子树");
            EditorGUIUtility.PingObject(asset);
        }

        void Duplicate()
        {
            if(Find(selectedId)==null)return;
            CopyNodes(false); PasteNodes(Find(selectedId).position+new Vector2(Width+30,30));
        }

        void PasteNodes(Vector2 position)
        {
            if(!tree || clipboard.Count==0)return;
            Undo.RecordObject(tree,"粘贴行为树节点");
            var ids=clipboard.ToDictionary(n=>n.id,n=>Guid.NewGuid().ToString("N"));
            multi.Clear();
            foreach(var source in clipboard)
            {
                var n=source.Copy();n.id=ids[source.id];n.position+=position-clipboard[0].position;
                n.children=n.children.ConvertAll(id=>ids[id]);tree.nodes.Add(n);multi.Add(n.id);
            }
            selectedId=ids[clipboard[0].id];
            if(tree.nodes.Count==clipboard.Count)tree.rootId=selectedId;
            Commit();Selected?.Invoke(selectedId);
        }

        CombatBreakpoint BreakAt(string id) => BehaviorBreakpoints.Read(tree,id);
        internal void SetBrain(CombatEnemyBrain next)
        {
            brain=next;
            SetRuntime(brain?.NodeStates);
            debugPanel?.MarkDirtyRepaint();
        }
        internal void ObservePlay() => Observe(CombatSimulationHost.Active, null, null);

        internal void Observe(CombatSimulationHost host, CombatEnemyDefinition definition, CombatEnemyBrain preview)
        {
            observedDefinition = definition;
            candidates.Clear();
            if (host && tree)
                foreach (var actor in host.Enemies)
                    if (actor && actor.TryGetComponent<CombatEnemyActor>(out var driver) && driver.Brain != null &&
                        driver.definition?.behaviorTree == tree && (!definition || driver.definition == definition))
                        candidates.Add(driver);
            if (!observedActor || !candidates.Contains(observedActor)) observedActor = candidates.FirstOrDefault();
            var next = observedActor ? observedActor.Brain : host ? null : preview;
            if (next != null || brain != null) SetBrain(next);
        }

        void OnBreakpoint(CombatEnemyBrain sender, CombatBehaviorTree asset, string id)
        {
            if (asset != tree) return;
            Observe(CombatSimulationHost.Active, observedDefinition, null);
            var match = candidates.Find(actor => actor.Brain == sender);
            if (!match) return;
            observedActor = match;
            SetBrain(sender);
            FocusNode(id);
        }
        void SetupDecisionTools(VisualElement tools)
        {
            RegisterCallback<AttachToPanelEvent>(_ => BehaviorBreakpoints.Hit += OnBreakpoint);
            RegisterCallback<DetachFromPanelEvent>(_ => BehaviorBreakpoints.Hit -= OnBreakpoint);
            viewport.RegisterCallback<PointerMoveEvent>(UpdateBox);
            viewport.RegisterCallback<PointerUpEvent>(e=>{if(boxPointer==e.pointerId)EndBox();});
            viewport.RegisterCallback<PointerCaptureOutEvent>(e=>{if(boxPointer==e.pointerId)EndBox();});
            debugPanel=new IMGUIContainer(DrawBlackboard){name="行为树实时黑板"};
            debugPanel.style.position=Position.Absolute;debugPanel.style.right=6;debugPanel.style.top=6;
            debugPanel.style.width=275;debugPanel.style.height=225;debugPanel.style.backgroundColor=new Color(.09f,.105f,.14f,.97f);
            debugPanel.style.display=DisplayStyle.None;
            debugPanel.RegisterCallback<WheelEvent>(e=>e.StopPropagation());
            viewport.Add(debugPanel);
            tools.Add(new Button(()=>debugPanel.style.display=debugPanel.style.display.value==DisplayStyle.None?DisplayStyle.Flex:DisplayStyle.None){text="实时黑板"});
            tools.Add(new Button(()=>CombatSimulationSession.SetPaused(!EditorApplication.isPaused)){text="暂停 / 继续",tooltip="控制当前 Play 模拟"});
            tools.Add(new Button(CombatSimulationSession.Step){text="单步",tooltip="推进 Play 模拟一帧"});
        }

        void DrawBlackboard()
        {
            EditorGUILayout.LabelField("实时黑板 · 仅当前实例",EditorStyles.boldLabel);
            if(brain==null || !tree){EditorGUILayout.HelpBox("启动敌人试打或 Play 模拟后查看。",MessageType.Info);return;}
            if (observedActor && candidates.Count > 0)
            {
                var names = candidates.Select(actor => actor ? actor.name : "已移除").ToArray();
                int index = EditorGUILayout.Popup(candidates.IndexOf(observedActor), names);
                if (index >= 0 && index < candidates.Count && candidates[index] && observedActor != candidates[index])
                {
                    observedActor = candidates[index];
                    SetBrain(observedActor.Brain);
                }
            }
            using var scroll=new EditorGUILayout.ScrollViewScope(debugScroll);
            debugScroll=scroll.scrollPosition;
            EditorGUILayout.LabelField(brain.LastReason,EditorStyles.wordWrappedMiniLabel);
            if (tree.blackboard == null || tree.blackboard.Count == 0)
                EditorGUILayout.LabelField("当前行为树未定义黑板变量。",EditorStyles.wordWrappedMiniLabel);
            if (tree.blackboard == null) return;
            float width=EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth=130;
            try
            {
                foreach(var entry in tree.blackboard)
                {
                    if(entry==null || !brain.Blackboard.TryGet(entry.key,out float value))continue;
                    EditorGUI.BeginChangeCheck();
                    float next=entry.kind switch
                    {
                        CombatBlackboardValueKind.Boolean => EditorGUILayout.Toggle(entry.displayName,value!=0)?1:0,
                        CombatBlackboardValueKind.Integer => EditorGUILayout.DelayedIntField(entry.displayName,(int)value),
                        _ => EditorGUILayout.DelayedFloatField(entry.displayName,value)
                    };
                    if(EditorGUI.EndChangeCheck())brain.SetBlackboard(entry.key,next);
                }
            }
            finally{EditorGUIUtility.labelWidth=width;}
        }
    }

    [InitializeOnLoad]
    internal static class BehaviorBreakpoints
    {
        static BehaviorBreakpoints() => CombatEnemyBrain.EditorDecision += OnDecision;
        static string Key(CombatBehaviorTree t,string id) => "Combat.Break."+t.GetInstanceID()+"."+id;
        internal static CombatBreakpoint Read(CombatBehaviorTree tree,string id) =>
            tree ? (CombatBreakpoint)SessionState.GetInt(Key(tree,id),0) : CombatBreakpoint.None;
        internal static void Set(CombatBehaviorTree tree,string id,CombatBreakpoint value) =>
            SessionState.SetInt(Key(tree,id),(int)value);
        internal static event Action<CombatEnemyBrain, CombatBehaviorTree, string> Hit;
        static void OnDecision(CombatEnemyBrain sender,CombatBehaviorTree tree,string id,CombatBreakpoint point)
        {
            if(!EditorApplication.isPlaying || !CombatSimulationSession.IsActive || EditorApplication.isPaused || Read(tree,id)!=point)return;
            CombatSimulationSession.SetPaused(true);
            EditorApplication.delayCall += () =>
            {
                if (tree && EditorApplication.isPaused && CombatSimulationSession.IsActive) Hit?.Invoke(sender,tree,id);
            };
            Debug.Log("行为树断点 · "+tree.displayName+" / "+tree.nodes?.Find(n=>n?.id==id)?.displayName+" / "+point,tree);
        }
    }
}
