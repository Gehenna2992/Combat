using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    internal sealed class CombatKnockbackMotion
    {
        struct Impulse
        {
            public Vector3 displacement;
            public double startTime, duration, elapsed;
        }

        List<Impulse> impulses;

        internal void Apply(CombatHitResult hit, Vector3 displacement, double contactTime, Action<Vector3> move)
        {
            if (hit.knockbackDuration <= 0)
            {
                move(displacement);
                return;
            }
            (impulses ??= new List<Impulse>()).Add(new Impulse
            {
                displacement = displacement,
                startTime = contactTime + (hit.feedback?.victimHitstop ?? 0),
                duration = hit.knockbackDuration
            });
        }

        internal Vector3 Advance(double stepStart, double stepEnd, float hitstop)
        {
            Vector3 displacement = Vector3.zero;
            if (impulses == null) return displacement;
            double unpausedStart = stepStart + hitstop;
            for (int i = impulses.Count - 1; i >= 0; i--)
            {
                var impulse = impulses[i];
                double activeTime = stepEnd - Math.Max(unpausedStart, impulse.startTime);
                if (activeTime <= 0) continue;

                double elapsed = Math.Min(impulse.duration, impulse.elapsed + activeTime);
                displacement += impulse.displacement * (float)((elapsed - impulse.elapsed) / impulse.duration);
                if (elapsed >= impulse.duration) impulses.RemoveAt(i);
                else
                {
                    impulse.elapsed = elapsed;
                    impulses[i] = impulse;
                }
            }
            return displacement;
        }

        internal void Clear() => impulses?.Clear();
    }
}
