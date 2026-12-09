using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    [CustomEditor(typeof(CombatReactionProfile))]
    public sealed class CombatReactionProfileInspector : Editor
    {
        CombatActionSet actionSet;
        void OnEnable()
        {
            actionSet=null;var profile=target as CombatReactionProfile;if(!profile)return;
            foreach(string guid in AssetDatabase.FindAssets("t:CombatActionSet"))
            {
                var candidate=AssetDatabase.LoadAssetAtPath<CombatActionSet>(AssetDatabase.GUIDToAssetPath(guid));
                if(!candidate||candidate.reactionProfile!=profile)continue;
                if(actionSet){actionSet=null;return;}
                actionSet=candidate;
            }
        }
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            actionSet=EditorGUILayout.ObjectField(new GUIContent("引用动作集","用于按动作中文名称及英文别名选择响应动作"),actionSet,typeof(CombatActionSet),false) as CombatActionSet;
            CombatReactionProfileGUI.Draw(serializedObject,actionSet);
            if(serializedObject.ApplyModifiedProperties())ChineseInspector.NotifyReferenceChanged(target);
            if(actionSet)
            {
                var errors=CombatValidation.Validate(actionSet);
                foreach(var error in errors.Where(text=>text.StartsWith(((CombatReactionProfile)target).displayName+"：")))
                    EditorGUILayout.HelpBox(error,MessageType.Error);
            }
        }
    }
}
