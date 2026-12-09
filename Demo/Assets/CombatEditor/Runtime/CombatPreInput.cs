using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [Serializable]
    public sealed class CombatPreInput
    {
        // Existing assets without this field keep the original input buffer in game seconds.
        public bool enabled;
        public float seconds = .2f;
        public float Start(float executionStart) => Mathf.Max(0, executionStart - seconds);
        public CombatPreInput Copy() => (CombatPreInput)MemberwiseClone();
        public static void Validate(CombatPreInput value, List<string> errors, string name)
        {
            if (value?.enabled == true && (!CombatValidation.Finite(value.seconds) || value.seconds < 0))
                errors.Add(name + "预输入提前接收时间必须是有限非负数");
        }
    }
}
