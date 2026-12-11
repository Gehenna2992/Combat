using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [CreateAssetMenu(menuName = "战斗编辑器/移动与脚步/脚步集", fileName = "新脚步集")]
    public sealed class CombatFootstepSet : ScriptableObject
    {
        [HideInInspector] public List<CombatFootstepProfile> entries = new List<CombatFootstepProfile>();

        public bool Contains(CombatFootstepProfile entry) => entry && entries?.Contains(entry) == true;
    }
}
