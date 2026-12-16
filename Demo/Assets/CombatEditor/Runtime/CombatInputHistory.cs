using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed class CombatInputHistory
    {
        public sealed class Record
        {
            public long sequence;
            public string key;
            public InputGesture gesture;
            public double time;
            public float duration;
            public double pressTime;
            public long pressId;
            public bool consumed;
            CombatProbabilityRolls probabilityRolls;
            internal CombatProbabilityRolls ProbabilityRolls => probabilityRolls ??= new CombatProbabilityRolls();
            public CombatInputDirection direction;
            public List<string> modifiers = new List<string>();
        }
        sealed class PressState
        {
            public double time;
            public CombatInputDirection direction;
            public List<string> modifiers;
            public Record press;
            public Record hold;
        }
        const int MaximumRecords = 128;
        readonly List<Record> records = new List<Record>();
        readonly Dictionary<string, PressState> down = new Dictionary<string, PressState>(StringComparer.Ordinal);
        long next;
        float historySeconds = 10;
        float bufferSeconds = .2f;
        CombatInputDirection currentDirection = CombatInputDirection.Neutral;
        Vector2 directionVector;
        public float TapLimit { get; set; } = .25f;
        public float HoldThreshold { get; set; } = .35f;
        public float HistorySeconds => historySeconds;
        public float BufferSeconds => bufferSeconds;
        public CombatInputDirection Direction => currentDirection;
        /// <summary>经死区处理的原始移动向量；战斗搓招仍使用八方向 Direction。</summary>
        public Vector2 DirectionVector => directionVector;
        public IReadOnlyList<Record> Records => records;
        internal long LastSequence => next;
        internal int Generation { get; private set; }
        internal IEnumerable<string> PressedKeys => down.Keys;
        public bool IsPressed(string key) => key != null && down.ContainsKey(key);
        public float GetHeldSeconds(string key, double time)
        {
            if (key == null || !Finite(time) || !down.TryGetValue(key, out var state)) return 0;
            return (float)Math.Max(0, Math.Min(float.MaxValue, time - state.time));
        }

        public void Configure(CombatInputProfile profile)
        {
            if (!profile) { TapLimit = .25f; HoldThreshold = .35f; historySeconds = 10; bufferSeconds = .2f; return; }
            var snapshot = profile.Compile();
            TapLimit = snapshot.tapLimit; HoldThreshold = snapshot.holdThreshold; historySeconds = snapshot.historySeconds;
            bufferSeconds = snapshot.defaultBufferSeconds;
        }

        public void SetDirection(CombatInputDirection direction)
        {
            currentDirection = direction == CombatInputDirection.Any || !Enum.IsDefined(typeof(CombatInputDirection), direction)
                ? CombatInputDirection.Neutral : direction;
            switch (currentDirection)
            {
                case CombatInputDirection.Forward: directionVector = Vector2.up; break;
                case CombatInputDirection.Backward: directionVector = Vector2.down; break;
                case CombatInputDirection.Left: directionVector = Vector2.left; break;
                case CombatInputDirection.Right: directionVector = Vector2.right; break;
                case CombatInputDirection.ForwardLeft: directionVector = new Vector2(-1, 1).normalized; break;
                case CombatInputDirection.ForwardRight: directionVector = new Vector2(1, 1).normalized; break;
                case CombatInputDirection.BackwardLeft: directionVector = new Vector2(-1, -1).normalized; break;
                case CombatInputDirection.BackwardRight: directionVector = new Vector2(1, -1).normalized; break;
                default: directionVector = Vector2.zero; break;
            }
        }

        public void SetDirection(Vector2 vector, float deadzone = .2f)
        {
            if (!Finite(vector.x) || !Finite(vector.y) || !Finite(deadzone) || deadzone < 0 || deadzone >= 1 || vector.sqrMagnitude <= deadzone * deadzone)
            { currentDirection = CombatInputDirection.Neutral; directionVector = Vector2.zero; return; }
            directionVector = Vector2.ClampMagnitude(vector, 1);
            int sector = Mathf.RoundToInt(Mathf.Atan2(vector.x, vector.y) * Mathf.Rad2Deg / 45f);
            switch ((sector + 8) % 8)
            {
                case 0: currentDirection = CombatInputDirection.Forward; break;
                case 1: currentDirection = CombatInputDirection.ForwardRight; break;
                case 2: currentDirection = CombatInputDirection.Right; break;
                case 3: currentDirection = CombatInputDirection.BackwardRight; break;
                case 4: currentDirection = CombatInputDirection.Backward; break;
                case 5: currentDirection = CombatInputDirection.BackwardLeft; break;
                case 6: currentDirection = CombatInputDirection.Left; break;
                default: currentDirection = CombatInputDirection.ForwardLeft; break;
            }
        }

        public void Press(string key, double time)
        {
            if (string.IsNullOrWhiteSpace(key) || !Finite(time) || down.ContainsKey(key)) return;
            var state = new PressState { time = time, direction = currentDirection, modifiers = CurrentModifiers() };
            down.Add(key, state);
            state.press = Add(key, InputGesture.Press, time, 0, time, state.direction, state.modifiers);
            state.press.pressId = state.press.sequence;
            state.hold = Add(key, InputGesture.Hold, time, 0, time, state.direction, state.modifiers, state.press.pressId);
        }

        public void PressMany(IEnumerable<string> keys, double time)
        {
            if (keys == null || !Finite(time)) return;
            var pending = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string key in keys) if (!string.IsNullOrWhiteSpace(key) && !down.ContainsKey(key)) pending.Add(key);
            var all = new SortedSet<string>(down.Keys, StringComparer.Ordinal); all.UnionWith(pending);
            foreach (string key in pending)
            {
                var modifiers = new List<string>(all); modifiers.Remove(key);
                var state = new PressState { time = time, direction = currentDirection, modifiers = modifiers };
                down.Add(key, state);
                state.press = Add(key, InputGesture.Press, time, 0, time, state.direction, state.modifiers);
                state.press.pressId = state.press.sequence;
                state.hold = Add(key, InputGesture.Hold, time, 0, time, state.direction, state.modifiers, state.press.pressId);
            }
        }

        public void Release(string key, double time)
        {
            if (key == null || !Finite(time) || !down.TryGetValue(key, out var state) || time < state.time) return;
            float duration = (float)Math.Min(float.MaxValue, time - state.time);
            state.hold.duration = duration;
            if (duration <= TapLimit && duration < HoldThreshold && !state.press.consumed && !state.hold.consumed)
                Add(key, InputGesture.Tap, time, duration, state.time, state.direction, state.modifiers, state.press.pressId);
            Add(key, InputGesture.Release, time, duration, state.time, state.direction, state.modifiers, state.press.pressId);
            down.Remove(key);
        }

        public void Advance(double time)
        {
            if (!Finite(time)) return;
            records.RemoveAll(item => time - item.time > historySeconds &&
                !(item.gesture == InputGesture.Hold && item.pressId != 0 && down.TryGetValue(item.key, out var state) && ReferenceEquals(state.hold, item)));
            Trim();
        }

        public void Inject(string key, InputGesture gesture, double time, float duration = 0,
            CombatInputDirection direction = CombatInputDirection.Any, IEnumerable<string> modifiers = null)
        {
            if (string.IsNullOrWhiteSpace(key) || !Finite(time) || !Finite(duration) || duration < 0) return;
            Add(key, gesture, time, duration, -1, direction == CombatInputDirection.Any ? currentDirection : direction,
                modifiers == null ? CurrentModifiers() : new List<string>(modifiers));
        }

        Record Add(string key, InputGesture gesture, double time, float duration, double pressTime,
            CombatInputDirection direction, List<string> modifiers, long pressId = 0)
        {
            var record = new Record { sequence = ++next, key = key, gesture = gesture, time = time, duration = duration,
                pressTime = pressTime, pressId = pressId, direction = direction, modifiers = new List<string>(modifiers) };
            records.Add(record); Trim(); return record;
        }
        void Trim() { if (records.Count > MaximumRecords) records.RemoveRange(0, records.Count - MaximumRecords); }
        List<string> CurrentModifiers()
        {
            var result = new List<string>(down.Keys); result.Sort(StringComparer.Ordinal); return result;
        }
        public void Clear() { Generation++; records.Clear(); down.Clear(); currentDirection = CombatInputDirection.Neutral; directionVector = Vector2.zero; }
        internal bool BufferedInputValid(Record record, float minimumHold, double time, bool allowConsumed = false)
            => record != null && (allowConsumed || !record.consumed) && EventTime(record, minimumHold, time, true, out _);
        internal void ConsumeBuffered(Record record)
        {
            if (record == null) return;
            record.consumed = true;
            // A buffered physical press cannot reappear as a Tap/Hold in the next action.
            if (record.pressId != 0)
                foreach (var sibling in records) if (sibling.pressId == record.pressId) sibling.consumed = true;
        }
        public void Consume(Record record)
        {
            if (record == null || !records.Contains(record)) return;
            record.consumed = true;
            if (record.pressId == 0) return;
            foreach (var sibling in records)
            {
                if (sibling.pressId != record.pressId) continue;
                // 保留已提交事件作为搓招历史；按下和松开均早于执行器步进时，同次短点击仍只提交一次。
                if (sibling.gesture == InputGesture.Tap && (record.gesture == InputGesture.Press || record.gesture == InputGesture.Hold) ||
                    sibling.gesture == InputGesture.Press && record.gesture == InputGesture.Tap)
                    sibling.consumed = true;
            }
        }

        public bool Match(ActionTransition edge, double time, double actionStart, out Record final)
            => MatchCore(edge, time, actionStart, false, out final, out _);

        internal bool Match(ActionTransition edge, double time, double actionStart, out Record final, out CombatInputMatchDiagnostic diagnostic)
            => MatchCore(edge, time, actionStart, true, out final, out diagnostic);

        internal bool MatchWindow(ActionTransition edge, double time, double actionStart,
            Func<Record, double, bool> acceptsFinal, out Record final)
            => MatchCore(edge, time, actionStart, false, out final, out _, acceptsFinal);

        bool MatchCore(ActionTransition edge, double time, double actionStart, bool explain,
            out Record final, out CombatInputMatchDiagnostic diagnostic, Func<Record, double, bool> acceptsFinal = null)
        {
            final = null;
            diagnostic = default;
            if (edge == null || edge.sequence == null || edge.sequence.Count == 0 || !Finite(time) || !Finite(actionStart)) return false;
            var tokens = edge.sequence;
            if (tokens.Count == 1 && tokens[0] != null && tokens[0].gesture == InputGesture.Automatic)
            {
                if (!DirectionMatches(tokens[0].direction, currentDirection))
                {
                    if (explain) diagnostic = new CombatInputMatchDiagnostic(null, "automatic-direction-" + currentDirection,
                        "自动规则的方向不符；需要" + DirectionName(tokens[0].direction) + "，当前为" + DirectionName(currentDirection), 2);
                    return false;
                }
                if (!ModifiersMatch(tokens[0].modifiers, down.Keys))
                {
                    if (explain) diagnostic = new CombatInputMatchDiagnostic(null, "automatic-modifiers",
                        "自动规则所需的组合键未按住：" + string.Join("、", tokens[0].modifiers), 3);
                    return false;
                }
                return true;
            }
            var lastToken = tokens[tokens.Count - 1];
            for (int candidate = records.Count - 1; candidate >= 0; candidate--)
            {
                var last = records[candidate];
                double eventTime;
                if (!explain)
                {
                    if (last.consumed || !TokenMatches(lastToken, last) ||
                        !EventTime(last, edge.minimumHold, time, true, out eventTime) || eventTime > time ||
                        (acceptsFinal != null ? !acceptsFinal(last, eventTime) :
                        time - eventTime > edge.bufferSeconds || eventTime < actionStart - edge.bufferSeconds)) continue;
                }
                else
                {
                    if (lastToken == null || last.key != lastToken.key) continue;
                    if (last.gesture != lastToken.gesture)
                    {
                        bool awaitingTap = lastToken.gesture == InputGesture.Tap && IsPressed(last.key);
                        ConsiderFailure(ref diagnostic, last, awaitingTap ? "tap-awaits-release" : "gesture-mismatch",
                            awaitingTap ? "短按尚未产生；需要在短按时限内松开「" + last.key + "」" :
                            "输入手势不符；需要" + InputGestureName(lastToken.gesture) + "，收到" + InputGestureName(last.gesture), 1);
                        continue;
                    }
                    if (!DirectionMatches(lastToken.direction, last.direction))
                    {
                        ConsiderFailure(ref diagnostic, last, "direction-mismatch", "输入方向不符；需要" +
                            DirectionName(lastToken.direction) + "，收到" + DirectionName(last.direction), 2);
                        continue;
                    }
                    if (!ModifiersMatch(lastToken.modifiers, last.modifiers))
                    {
                        ConsiderFailure(ref diagnostic, last, "modifiers-mismatch", "输入缺少组合键：" + string.Join("、", lastToken.modifiers), 3);
                        continue;
                    }
                    if (last.consumed)
                    {
                        ConsiderFailure(ref diagnostic, last, "input-consumed", "此输入已被其他动作消费；需要新的输入", 4);
                        continue;
                    }
                    if (!EventTime(last, edge.minimumHold, time, true, out eventTime))
                    {
                        bool released = last.pressId != 0 && (!down.TryGetValue(last.key, out var state) || !ReferenceEquals(state.hold, last));
                        float held = last.pressId == 0 || released ? last.duration : GetHeldSeconds(last.key, time);
                        ConsiderFailure(ref diagnostic, last, released ? "hold-released" : "hold-too-short",
                            released ? "长按已松开，不能作为本次动作的长按触发输入" :
                            "长按时长不足；当前 " + held.ToString("F3") + " 秒，需要 " + edge.minimumHold.ToString("F3") + " 秒", 5);
                        continue;
                    }
                    if (eventTime > time)
                    {
                        ConsiderFailure(ref diagnostic, last, "input-in-future", "输入时间晚于当前输入时钟", 6);
                        continue;
                    }
                    if (time - eventTime > edge.bufferSeconds || eventTime < actionStart - edge.bufferSeconds)
                    {
                        ConsiderFailure(ref diagnostic, last, "buffer-expired", "输入缓存已过期；距触发 " +
                            Math.Max(0, time - eventTime).ToString("F3") + " 秒，缓存时长 " + edge.bufferSeconds.ToString("F3") + " 秒", 6);
                        continue;
                    }
                }
                int index = candidate;
                double nextTime = eventTime;
                bool matches = true;
                for (int tokenIndex = tokens.Count - 1; tokenIndex >= 0; tokenIndex--)
                {
                    var token = tokens[tokenIndex];
                    bool found = false;
                    bool gapExceeded = false;
                    while (index >= 0)
                    {
                        var record = records[index--];
                        if (!TokenMatches(token, record) || !EventTime(record, edge.minimumHold, time, tokenIndex == tokens.Count - 1, out double recordTime)) continue;
                        if (recordTime > nextTime) continue;
                        if (tokenIndex < tokens.Count - 1 && nextTime - recordTime > edge.sequenceGap) { gapExceeded = true; break; }
                        nextTime = recordTime; found = true; break;
                    }
                    if (!found)
                    {
                        if (explain) ConsiderFailure(ref diagnostic, last, gapExceeded ? "sequence-gap" : "sequence-incomplete",
                            gapExceeded ? "搓招步骤间隔过长；相邻步骤最多允许 " + edge.sequenceGap.ToString("F3") + " 秒" :
                            "搓招序列不完整；缺少第 " + (tokenIndex + 1) + " 步「" + token?.key + "／" + InputGestureName(token?.gesture ?? InputGesture.Tap) + "」", 7);
                        matches = false; break;
                    }
                }
                if (matches) { final = last; diagnostic = default; return true; }
            }
            if (explain && !diagnostic.Relevant && tokens.Count > 1 && lastToken != null)
            {
                for (int index = records.Count - 1; index >= 0; index--)
                {
                    var record = records[index];
                    if (!tokens.Exists(token => token != null && token.key == record.key)) continue;
                    diagnostic = new CombatInputMatchDiagnostic(record, "sequence-awaits-final",
                        "搓招尚未收到最后一步「" + lastToken.key + "／" + InputGestureName(lastToken.gesture) + "」", 1);
                    break;
                }
            }
            return false;
        }

        static void ConsiderFailure(ref CombatInputMatchDiagnostic diagnostic, Record record, string code, string reason, int progress)
        {
            if (diagnostic.Relevant)
            {
                // Press/Hold/Tap/Release siblings describe one physical press. A previous
                // cycle must not hide the newest attempt merely because it has the expected gesture.
                // Injected events have no pressId, so each sequence is its own diagnostic cycle.
                long cycle = record.pressId != 0 ? record.pressId : record.sequence;
                var previous = diagnostic.Record;
                long previousCycle = previous == null ? 0 : previous.pressId != 0 ? previous.pressId : previous.sequence;
                if (previousCycle > cycle) return;
                bool expectedGesture = progress > 1;
                bool previousExpectedGesture = diagnostic.Progress > 1;
                if (previousCycle == cycle)
                {
                    if (previousExpectedGesture && !expectedGesture) return;
                    if (previousExpectedGesture == expectedGesture && (previous?.sequence ?? 0) >= record.sequence) return;
                }
            }
            diagnostic = new CombatInputMatchDiagnostic(record, code, reason, progress);
        }

        static string InputGestureName(InputGesture gesture)
        {
            switch (gesture)
            {
                case InputGesture.Press: return "按下";
                case InputGesture.Release: return "松开";
                case InputGesture.Hold: return "长按";
                case InputGesture.Automatic: return CombatText.AutomaticTransitionName;
                default: return "短按";
            }
        }

        static string DirectionName(CombatInputDirection direction)
        {
            switch (direction)
            {
                case CombatInputDirection.Any: return "任意方向";
                case CombatInputDirection.Forward: return "前";
                case CombatInputDirection.ForwardRight: return "右前";
                case CombatInputDirection.Right: return "右";
                case CombatInputDirection.BackwardRight: return "右后";
                case CombatInputDirection.Backward: return "后";
                case CombatInputDirection.BackwardLeft: return "左后";
                case CombatInputDirection.Left: return "左";
                case CombatInputDirection.ForwardLeft: return "左前";
                default: return "无方向";
            }
        }

        bool EventTime(Record record, float threshold, double time, bool final, out double eventTime)
        {
            eventTime = record.time;
            if (record.gesture != InputGesture.Hold) return true;
            if (!Finite(threshold) || threshold < 0) return false;
            if (record.pressId == 0) return record.duration >= threshold;
            bool active = down.TryGetValue(record.key, out var state) && ReferenceEquals(state.hold, record);
            if (final && !active) return false;
            if ((active ? time - state.time : record.duration) < threshold) return false;
            eventTime = record.pressTime + threshold;
            return true;
        }

        static bool TokenMatches(InputToken token, Record record) => token != null && token.key == record.key && token.gesture == record.gesture &&
            DirectionMatches(token.direction, record.direction) && ModifiersMatch(token.modifiers, record.modifiers);
        static bool DirectionMatches(CombatInputDirection required, CombatInputDirection actual) => required == CombatInputDirection.Any || required == actual;
        static bool ModifiersMatch(List<string> required, IEnumerable<string> actual)
        {
            if (required == null || required.Count == 0) return true;
            var available = new HashSet<string>(actual, StringComparer.Ordinal);
            return required.TrueForAll(item => !string.IsNullOrWhiteSpace(item) && available.Contains(item));
        }
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
