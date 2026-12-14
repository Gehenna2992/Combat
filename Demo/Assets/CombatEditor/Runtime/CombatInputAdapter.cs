using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;

namespace CombatEditor
{
    /// <summary>将配置的控件映射为逻辑战斗输入；不驱动角色位移。</summary>
    public sealed class CombatInputAdapter : IDisposable
    {
        readonly CombatInputHistory history;
        readonly Dictionary<string, InputAction> buttons = new Dictionary<string, InputAction>(StringComparer.Ordinal);
        readonly HashSet<string> pressed = new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<InputControl, bool> controlPressed = new Dictionary<InputControl, bool>();
        readonly HashSet<InputControl> blockedControls = new HashSet<InputControl>();
        readonly HashSet<InputControl> blockedVectors = new HashSet<InputControl>();
        readonly HashSet<string> bridgePaths = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> blockedBridgePaths = new HashSet<string>(StringComparer.Ordinal);
        readonly List<NativeSample> pending = new List<NativeSample>();
        readonly Queue<NativeSample> scheduledNative = new Queue<NativeSample>();
        CombatInputProfileSnapshot snapshot;
        InputAction vector;
        CombatDigitalDirection digitalDirection;
        bool disposed;
        bool suspended;
        bool nativeClockPaused;
        bool bridgeDirectionActive;
        bool blockedBridgeDirection;
        int discardedNativeFrame = -1;
        double lastPollTime = double.NegativeInfinity;

        sealed class NativeSample
        {
            public double time;
            public HashSet<string> keys;
            public Vector2 direction;
        }

        public CombatInputAdapter(CombatInputProfile profile, CombatInputHistory history)
        {
            this.history = history ?? throw new ArgumentNullException(nameof(history));
            Reload(profile);
        }

        public void Reload(CombatInputProfile profile)
        {
            if (disposed) throw new ObjectDisposedException(nameof(CombatInputAdapter));
            if (!profile) throw new ArgumentNullException(nameof(profile), "输入适配器需要一个输入配置资产。");
            var next = profile.Compile();
            var nextButtons = new Dictionary<string, InputAction>(StringComparer.Ordinal);
            InputAction nextVector = null;
            try
            {
                foreach (var binding in next.bindings) AddButton(nextButtons, binding.controlPath);
                if (next.direction.useKeyboard)
                {
                    AddButton(nextButtons, next.direction.forwardPath); AddButton(nextButtons, next.direction.backwardPath);
                    AddButton(nextButtons, next.direction.leftPath); AddButton(nextButtons, next.direction.rightPath);
                }
                if (next.direction.useVector)
                {
                    nextVector = new InputAction("战斗方向", InputActionType.Value, next.direction.vectorPath, expectedControlType: "Vector2");
                    nextVector.Enable();
                }
            }
            catch (Exception exception)
            {
                foreach (var action in nextButtons.Values) action.Dispose();
                nextVector?.Dispose();
                throw new ArgumentException("输入控件路径无法建立，请检查输入映射和方向配置。", nameof(profile), exception);
            }
            ReleaseActions();
            foreach (var pair in nextButtons) buttons.Add(pair.Key, pair.Value);
            vector = nextVector; snapshot = next;
            foreach (var action in buttons.Values)
            {
                action.performed += CaptureNativeSample; action.canceled += CaptureNativeSample;
            }
            if (vector != null) { vector.performed += CaptureNativeSample; vector.canceled += CaptureNativeSample; }
            pending.Clear(); scheduledNative.Clear(); controlPressed.Clear(); blockedControls.Clear(); blockedVectors.Clear();
            digitalDirection = default;
            bridgePaths.Clear(); blockedBridgePaths.Clear(); bridgeDirectionActive = blockedBridgeDirection = false;
            lastPollTime = double.NegativeInfinity;
            pressed.Clear(); history.Clear(); history.Configure(profile);
            if (suspended || discardedNativeFrame == Time.frameCount) ReadNativeSample(InputState.currentTime, true);
        }

        /// <summary>暂停战斗输入并清空缓存；恢复后，原先按住的控件必须先松开。</summary>
        public void SetSuspended(bool value, bool discardCurrentFrame = false)
        {
            if (disposed || suspended == value) return;
            suspended = value;
            discardedNativeFrame = !value && discardCurrentFrame ? Time.frameCount : -1;
            pending.Clear(); scheduledNative.Clear(); pressed.Clear(); history.Clear();
            blockedBridgePaths.UnionWith(bridgePaths);
            blockedBridgeDirection |= bridgeDirectionActive;
            // 同步读取硬件，覆盖本帧事件已派发、但尚未 Poll 的边界。
            ReadNativeSample(InputState.currentTime, true);
        }

