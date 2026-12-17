using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    public sealed partial class CombatStateLeases
    {
        // Counters belong to a single activation, never to the shared action definition.
        internal sealed class ArmorWindow
        {
            internal readonly long token;
            internal readonly string name;
            internal readonly CombatDefenseParameters settings;
            internal int hitsLeft;
            internal float poiseLeft;

            internal ArmorWindow(long token, CombatWindow window)
            {
                this.token = token;
                name = window?.displayName ?? "外部状态";
                settings = window?.defense ?? new CombatDefenseParameters();
                hitsLeft = settings.armorHitLimit;
                poiseLeft = settings.armorPoise;
            }
        }

        readonly SortedDictionary<long, ArmorWindow> armor = new();
        internal IEnumerable<ArmorWindow> ActiveArmor => armor.Values;

        public readonly struct ArmorResult
        {
            public readonly bool held, broken;
            public readonly string breakActionId, reason;
            internal readonly List<(ArmorWindow window, int hits, float poise, bool broken)> changes;

            internal ArmorResult(bool held, string actionId, string reason,
                List<(ArmorWindow window, int hits, float poise, bool broken)> changes)
            {
                this.held = held;
                broken = !held;
                breakActionId = held ? null : actionId;
                this.reason = held ? "霸体窗口保持当前动作" : reason;
                this.changes = changes;
            }
        }

        // Resolve is read-only. Only a contact accepted by RegisterContact spends protection.
        internal ArmorResult ResolveArmor(CombatAttackParameters attack)
        {
            if (armor.Count == 0 || attack.bypassSuperArmor) return default;
            bool held = false;
            string actionId = null, reason = null;
            List<(ArmorWindow, int, float, bool)> changes = null;
            foreach (var window in armor.Values)
            {
                var settings = window.settings;
                int hits = window.hitsLeft;
                float poise = window.poiseLeft;
                string cause = null;
                if (attack.strength > settings.maximumStrength) cause = "攻击强度超出霸体上限";
                else if (settings.armorMode == CombatArmorMode.HitCount)
                {
                    if (--hits <= 0) cause = "达到破霸命中次数";
                }
                else if (settings.armorMode == CombatArmorMode.Poise)
                {
                    poise = Mathf.Max(0, poise - attack.poiseDamage);
                    if (poise <= 0) cause = "窗口独立韧性耗尽";
                }
                if (cause == null) held = true;
                else
                {
                    reason = cause + "，霸体被击破";
                    actionId = settings.armorBreakActionId;
                }
                if (cause != null || hits != window.hitsLeft || poise != window.poiseLeft)
                    (changes ??= new()).Add((window, hits, poise, cause != null));
            }
            return new ArmorResult(held, actionId, reason, changes);
        }

        internal void CommitArmor(ArmorResult result)
        {
            if (result.changes == null) return;
            foreach (var change in result.changes)
            {
                var window = change.window;
                if (!armor.TryGetValue(window.token, out var active) || active != window) continue;
                // The timeline still owns its activeWindows entry until exit, so a broken
                // lease cannot be reacquired by the next tick of the same window.
                if (change.broken) Release(CombatWindowKind.SuperArmor, window.token);
                else { window.hitsLeft = change.hits; window.poiseLeft = change.poise; }
            }
        }
    }
}
