using System;
using UnityEngine;

namespace CombatEditor
{
    /// <summary>让场景中的真实角色运行敌人行为树。动作、命中和动画仍由 CombatActionActor 推进。</summary>
    [DefaultExecutionOrder(-100)]
    [AddComponentMenu("战斗编辑器/敌人行为驱动")]
    public sealed class CombatEnemyActor : MonoBehaviour
    {
        public CombatEnemyDefinition definition;
        public CombatActionActor actor;
        public CombatActionActor target;
        public bool faceTargetWhenIdle = true;
        public float turnSpeed = 540;
        [SerializeField] bool idle;
        public CombatEnemyBrain Brain { get; private set; }
        public bool IsIdle => idle;
        CombatActionActor boundActor, effectiveTarget;
        CombatActionActor selectedPlayer, configuredTarget;
        CombatFollowTarget fallbackTarget;
        CombatActionRunner boundSelf;
        CombatActionRunner inputRunner;
        bool previousActionInput;
        CombatEnemyDefinition boundDefinition;
        bool rejected;

        void OnEnable() { rejected = false; SyncActor(); }
        void Update()
        {
            SyncActor();
            if (!actor || actor.Runner == null) { ReleaseBrain(); return; }
            if (boundSelf != actor.Runner || boundDefinition != definition)
            {
                ReleaseBrain(); rejected = false;
                boundSelf = actor.Runner; boundDefinition = definition;
                if (definition && definition.behaviorTree)
                {
                    fallbackTarget = definition.autoFollowPlayer ? CombatFollowTarget.NearestPlayer :
                        definition.behaviorTree.nodes?.Find(node => node?.kind == CombatBehaviorNodeKind.Follow &&
                            node.followTarget != CombatFollowTarget.Current)?.followTarget ?? CombatFollowTarget.Current;
                }
                // SyncActor bound the condition source before this definition's target policy was known.
                boundSelf.Context.Target = actor.ConditionTarget;
            }
            effectiveTarget = ResolveTarget();
            var targetRunner = effectiveTarget ? effectiveTarget.Runner : null;
            if (Brain == null && !rejected && definition && definition.behaviorTree)
            {
                try
                {
                    Brain = new CombatEnemyBrain(definition, boundSelf, targetRunner,
                        () => actor ? actor.transform.position : Vector3.zero,
                        () => effectiveTarget ? effectiveTarget.transform.position : Vector3.zero,
                        () => actor ? actor.transform.rotation : Quaternion.identity,
                        () => effectiveTarget ? effectiveTarget.transform.rotation : Quaternion.identity);
                    Brain.SelectFollowTarget = SelectFollowTarget;
                }
                catch (ArgumentException exception)
                {
                    rejected = true;
                    CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Error, "敌人行为树无法启动：" + exception.Message);
                }
            }
            Brain?.BindTarget(targetRunner);
            float delta = Mathf.Min(Time.deltaTime, .25f);
            if (delta > 0 && !idle && actor.IsDeployed)
            {
                // Chase movement owns the turn. Face the target here only when standing still.
                bool canFollow = Brain?.UsesFollowMovement == true;
                if (!canFollow) FaceTarget(delta);
                Brain?.Tick(delta);
                if (canFollow && Brain is { IsFollowing: false, ControlsFacing: false, Paused: false }) FaceTarget(delta);
            }
        }

        void FaceTarget(float delta)
        {
            if (!faceTargetWhenIdle || !effectiveTarget || effectiveTarget.health <= 0 || !actor || actor.Runner == null ||
                actor.Runner.Current != null || actor.health <= 0) return;
            Vector3 direction = effectiveTarget.transform.position - actor.transform.position;
            direction.y = 0;
            if (direction.sqrMagnitude > .00001f)
                actor.transform.rotation = Quaternion.RotateTowards(actor.transform.rotation, Quaternion.LookRotation(direction),
                    Mathf.Max(0, turnSpeed) * delta);
        }

        CombatActionRunner SelectFollowTarget(CombatFollowTarget mode)
        {
            if (mode != CombatFollowTarget.Current)
            {
                var player = actor.FindFollowPlayer(mode);
                if (!player) return null;
                selectedPlayer = player;
            }
            effectiveTarget = ResolveTarget();
            boundSelf.Context.Target = actor.ConditionTarget;
            return effectiveTarget ? effectiveTarget.Runner : null;
        }

        internal CombatActionActor ResolveTarget()
        {
            if (target != configuredTarget)
            {
                configuredTarget = target;
                selectedPlayer = null;
            }
            if (actor && selectedPlayer && actor.IsFollowPlayer(selectedPlayer)) return selectedPlayer;
            selectedPlayer = null;
            var team = target ? target.Team : null;
            var candidate = team ? team.ActiveActor : target;
            if (!candidate || candidate == actor || !candidate.isActiveAndEnabled || !candidate.IsDeployed || candidate.Runner == null)
                candidate = null;
            if ((!candidate || candidate.health <= 0) && actor && fallbackTarget != CombatFollowTarget.Current)
                return actor.FindFollowPlayer(fallbackTarget);
            return candidate;
        }

        /// <summary>待机只禁止主动决策；角色仍会受击、产生防御响应并正常计算 Buff。</summary>
        public void SetIdle(bool value)
        {
            bool changed = idle != value;
            idle = value;
            SyncActor();
            if (!changed) return;
            if (value)
            {
                actor?.Runner?.Stop("调试切换为待机");
                actor?.Runner?.Inputs.Clear();
                if (actor && Brain?.UsesFollowMovement == true) actor.LocomotionController?.StopFollowing();
            }
            selectedPlayer = null;
            Brain?.Reset();
            CombatRuntimeConsole.Report(actor, CombatRuntimeDiagnosticSeverity.Information, value ? "敌人已切换为待机。" : "敌人已恢复 AI 决策。");
        }

        void OnDisable()
        {
            ReleaseBrain(); ReleaseInputGate();
            if (boundActor) boundActor.ReleaseEnemyTargetDriver(this);
            boundActor = effectiveTarget = null;
        }
        void SyncActor()
        {
            if (!isActiveAndEnabled) return;
            if (!actor) actor = GetComponent<CombatActionActor>();
            if (boundActor != actor)
            {
                if (boundActor) boundActor.ReleaseEnemyTargetDriver(this);
                boundActor = actor;
            }
            if (boundActor) boundActor.BindEnemyTargetDriver(this);
            var runner = actor ? actor.Runner : null;
            if (inputRunner != runner)
            {
                ReleaseInputGate();
                inputRunner = runner;
                if (inputRunner != null) previousActionInput = inputRunner.ActionInputEnabled;
            }
            if (inputRunner != null) inputRunner.ActionInputEnabled = previousActionInput && !idle;
        }
        void ReleaseInputGate()
        {
            if (inputRunner != null) inputRunner.ActionInputEnabled = previousActionInput;
            inputRunner = null;
        }
        void ReleaseBrain()
        {
            Brain?.Dispose(); Brain = null;
            selectedPlayer = configuredTarget = null; fallbackTarget = CombatFollowTarget.Current;
            boundSelf = null; boundDefinition = null;
        }
    }
}