        static void AddButton(Dictionary<string, InputAction> actions, string path)
        {
            if (actions.ContainsKey(path)) return;
            var action = new InputAction("战斗按键", InputActionType.Button, path);
            actions.Add(path, action); action.Enable();
        }

        internal void SetNativeClockPaused(bool paused)
        {
            if (nativeClockPaused == paused) return;
            nativeClockPaused = paused;
            // 保留输入历史，恢复时由下一次 Poll 同步当前按键状态。
            pending.Clear(); scheduledNative.Clear();
        }

        public void Poll(double time)
        {
            CaptureNativeFrame(double.NegativeInfinity, time, 1);
            ReplayNativeThrough(time);
        }

        internal void CaptureNativeFrame(double simulatedThrough, double frameTime, float timeScale)
        {
            if (disposed || nativeClockPaused || double.IsNaN(frameTime) || double.IsInfinity(frameTime)) return;
            ResetClockIfNeeded(frameTime);
            double nativeNow = InputState.currentTime;
            double previous = Math.Max(lastPollTime, simulatedThrough);
            foreach (var sample in pending)
            {
                // 相对本次渲染帧末尾换算事件时间，迟到的事件从尚未执行的时间开始处理。
                sample.time = Math.Max(previous, Math.Min(frameTime, frameTime + (sample.time - nativeNow) * timeScale));
                scheduledNative.Enqueue(sample);
                previous = sample.time;
            }
            pending.Clear();
            scheduledNative.Enqueue(ReadNativeSample(frameTime, discardedNativeFrame == Time.frameCount));
            lastPollTime = frameTime;
        }

        internal void ReplayNativeThrough(double time)
        {
            while (scheduledNative.Count > 0 && scheduledNative.Peek().time <= time)
            {
                var sample = scheduledNative.Dequeue();
                Apply(sample.time, sample.keys, sample.direction);
            }
        }

        void CaptureNativeSample(InputAction.CallbackContext context)
        {
            if (disposed || snapshot == null) return;
            bool discardFrame = discardedNativeFrame == Time.frameCount;
            var sample = ReadNativeSample(context.time, discardFrame);
            if (suspended || discardFrame || nativeClockPaused) return;
            if (pending.Count > 0)
            {
                var previous = pending[pending.Count - 1];
                if (previous.keys.SetEquals(sample.keys) && previous.direction == sample.direction) return;
            }
            pending.Add(sample);
        }

