using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace CombatEditor
{
    public enum CombatInputDirection
    {
        Any, Neutral, Forward, Backward, Left, Right,
        ForwardLeft, ForwardRight, BackwardLeft, BackwardRight
    }

    [Serializable]
    public sealed class CombatInputBinding
    {
        public string key = "attack";
        public string displayName = "攻击";
        public string aliases = "attack";
        public string controlPath = "<Mouse>/leftButton";
        public CombatInputBinding Copy() => (CombatInputBinding)MemberwiseClone();
    }

    [Serializable]
    public sealed class CombatDirectionBinding
    {
        public bool useKeyboard = true;
        public bool useVector = true;
        public string vectorPath = "<Gamepad>/leftStick";
        public string forwardPath = "<Keyboard>/w";
        public string backwardPath = "<Keyboard>/s";
        public string leftPath = "<Keyboard>/a";
        public string rightPath = "<Keyboard>/d";
        public float deadzone = .2f;
        public CombatDirectionBinding Copy() => (CombatDirectionBinding)MemberwiseClone();
    }

    [CreateAssetMenu(menuName = "战斗编辑器/战斗配置/输入配置", fileName = "新输入配置")]
    public sealed class CombatInputProfile : ScriptableObject
    {
        public string displayName = "新输入配置";
        public string aliases = "input profile";
        public float tapLimit = .25f;
        public float holdThreshold = .35f;
        public float defaultBufferSeconds = .2f;
        public float historySeconds = 10f;
        public List<CombatInputBinding> bindings = new List<CombatInputBinding>
        {
            new CombatInputBinding(),
            new CombatInputBinding { key = "guard", displayName = "格挡", aliases = "guard block", controlPath = "<Mouse>/rightButton" },
            new CombatInputBinding { key = "dodge", displayName = "闪避", aliases = "dodge evade", controlPath = "<Keyboard>/space" }
        };
        public CombatDirectionBinding direction = new CombatDirectionBinding();
        public CombatCameraInputBinding camera = new CombatCameraInputBinding();

        public List<string> Validate()
        {
            var errors = new List<string>();
            if (!Finite(tapLimit) || tapLimit < 0) errors.Add("短按时限必须是大于或等于零的有限数值。");
            if (!Finite(holdThreshold) || holdThreshold <= 0) errors.Add("长按阈值必须是大于零的有限数值。");
            if (!Finite(defaultBufferSeconds) || defaultBufferSeconds < 0 || defaultBufferSeconds > 10) errors.Add("默认输入缓存必须在 0 至 10 秒之间。");
            if (!Finite(historySeconds) || historySeconds < .1f || historySeconds > 60) errors.Add("输入历史保留时间必须在 0.1 至 60 秒之间。");
            if (bindings == null) errors.Add("输入映射列表不能为空引用。");
            else for (int i = 0; i < bindings.Count; i++)
            {
                var binding = bindings[i];
                if (binding == null) { errors.Add($"第 {i + 1} 条输入映射为空。"); continue; }
                if (string.IsNullOrWhiteSpace(binding.key)) errors.Add($"第 {i + 1} 条输入映射缺少输入标识。");
                if (string.IsNullOrWhiteSpace(binding.controlPath)) errors.Add($"第 {i + 1} 条输入映射缺少控件路径。");
                else ValidatePath(binding.controlPath, "Button", $"第 {i + 1} 条输入映射", errors);
            }
            if (direction == null) errors.Add("方向输入配置不能为空引用。");
            else
            {
                if (!Finite(direction.deadzone) || direction.deadzone < 0 || direction.deadzone >= 1) errors.Add("方向死区必须在 0（含）至 1（不含）之间。");
                if (direction.useVector && string.IsNullOrWhiteSpace(direction.vectorPath)) errors.Add("摇杆方向输入缺少二维控件路径。");
                else if (direction.useVector) ValidatePath(direction.vectorPath, "Vector2", "摇杆方向输入", errors);
                if (direction.useKeyboard && (string.IsNullOrWhiteSpace(direction.forwardPath) || string.IsNullOrWhiteSpace(direction.backwardPath) ||
                    string.IsNullOrWhiteSpace(direction.leftPath) || string.IsNullOrWhiteSpace(direction.rightPath))) errors.Add("按键方向输入必须设置前、后、左、右四个控件路径。");
                else if (direction.useKeyboard)
                {
                    ValidatePath(direction.forwardPath, "Button", "前方向按键", errors); ValidatePath(direction.backwardPath, "Button", "后方向按键", errors);
                    ValidatePath(direction.leftPath, "Button", "左方向按键", errors); ValidatePath(direction.rightPath, "Button", "右方向按键", errors);
                }
            }
            if (camera != null)
            {
                if (!string.IsNullOrWhiteSpace(camera.lookPath)) ValidatePath(camera.lookPath, "Vector2", "镜头转向", errors);
                if (!string.IsNullOrWhiteSpace(camera.zoomPath)) ValidatePath(camera.zoomPath, "Vector2", "镜头缩放", errors);
                if (camera.holdToLook && string.IsNullOrWhiteSpace(camera.lookButtonPath)) errors.Add("运行时按键转镜头需要指定启用按键。");
                else if (!string.IsNullOrWhiteSpace(camera.lookButtonPath)) ValidatePath(camera.lookButtonPath, "Button", "自由观察／按键转镜头", errors);
                if (!string.IsNullOrWhiteSpace(camera.freeUpPath)) ValidatePath(camera.freeUpPath, "Button", "自由观察上升", errors);
                if (!string.IsNullOrWhiteSpace(camera.freeDownPath)) ValidatePath(camera.freeDownPath, "Button", "自由观察下降", errors);
            }
            return errors;
        }

        public List<string> CameraBindingWarnings()
        {
            var warnings = new List<string>();
            if (camera?.holdToLook != true || string.IsNullOrWhiteSpace(camera.lookButtonPath) || string.IsNullOrWhiteSpace(camera.lookPath)) return warnings;
            foreach (var binding in bindings ?? new List<CombatInputBinding>())
                if (binding != null && string.Equals(binding.controlPath?.Trim(), camera.lookButtonPath.Trim(), StringComparison.OrdinalIgnoreCase))
                    warnings.Add("转镜头启用按键 " + camera.lookButtonPath + " 同时绑定了“" + binding.displayName + "（" + binding.key + "）”，按下会同时转镜头和触发战斗输入。请修改其中一项绑定，或关闭“运行时按键转镜头”。");
            return warnings;
        }

        public CombatInputProfileSnapshot Compile()
        {
            var errors = Validate();
            if (errors.Count != 0) throw new ArgumentException(string.Join("\n", errors), nameof(CombatInputProfile));
            return new CombatInputProfileSnapshot(this);
        }
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static void ValidatePath(string path, string expectedLayout, string label, List<string> errors)
        {
            if (!path.Contains("/")) { errors.Add(label + "的控件路径缺少设备或控件部分。"); return; }
            try
            {
                string layout = InputControlPath.TryGetControlLayout(path);
                // 未注册的自定义设备和通配路径允许由项目输入桥接解析。
                if (!string.IsNullOrEmpty(layout) && layout != "*" && !InputSystem.IsFirstLayoutBasedOnSecond(layout, expectedLayout))
                    errors.Add(label + (expectedLayout == "Button" ? "必须指向按键或扳机控件。" : "必须指向二维方向控件。"));
            }
            catch (NotImplementedException) { }
            catch (Exception) { errors.Add(label + "的控件路径无法解析。"); }
        }
    }

    public sealed class CombatInputProfileSnapshot
    {
        public readonly string displayName;
        public readonly string aliases;
        public readonly float tapLimit;
        public readonly float holdThreshold;
        public readonly float defaultBufferSeconds;
        public readonly float historySeconds;
        public readonly List<CombatInputBinding> bindings;
        public readonly CombatDirectionBinding direction;

        public CombatInputProfileSnapshot(CombatInputProfile source)
        {
            if (!source) throw new ArgumentNullException(nameof(source));
            displayName = source.displayName; aliases = source.aliases;
            tapLimit = source.tapLimit; holdThreshold = source.holdThreshold; historySeconds = source.historySeconds;
            defaultBufferSeconds = source.defaultBufferSeconds;
            bindings = source.bindings.ConvertAll(item => item.Copy());
            direction = source.direction.Copy();
        }
    }
}
