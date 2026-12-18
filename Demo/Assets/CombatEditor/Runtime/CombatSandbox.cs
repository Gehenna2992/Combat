using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    // An isolated analytic capsule test rig, intentionally independent of the user's scene and Physics world.
    public sealed partial class CombatSandbox
    {
        public sealed class Actor : ICombatEffectTarget
        {
            public CombatActionRunner runner;
            public Vector3 position;
            public Quaternion rotation = Quaternion.identity;
            public Func<CombatWindow, CombatHitPose?> hitPoseProvider;
            public readonly CombatImpactMotion impactMotion = new CombatImpactMotion();
            public Actor currentTarget;
            public CombatTargetSelectionSettings targetSelection;
            public string targetSelectionReason = "自动选敌未启用";
            public Func<Actor, bool> targetVisibility;
            internal bool targetingAvailable;
            internal int victimId;
            internal readonly CombatTrackingSession trackingSession = new CombatTrackingSession();
            internal CombatActionInstance trackingInstance;
            internal (string Id, string Reason) trackingDiagnostic;
            float initialHealth = 100;
            public CombatEffectSystem Effects => runner?.Effects;
            public float health { get => Effects == null ? initialHealth : Effects.GetBase(CombatAttributeKeys.Health); set { initialHealth = value; Effects?.SetBase(CombatAttributeKeys.Health, value); } }
            public CombatConditionValues ConditionValues { get; } = new CombatConditionValues();
            public bool TryGetAttribute(string key, out float value)
            {
                if (key == "health") { value = health; return true; }
                if (key == "resource" && runner != null) { value = runner.Resource; return true; }
                return Effects != null && Effects.TryGetAttribute(key, out value) || ConditionValues.TryGetAttribute(key, out value);
            }
            public bool HasTag(string key) => Effects?.HasTag(key) == true || ConditionValues.HasTag(key);
            public Vector3 Point(Vector3 local) => position + rotation * local;
        }
        public readonly Actor player;
        public readonly Actor target;
        public CombatHitResult? LastHit { get; private set; }
        public readonly List<CombatHitResult> contacts = new List<CombatHitResult>();
        public event Action<CombatHitResult> Contact;
        public event Action<Actor, Actor, CombatHitResult> ResolvedContact;
        public CombatSandbox(CombatActionSet set, float targetDistance = 1.5f)
            : this(set, set, targetDistance) { }
        public CombatSandbox(CombatActionSet playerSet, CombatActionSet targetSet, float targetDistance = 1.5f)
            : this(playerSet, targetSet, targetDistance, null) { }
        public CombatSandbox(CombatActionSet playerSet, CombatActionSet targetSet, float targetDistance, float? targetInitialHealth)
        {
            if (!CombatValidation.Finite(targetDistance) || targetDistance < 0) throw new ArgumentOutOfRangeException(nameof(targetDistance), "试打距离必须是有限非负数");
            player = new Actor { runner = new CombatActionRunner(playerSet) };
            target = new Actor { runner = new CombatActionRunner(targetSet, targetInitialHealth), position = Vector3.forward * targetDistance, rotation = Quaternion.Euler(0, 180, 0) };
            Configure(player, target, 2);
            Configure(target, player, 1);
            ConfigureTargeting(player, target, playerSet, 2);
            ConfigureTargeting(target, player, targetSet, 1);
        }
        void Configure(Actor source, Actor victim, int victimId)
        {
            source.runner.Context.Self = source;
            source.runner.Context.Target = victim;
            source.runner.Motion += (instance, delta, turn) => ApplyMotionWithTracking(source, victim, instance, delta, turn);
            var history = new CombatHitHistory();
            source.runner.SampleHit += (instance, window) => SampleHit(source, victim, victimId, instance, window, history);
        }
        public void Tick(float delta)
        { RefreshTargets(); target.runner.Tick(delta); if(target.health<=0)target.runner.Stop("生命耗尽"); player.runner.Tick(delta); if(player.health<=0)player.runner.Stop("生命耗尽"); }
        public void RefreshTargets() { RefreshSandboxTarget(target, player); RefreshSandboxTarget(player, target); }
        public void Dispose() { player.runner.Stop("验证结束"); target.runner.Stop("验证结束"); player.Effects.Clear(); target.Effects.Clear(); }
    }
}
