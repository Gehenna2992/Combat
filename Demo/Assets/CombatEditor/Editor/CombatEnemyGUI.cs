using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    internal static class CombatEnemyGUI
    {
        static readonly string[] Conditions={"始终成立","距离","相对朝向角度","生命比例","动作资源","动作可用","持有标签","Blackboard 数值","最近命中结果"};
        static readonly string[] NodeKinds=System.Enum.GetValues(typeof(CombatBehaviorNodeKind)).Cast<CombatBehaviorNodeKind>().Select(CombatBehaviorTreeView.KindName).ToArray();
        static readonly string[] Comparisons={"等于","不等于","大于","大于等于","小于","小于等于"};
        static void Field(SerializedProperty parent,string name,string label)
        {var field=parent.FindPropertyRelative(name);if(field!=null)EditorGUILayout.PropertyField(field,new GUIContent(label),false);}
        static void Field(SerializedObject parent,string name,string label)
        {var field=parent.FindProperty(name);if(field!=null)EditorGUILayout.PropertyField(field,new GUIContent(label),false);}
        static void Enum(SerializedProperty field,string label,string[] names)
        {if(field==null)return;int current=field.enumValueIndex;field.enumValueIndex=EditorGUILayout.Popup(label,current,names);}
        public static void DrawDefinition(SerializedObject serialized)
        {
            Field(serialized,"displayName","中文名称");Field(serialized,"aliases","英文标识／搜索别名");
            Section("战斗内容",()=>
            {
                Field(serialized,"actionSet","敌人动作集");Field(serialized,"behaviorTree","行为树");
                EditorGUILayout.LabelField("动作的攻击、Buff、防御和反馈均在动作时间轴配置；行为树只决定何时执行哪个动作。动作集为共享资产，需单独调整时创建独立副本。",EditorStyles.wordWrappedMiniLabel);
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
                        Enum(item.FindPropertyRelative("kind"),"变量类型",new[]{"数值","开关"});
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
        public static void DrawNode(SerializedProperty node,CombatActionSet actions,CombatBehaviorTree tree,CombatBehaviorTreeView graph)
        {
            Field(node,"displayName","中文名称");Field(node,"aliases","英文标识／搜索别名");
            Enum(node.FindPropertyRelative("kind"),"节点类型",NodeKinds);
            var kind=(CombatBehaviorNodeKind)node.FindPropertyRelative("kind").enumValueIndex;
            if(kind==CombatBehaviorNodeKind.Action)
                Section("动作执行",()=>
                {
                    DrawAction(node.FindPropertyRelative("actionId"),"执行动作",actions);
                    ChineseInspector.Draw(node.FindPropertyRelative("targetModuleId"),actions);
                    Field(node,"blendSeconds","姿态混合（秒）");Field(node,"waitForCompletion","等待动作完成");
                    EditorGUILayout.LabelField("动作请求遵守启动条件、冷却、资源和打断窗口；失败原因显示在节点和执行记录中。",EditorStyles.wordWrappedMiniLabel);
                });
            else if(kind==CombatBehaviorNodeKind.Wait)Section("等待时间",()=>Field(node,"waitSeconds","等待（秒）"));
            else if(kind==CombatBehaviorNodeKind.SetBlackboard)
                Section("修改 Blackboard",()=>
                {DrawBlackboardReference(node.FindPropertyRelative("blackboardKey"),"Blackboard 变量",tree);Field(node,"blackboardValue","设为数值（开关为 0／1）");});
            if(CombatBehaviorTreeView.Composite(kind)||node.FindPropertyRelative("children").arraySize>0)
                Section("子节点顺序",()=>
                {
                    EditorGUILayout.LabelField(!CombatBehaviorTreeView.Composite(kind)?"此节点类型不支持子节点，请断开遗留连接。":kind==CombatBehaviorNodeKind.Selector?"每次决策按顺序尝试，首个成功或正在运行的分支优先。":"按顺序执行，记住正在执行的步骤；全部成功才成功，遇到失败立即停止。",EditorStyles.wordWrappedMiniLabel);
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
                    if(children.arraySize==0)EditorGUILayout.LabelField("从节点下方端口拖到子节点，或右键添加子节点。",EditorStyles.wordWrappedMiniLabel);
                });
            Section(kind==CombatBehaviorNodeKind.Condition?"判断条件（全部满足）":"节点前置条件（全部满足）",()=>DrawConditions(node.FindPropertyRelative("conditions"),actions,tree));
            if(kind==CombatBehaviorNodeKind.Sequence||kind==CombatBehaviorNodeKind.Action)
                EditorGUILayout.LabelField("前置条件在本轮开始时判断；执行过程不会因费用、冷却变化反复重启。",EditorStyles.wordWrappedMiniLabel);
        }
        static void Move(SerializedProperty children,int index,int direction)=>children.MoveArrayElement(index,index+direction);
        static void DrawConditions(SerializedProperty conditions,CombatActionSet actions,CombatBehaviorTree tree)
        {
            for(int i=0;i<conditions.arraySize;i++)
            {
                var item=conditions.GetArrayElementAtIndex(i);
                using(new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using(new EditorGUILayout.HorizontalScope())
                    {EditorGUILayout.LabelField("条件 "+(i+1),EditorStyles.miniBoldLabel);if(GUILayout.Button("移除",GUILayout.Width(45))){conditions.DeleteArrayElementAtIndex(i);break;}}
                    Enum(item.FindPropertyRelative("kind"),"判断内容",Conditions);
                    int kind=item.FindPropertyRelative("kind").enumValueIndex;
                    if(kind==0)continue;
                    if(kind==2||kind==3||kind==4||kind==6)Enum(item.FindPropertyRelative("subject"),"判断对象",new[]{"敌人自身","当前目标"});
                    if(kind==2)EditorGUILayout.LabelField("判断对象的正前方为 0°，背后为 180°。",EditorStyles.wordWrappedMiniLabel);
                    if(kind==5)DrawAction(item.FindPropertyRelative("actionId"),"检查动作",actions);
                    else if(kind==6)DrawTag(item.FindPropertyRelative("key"),actions);
                    else if(kind==7)DrawBlackboardReference(item.FindPropertyRelative("key"),"Blackboard 变量",tree);
                    else if(kind==8)
                    {Enum(item.FindPropertyRelative("outcome"),"命中结果",new[]{"普通命中","格挡","弹反","闪避","完美闪避","破防"});Field(item,"maxAge","结果有效期（秒）");}
                    if(kind==5)ChineseInspector.Draw(item.FindPropertyRelative("targetModuleId"),actions);
                    if(kind==1||kind==2||kind==3||kind==4||kind==7)
                    {
                        Enum(item.FindPropertyRelative("comparison"),"比较方式",Comparisons);
                        Field(item,"value",kind==1?"比较距离（米）":kind==2?"比较角度（度）":kind==3?"比较比例（0～1）":"比较数值");
                    }
                    Field(item,"expected","期望满足（关闭则取反）");
                }
            }
            if(GUILayout.Button("添加条件 ▾"))
            {
                conditions.serializedObject.ApplyModifiedProperties();var owner=conditions.serializedObject.targetObject;string path=conditions.propertyPath;
                string nodePath=path.Substring(0,path.LastIndexOf('.'));string nodeId=conditions.serializedObject.FindProperty(nodePath)?.FindPropertyRelative("id")?.stringValue;
                var menu=new GenericMenu();for(int i=0;i<Conditions.Length;i++)
                {
                    int kind=i;menu.AddItem(new GUIContent(Conditions[i]),false,()=>
                    {
                        if(!owner)return;var serialized=new SerializedObject(owner);serialized.Update();
                        if(serialized.FindProperty(nodePath)?.FindPropertyRelative("id")?.stringValue!=nodeId)return;
                        var list=serialized.FindProperty(path);int index=list.arraySize;list.InsertArrayElementAtIndex(index);var condition=list.GetArrayElementAtIndex(index);
                        condition.FindPropertyRelative("kind").enumValueIndex=kind;condition.FindPropertyRelative("subject").enumValueIndex=0;
                        condition.FindPropertyRelative("comparison").enumValueIndex=3;condition.FindPropertyRelative("value").floatValue=kind==1?2:0;
                        condition.FindPropertyRelative("expected").boolValue=true;condition.FindPropertyRelative("key").stringValue="";
                        condition.FindPropertyRelative("actionId").stringValue="";condition.FindPropertyRelative("targetModuleId").stringValue="";
                        condition.FindPropertyRelative("outcome").enumValueIndex=0;condition.FindPropertyRelative("maxAge").floatValue=1;
                        serialized.ApplyModifiedProperties();EditorUtility.SetDirty(owner);ChineseInspector.NotifyReferenceChanged(owner);
                    });
                }
                menu.ShowAsContext();
            }
        }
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
