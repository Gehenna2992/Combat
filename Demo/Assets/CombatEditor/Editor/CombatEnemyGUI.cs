using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    internal static partial class CombatEnemyGUI
    {
        static readonly string[] NodeKinds=System.Enum.GetValues(typeof(CombatBehaviorNodeKind)).Cast<CombatBehaviorNodeKind>().Select(CombatBehaviorTreeView.KindName).ToArray();
        static readonly string[] Comparisons={"等于","不等于","大于","大于等于","小于","小于等于"};
        internal static readonly string[] FollowTargets = { "当前目标", "距离最近的玩家", "生命比例最低的玩家" };
        static void Field(SerializedProperty parent,string name,string label)
        {var field=parent.FindPropertyRelative(name);if(field!=null)EditorGUILayout.PropertyField(field,new GUIContent(label),false);}
        static void Field(SerializedObject parent,string name,string label)
        {var field=parent.FindProperty(name);if(field!=null)EditorGUILayout.PropertyField(field,new GUIContent(label),false);}
        static void Enum(SerializedProperty field,string label,string[] names)
        {if(field==null)return;int current=field.enumValueIndex;EditorGUI.BeginChangeCheck();int next=EditorGUILayout.Popup(label,current,names);if(EditorGUI.EndChangeCheck())field.enumValueIndex=next;}
        public static void DrawDefinition(SerializedObject serialized)
        {
            Field(serialized,"displayName","中文名称");Field(serialized,"aliases","英文标识／搜索别名");
            Section("战斗内容",()=>
            {
                Field(serialized,"actionSet","敌人动作集");Field(serialized,"behaviorTree","行为树");
                EditorGUILayout.LabelField("行为树决定动作和自身 Buff。动作集为共享资产，需单独调整时创建独立副本。",EditorStyles.wordWrappedMiniLabel);
            });
            Section("战斗移动", () =>
            {
                Field(serialized, "autoFollowPlayer", "自动追踪玩家");
                if (!serialized.FindProperty("autoFollowPlayer").boolValue)
                {
                    EditorGUILayout.LabelField("只在执行 Follow 节点时追踪。", EditorStyles.wordWrappedMiniLabel);
                    return;
                }
                Field(serialized, "autoFollowStopDistance", "停止距离（米）");
                Field(serialized, "autoFollowFallbackSpeed", "备用速度（米/秒）");
                EditorGUILayout.LabelField("启动 AI 后自动接近当前目标，未指定时选择最近的玩家。Wait 期间仍会追踪，执行动作时暂停。Follow 节点可临时接管。", EditorStyles.wordWrappedMiniLabel);
                var actions = serialized.FindProperty("actionSet").objectReferenceValue as CombatActionSet;
                bool configured = actions && actions.locomotionProfile && actions.locomotionProfile.control?.enabled == true;
                EditorGUILayout.LabelField(configured ? "动画和速度由移动衔接控制，仅在控制器不可用时使用备用速度。" :
                    "未启用移动衔接，敌人会按备用速度直线移动。要播放行走动画，请在移动衔接中配置 Idle 和 Walk。", EditorStyles.wordWrappedMiniLabel);
            });
            Section("角色初始数值",()=>{Field(serialized,"initialHealth","初始生命值");Field(serialized,"initialResource","初始动作资源");});
        }
        public static void DrawTree(SerializedObject serialized,CombatActionSet actions)
        {
            Field(serialized,"displayName","行为树名称");Field(serialized,"aliases","英文标识／搜索别名");
            var tree=serialized.targetObject as CombatBehaviorTree;
            var labels=new List<string>{"未设置"};var ids=new List<string>{""};var search=new List<string>{"none"};
            foreach(var node in tree.nodes??new List<CombatBehaviorNode>())if(node!=null&&!ids.Contains(node.id))
            {labels.Add(node.displayName+"（"+CombatBehaviorTreeView.KindName(node.kind)+"）");ids.Add(node.id);search.Add(node.displayName+" "+node.aliases+" "+node.id+" "+CombatBehaviorTreeView.KindName(node.kind)+" "+CombatBehaviorTreeView.KindSearchAliases(node.kind));}
            ChineseInspector.DrawReferencePopup(serialized.FindProperty("rootId"),"根节点",labels,ids,search);
            Section("Blackboard 初始值",()=>
            {
                var entries=serialized.FindProperty("blackboard");
                for(int i=0;i<entries.arraySize;i++)
                {
                    var item=entries.GetArrayElementAtIndex(i);
                    using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        using(new EditorGUILayout.HorizontalScope())
                        {EditorGUILayout.LabelField("变量 "+(i+1),EditorStyles.miniBoldLabel);if(GUILayout.Button("移除",GUILayout.Width(45))){entries.DeleteArrayElementAtIndex(i);break;}}
                        Field(item,"displayName","中文名称");Field(item,"aliases","搜索别名");Field(item,"key","变量标识");
                        Enum(item.FindPropertyRelative("kind"),"变量类型",new[]{"数值","开关","整数"});
                        var value=item.FindPropertyRelative("initialValue");
                        if(item.FindPropertyRelative("kind").enumValueIndex==1)value.floatValue=EditorGUILayout.Toggle("初始状态",value.floatValue!=0)?1:0;
                        else EditorGUILayout.PropertyField(value,new GUIContent("初始值"));
                    }
                }
                if(GUILayout.Button("添加 Blackboard 变量"))
                {
                    int index=entries.arraySize;entries.InsertArrayElementAtIndex(index);var item=entries.GetArrayElementAtIndex(index);
                    item.FindPropertyRelative("key").stringValue="变量_"+Guid.NewGuid().ToString("N").Substring(0,6);item.FindPropertyRelative("displayName").stringValue="新变量";
                    item.FindPropertyRelative("aliases").stringValue="";item.FindPropertyRelative("kind").enumValueIndex=0;item.FindPropertyRelative("initialValue").floatValue=0;
                }
                EditorGUILayout.LabelField("这里是资产默认值；试打时修改的 Blackboard 数值只作用于当前模拟。",EditorStyles.wordWrappedMiniLabel);
            });
        }
        public static void DrawNode(SerializedProperty node,CombatActionSet actions,CombatBehaviorTree tree,CombatBehaviorTreeView graph,
            Action<string> onField = null)
        {
            void NodeField(string name, string label)
            {
                Field(node, name, label);
                onField?.Invoke(name);
            }
            Field(node,"displayName","中文名称");Field(node,"aliases","英文标识／搜索别名");
            var type = node.FindPropertyRelative("kind");
            var choices = Enumerable.Range(0, NodeKinds.Length).Where(i => i != (int)CombatBehaviorNodeKind.Condition || i == type.intValue).ToArray();
            EditorGUI.BeginChangeCheck();
            int nextType = EditorGUILayout.IntPopup("节点类型", type.intValue, choices.Select(i => NodeKinds[i]).ToArray(), choices);
            if (EditorGUI.EndChangeCheck()) type.intValue = nextType;
            onField?.Invoke(nameof(CombatBehaviorNode.kind));
            var kind=(CombatBehaviorNodeKind)node.FindPropertyRelative("kind").enumValueIndex;
            DrawExtra(node, tree, actions, kind, NodeField, onField);
            if(kind==CombatBehaviorNodeKind.Action)
                Section("动作执行",()=>
                {
                    DrawAction(node.FindPropertyRelative("actionId"),"执行动作",actions);
                    onField?.Invoke(nameof(CombatBehaviorNode.actionId));
                    ChineseInspector.Draw(node.FindPropertyRelative("targetModuleId"),actions);
                    onField?.Invoke(nameof(CombatBehaviorNode.targetModuleId));
                    NodeField("blendSeconds","姿态混合（秒）");NodeField("waitForCompletion","等待动作完成");
                    EditorGUILayout.LabelField("动作请求遵守启动条件、冷却、资源和打断窗口。若希望靠近后才出招，请添加距离修饰节点。",EditorStyles.wordWrappedMiniLabel);
                });
            else if(kind==CombatBehaviorNodeKind.Wait)Section("等待时间",()=>NodeField("waitSeconds","等待（秒）"));
            else if (kind == CombatBehaviorNodeKind.Buff)
                Section("给予敌人自身 Buff", () =>
                {
                    var library = actions ? actions.abilityLibrary : null;
                    var id = node.FindPropertyRelative("effectId");
                    CombatAbilityGUI.DrawEffectReference(id, library);
                    onField?.Invoke(nameof(CombatBehaviorNode.effectId));
                    var effect = library ? library.FindEffect(id.stringValue) : null;
                    var stacks = node.FindPropertyRelative("buffStacks");
                    var duration = node.FindPropertyRelative("buffDuration");
                    if (!library) EditorGUILayout.HelpBox("请先为敌人动作集绑定技能与 Buff 库。", MessageType.Warning);
                    bool instant = effect?.durationMode == CombatEffectDurationMode.Instant;
                    int maximum = instant ? 1 : effect?.maxStacks ?? int.MaxValue;
                    // Invalid values stay visible until the author explicitly edits them.
                    if (effect == null || stacks.intValue < 1 || stacks.intValue > maximum)
                        NodeField("buffStacks", "给予层数");
                    else if (maximum == 1)
                        EditorGUILayout.LabelField("给予层数", "1（单层 Buff）");
                    else
                    {
                        EditorGUI.BeginChangeCheck();
                        int next = EditorGUILayout.IntSlider("给予层数", stacks.intValue, 1, maximum);
                        if (EditorGUI.EndChangeCheck()) stacks.intValue = next;
                        onField?.Invoke(nameof(CombatBehaviorNode.buffStacks));
                    }
                    if (!instant || duration.floatValue != 0) NodeField("buffDuration", "持续时间（秒）");
                    EditorGUILayout.LabelField(instant ? "瞬时 Buff 仅允许 1 层，持续时间应为 0。" :
                        "填 0 沿用 Buff 的持续时间。重复施加遵循 Buff 的叠层规则。", EditorStyles.wordWrappedMiniLabel);
                });
            else if (kind == CombatBehaviorNodeKind.Follow)
                Section("追踪目标", () =>
                {
                    Enum(node.FindPropertyRelative("followTarget"), "目标选择", FollowTargets);onField?.Invoke(nameof(CombatBehaviorNode.followTarget));
                    NodeField("stopDistance", "停止距离（米）");
                    NodeField("followTimeout", "追踪超时（秒）");
                    NodeField("fallbackSpeed", "备用速度（米/秒）");
                    bool configured = actions && actions.locomotionProfile && actions.locomotionProfile.control?.enabled == true;
                    EditorGUILayout.LabelField(configured ? "Follow 提供移动输入，速度和动画由敌人的移动衔接控制。到达后停止输入，移动控制器不可用时采用备用速度。" :
                        "未启用移动衔接，将按备用速度直线移动。要播放行走动画，在“移动衔接”关联敌人动作集，展开“快速建立移动流程”选择待机和走路循环即可。", EditorStyles.wordWrappedMiniLabel);
                    EditorGUILayout.LabelField("执行期间优先于自动追踪。到达水平停止距离后成功，超时后失败，填 0 不限时。选中的玩家会成为后续动作的当前目标。", EditorStyles.wordWrappedMiniLabel);
                });
            else if(kind==CombatBehaviorNodeKind.SetBlackboard)
                Section("修改 Blackboard",()=>
                {DrawBlackboardReference(node.FindPropertyRelative("blackboardKey"),"Blackboard 变量",tree);onField?.Invoke(nameof(CombatBehaviorNode.blackboardKey));NodeField("blackboardValue","设为数值（开关为 0／1）");});
            if(CombatBehaviorTreeView.Composite(kind)||node.FindPropertyRelative("children").arraySize>0)
                Section("子节点顺序",()=>
                {
                    EditorGUILayout.LabelField(CompositeHint(kind), EditorStyles.wordWrappedMiniLabel);
                    NodeField("lockOrder", "锁定顺序（拖动不排序）");
                    onField?.Invoke(nameof(CombatBehaviorNode.children));
                    var children=node.FindPropertyRelative("children");
                    for(int i=0;i<children.arraySize;i++)
                    {
                        var child=children.GetArrayElementAtIndex(i);string label=tree.nodes?.Find(item=>item!=null&&item.id==child.stringValue)?.displayName??"引用失效："+child.stringValue;
                        using(new EditorGUILayout.HorizontalScope())
                        {
                            EditorGUILayout.LabelField((i+1)+". "+label);
                            using(new EditorGUI.DisabledScope(i==0))if(GUILayout.Button("↑",GUILayout.Width(24)))Move(children,i,-1);
                            using(new EditorGUI.DisabledScope(i==children.arraySize-1))if(GUILayout.Button("↓",GUILayout.Width(24)))Move(children,i,1);
                            if(GUILayout.Button("断开",GUILayout.Width(43))){children.DeleteArrayElementAtIndex(i);break;}
                        }
                    }
                    if(children.arraySize==0)
                    {
                        if (kind == CombatBehaviorNodeKind.Selector && tree.nodes.Count == 1 && tree.rootId == node.FindPropertyRelative("id").stringValue)
                            EditorGUILayout.LabelField("只保留根节点即可测试“敌人概要 → 战斗移动”中的自动追踪。", EditorStyles.wordWrappedMiniLabel);
                        EditorGUILayout.LabelField("从下方端口拖到空白处新建子节点，或拖到已有节点直接连接。",EditorStyles.wordWrappedMiniLabel);
                    }
                });
            DrawAttachments(node, actions, tree, graph, onField);
        }
        static void Move(SerializedProperty children,int index,int direction)=>children.MoveArrayElement(index,index+direction);
        static void DrawAction(SerializedProperty property,string label,CombatActionSet actions)
        {
            var labels=new List<string>{"未指定"};var ids=new List<string>{""};var search=new List<string>{"none"};
            foreach(var action in CombatConfigurationValidation.CollectActions(actions,new List<string>()).Where(a=>a!=null))if(!ids.Contains(action.id))
            {labels.Add(action.displayName+"（"+action.module+"）");ids.Add(action.id);search.Add(action.displayName+" "+action.aliases+" "+action.module+" "+action.id);}
            ChineseInspector.DrawReferencePopup(property,label,labels,ids,search);
        }
        static void DrawBlackboardReference(SerializedProperty property,string label,CombatBehaviorTree tree)
        {
            var labels=new List<string>{"未指定"};var ids=new List<string>{""};var search=new List<string>{"none"};
            foreach(var entry in tree.blackboard??new List<CombatBlackboardEntry>())if(entry!=null&&!ids.Contains(entry.key))
            {labels.Add(string.IsNullOrEmpty(entry.displayName)?entry.key:entry.displayName);ids.Add(entry.key);search.Add(entry.key+" "+entry.displayName+" "+entry.aliases);}
            ChineseInspector.DrawReferencePopup(property,label,labels,ids,search);
        }
        static void DrawTag(SerializedProperty property,CombatActionSet actions)
        {
            var labels=new List<string>{"未指定"};var ids=new List<string>{""};var search=new List<string>{"none"};
            foreach(var effect in actions?.abilityLibrary?.effects??new List<CombatEffectDefinition>())
                foreach(var tag in effect?.grantedTags??new List<string>())if(!string.IsNullOrWhiteSpace(tag)&&!ids.Contains(tag))
                {labels.Add(tag+"（"+effect.displayName+"）");ids.Add(tag);search.Add(tag+" "+effect.displayName+" "+effect.aliases);}
            // Tags may also be provided by external game logic.
            EditorGUILayout.PropertyField(property,new GUIContent("标签标识"));
            ChineseInspector.DrawReferencePopup(property,"查找已有标签",labels,ids,search);
        }
        static void Section(string title,Action draw)
        {
            EditorGUILayout.Space(4);using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {EditorGUILayout.LabelField(title,EditorStyles.boldLabel);using(new CombatInspectorIndentScope())draw();}
        }
    }
}
