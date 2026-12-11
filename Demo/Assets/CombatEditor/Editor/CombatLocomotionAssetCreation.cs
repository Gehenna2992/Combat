using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    static class CombatLocomotionAssetCreation
    {
        [MenuItem("Assets/Create/战斗编辑器/移动与脚步/移动状态绑定")]
        static void Create()
        {
            var profile = ScriptableObject.CreateInstance<CombatLocomotionProfile>();
            ProjectWindowUtil.CreateAsset(profile, "移动状态绑定.asset");
        }
    }
}
