using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [Serializable]
    public sealed class CombatPreInput
    {
        // When disabled, input is accepted from the execution window start.
        public bool enabled;
        public float seconds = .2f;
        public float Start(float executionStart) => enabled ? Mathf.Max(0, executionStart - seconds) : executionStart;
        public CombatPreInput Copy() => (CombatPreInput)MemberwiseClone();
        public static void Validate(CombatPreInput value, List<string> errors, string name)
        {
            if (value?.enabled == true && (!CombatValidation.Finite(value.seconds) || value.seconds < 0))
                errors.Add(name + "预输入提前接收时间必须是有限非负数");
        }
    }
}