        NativeSample ReadNativeSample(double time, bool blockHeld = false)
        {
            // 同一设备事件已写入全部控件，但各 InputAction 回调顺序未必一致。
            // 读取控件状态才能让同事件组合键、方向与输入映射顺序无关。
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pair in buttons)
                foreach (var control in pair.Value.controls)
                {
                    // Unplugging a device can cancel an action before its controls are rebound.
                    if (!control.device.added)
                    {
                        controlPressed.Remove(control);
                        blockedControls.Remove(control);
                        continue;
                    }
                    float threshold = control is ButtonControl button ? button.pressPointOrDefault : InputSystem.settings.defaultButtonPressPoint;
                    if (controlPressed.TryGetValue(control, out bool wasPressed) && wasPressed)
                        threshold *= InputSystem.settings.buttonReleaseThreshold;
                    bool isPressed = control.IsPressed(threshold);
                    controlPressed[control] = isPressed;
                    if (!isPressed) blockedControls.Remove(control);
                    else if (suspended || blockHeld) blockedControls.Add(control);
                    if (isPressed && !blockedControls.Contains(control)) paths.Add(pair.Key);
                }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in snapshot.bindings) if (paths.Contains(binding.controlPath)) keys.Add(binding.key);
            Vector2 direction = Vector2.zero;
            if (vector != null)
                foreach (var control in vector.controls)
                    if (control is InputControl<Vector2> value)
                    {
                        if (!control.device.added)
                        {
                            blockedVectors.Remove(control);
                            continue;
                        }
                        var candidate = value.ReadValue();
                        if (candidate.sqrMagnitude <= snapshot.direction.deadzone * snapshot.direction.deadzone) blockedVectors.Remove(control);
                        else if (suspended || blockHeld) blockedVectors.Add(control);
                        if (!blockedVectors.Contains(control) && candidate.sqrMagnitude > direction.sqrMagnitude) direction = candidate;
                    }
            if (snapshot.direction.useKeyboard)
            {
                var keyboard = digitalDirection.Read(paths.Contains(snapshot.direction.leftPath), paths.Contains(snapshot.direction.rightPath),
                    paths.Contains(snapshot.direction.backwardPath), paths.Contains(snapshot.direction.forwardPath));
                if (keyboard.sqrMagnitude > direction.sqrMagnitude) direction = keyboard;
            }
            return new NativeSample { time = time, keys = keys, direction = direction };
        }

        void ResetClockIfNeeded(double time)
        {
            if (time >= lastPollTime) return;
            scheduledNative.Clear(); pressed.Clear(); history.Clear(); lastPollTime = double.NegativeInfinity;
        }

        /// <summary>供试打、自动验证和其他输入桥接使用，与硬件轮询共用聚合与仲裁。</summary>
        public void Poll(double time, Func<string, bool> readButton, Vector2 direction)
        {
            if (disposed || double.IsNaN(time) || double.IsInfinity(time)) return;
            if (readButton == null) throw new ArgumentNullException(nameof(readButton));
            ResetClockIfNeeded(time);
            pending.Clear(); scheduledNative.Clear();
            var now = new HashSet<string>(StringComparer.Ordinal);
            bridgePaths.Clear();
            foreach (var binding in snapshot.bindings)
            {
                bool down = readButton(binding.controlPath);
                if (down) bridgePaths.Add(binding.controlPath);
                else blockedBridgePaths.Remove(binding.controlPath);
                if (down && suspended) blockedBridgePaths.Add(binding.controlPath);
                if (down && !blockedBridgePaths.Contains(binding.controlPath)) now.Add(binding.key);
            }
            bridgeDirectionActive = direction.sqrMagnitude > snapshot.direction.deadzone * snapshot.direction.deadzone;
            if (!bridgeDirectionActive) blockedBridgeDirection = false;
            else if (suspended) blockedBridgeDirection = true;
            Apply(time, now, suspended || blockedBridgeDirection ? Vector2.zero : direction);
            lastPollTime = time;
        }

        void Apply(double time, HashSet<string> now, Vector2 direction)
        {
            if (suspended) { history.SetDirection(CombatInputDirection.Neutral); history.Advance(time); return; }
            history.SetDirection(direction, snapshot.direction.deadzone);
            foreach (string key in pressed) if (!now.Contains(key)) history.Release(key, time);
            var newlyPressed = new List<string>();
            foreach (string key in now) if (!pressed.Contains(key)) newlyPressed.Add(key);
            history.PressMany(newlyPressed, time);
            pressed.Clear(); pressed.UnionWith(now);
            history.Advance(time);
        }

        void ReleaseActions()
        {
            foreach (var action in buttons.Values)
            {
                action.performed -= CaptureNativeSample; action.canceled -= CaptureNativeSample; action.Dispose();
            }
            buttons.Clear();
            if (vector != null)
            {
                vector.performed -= CaptureNativeSample; vector.canceled -= CaptureNativeSample; vector.Dispose(); vector = null;
            }
        }
        public void Dispose()
        {
            if (disposed) return;
            disposed = true; ReleaseActions(); pending.Clear(); scheduledNative.Clear(); controlPressed.Clear(); blockedControls.Clear(); blockedVectors.Clear();
            bridgePaths.Clear(); blockedBridgePaths.Clear(); pressed.Clear(); history.Clear();
        }
    }

    internal struct CombatDigitalDirection
    {
        Axis horizontal, vertical;

        public Vector2 Read(bool left, bool right, bool backward, bool forward)
            => new Vector2(horizontal.Read(left, right), vertical.Read(backward, forward));

        struct Axis
        {
            bool negativeHeld, positiveHeld;
            int value;

            public int Read(bool negative, bool positive)
            {
                if (!negative || !positive) value = (positive ? 1 : 0) - (negative ? 1 : 0);
                // During overlap, use the newest key. Both pressed in one sample from neutral have no order.
                else if (!negativeHeld || !positiveHeld) value = (negativeHeld ? 1 : 0) - (positiveHeld ? 1 : 0);
                negativeHeld = negative;
                positiveHeld = positive;
                return value;
            }
        }
    }
}
