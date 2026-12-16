using System;
using System.Collections.Generic;
using UnityEngine;

namespace CombatEditor
{
    [Serializable]
    public sealed class CombatTeamBinding
    {
        public string memberId = "";
        public CombatActionActor actor;
    }

    public readonly struct CombatTeamSwitchResult
    {
        public readonly string PreviousMemberId, MemberId, ActionId;
        public readonly CombatActionActor PreviousActor, Actor;
        public readonly bool Forced;
        internal CombatTeamSwitchResult(string previous, string member, string action,
            CombatActionActor oldActor, CombatActionActor actor, bool forced)
        { PreviousMemberId = previous; MemberId = member; ActionId = action; PreviousActor = oldActor; Actor = actor; Forced = forced; }
    }

    /// <summary>Owns deployment and input, while every member retains its own action and effect clocks.</summary>
    [AddComponentMenu("战斗编辑器/队伍控制")]
    [DefaultExecutionOrder(-100)]
    public sealed class CombatTeamController : MonoBehaviour
    {
        public CombatTeamDefinition definition;
        public List<CombatTeamBinding> bindings = new List<CombatTeamBinding>();
        readonly Dictionary<string, CombatTeamMemberDefinition> members = new Dictionary<string, CombatTeamMemberDefinition>(StringComparer.Ordinal);
        readonly Dictionary<string, CombatActionActor> actors = new Dictionary<string, CombatActionActor>(StringComparer.Ordinal);
        readonly Dictionary<CombatActionActor, bool> originalControl = new Dictionary<CombatActionActor, bool>();
        bool changing;
        bool pendingInitialization;
        bool inheritTarget, inheritPose;
        float switchCooldown;
        double readyAt;
        public bool IsInitialized { get; private set; }
        public string ActiveMemberId { get; private set; }
        public CombatActionActor ActiveActor => FindMemberActor(ActiveMemberId);
        CombatActionRunner[] opportunitySources = Array.Empty<CombatActionRunner>();
        public IReadOnlyList<CombatActionRunner> OpportunitySources => Array.AsReadOnly(GetOpportunitySourcesSnapshot());

        internal CombatActionRunner[] GetOpportunitySourcesSnapshot()
        {
            int count = 0;
            bool changed = false;
            foreach (var actor in actors.Values)
            {
                if (!actor || actor.Runner == null) continue;
                changed |= count >= opportunitySources.Length || !ReferenceEquals(opportunitySources[count], actor.Runner);
                count++;
            }
            if (!changed && count == opportunitySources.Length) return opportunitySources;
            var snapshot = new CombatActionRunner[count];
            int index = 0;
            foreach (var actor in actors.Values)
                if (actor && actor.Runner != null) snapshot[index++] = actor.Runner;
            opportunitySources = snapshot;
            return snapshot;
        }
        public event Action<CombatTeamSwitchResult> Switched;

        void OnEnable() { pendingInitialization = true; }
        void Update()
        {
            if (!pendingInitialization) return;
            pendingInitialization = false;
            if (!IsInitialized && !TryInitialize(out var reason)) Debug.LogWarning("队伍未启用：" + reason, this);
        }
        void OnDisable()
        {
            foreach (var pair in originalControl)
                if (pair.Key) pair.Key.ReleaseTeamDeployment(this, pair.Value);
            originalControl.Clear(); members.Clear(); actors.Clear();
            opportunitySources = Array.Empty<CombatActionRunner>();
            IsInitialized = false; ActiveMemberId = null; readyAt = 0; pendingInitialization = false;
        }
        public CombatActionActor FindMemberActor(string memberId)
            => memberId != null && actors.TryGetValue(memberId, out var actor) && actor ? actor : null;
        public string GetMemberId(CombatActionActor actor)
        {
            foreach (var pair in actors) if (pair.Value == actor) return pair.Key;
            return null;
        }

        public bool TryInitialize(out string reason)
        {
            reason = "";
            if (IsInitialized) return true;
            if (changing) { reason = "队伍正在交接，不能重复初始化。"; return false; }
            if (!isActiveAndEnabled) { reason = "队伍控制组件尚未启用。"; return false; }
            if (!definition) { reason = "没有指定队伍配置。"; return false; }
            var errors = definition.Validate();
            if (errors.Count != 0) { reason = string.Join("；", errors); return false; }
            if (bindings == null) { reason = "场景队员绑定列表为空。"; return false; }
            var nextActors = new Dictionary<string, CombatActionActor>(StringComparer.Ordinal);
            var uniqueActors = new HashSet<CombatActionActor>();
            foreach (var binding in bindings)
            {
                if (binding == null || string.IsNullOrWhiteSpace(binding.memberId) || !binding.actor ||
                    definition.FindMember(binding.memberId) == null)
                { reason = "场景队员绑定缺少有效队员或角色。"; return false; }
                if (nextActors.ContainsKey(binding.memberId) || !uniqueActors.Add(binding.actor))
                { reason = "同一队员或角色不能重复绑定。"; return false; }
                var actor = binding.actor;
                if (!actor.isActiveAndEnabled || actor.Runner == null || actor.actionSet != definition.FindMember(binding.memberId).actionSet)
                { reason = "队员「" + definition.FindMember(binding.memberId).displayName + "」尚未启用，或角色动作集与队员配置不一致。"; return false; }
                if (actor.Team && actor.Team != this)
                { reason = "角色「" + actor.name + "」已经加入另一支队伍。"; return false; }
                nextActors.Add(binding.memberId, actor);
            }
            foreach (var member in definition.members)
                if (!nextActors.ContainsKey(member.id)) { reason = "队员「" + member.displayName + "」未绑定场景角色。"; return false; }
            string first = string.IsNullOrEmpty(definition.initialMemberId) ? definition.members[0].id : definition.initialMemberId;
            if (nextActors[first].health <= 0) { reason = "初始队员已经死亡。"; return false; }
            changing = true;
            try
            {
                foreach (var member in definition.members) members.Add(member.id, member.Copy());
                foreach (var pair in nextActors)
                { actors.Add(pair.Key, pair.Value); originalControl.Add(pair.Value, pair.Value.playerInput); }
                inheritTarget = definition.inheritTarget; inheritPose = definition.inheritPose; switchCooldown = definition.switchCooldown;
                ActiveMemberId = first; IsInitialized = true; pendingInitialization = false;
                foreach (var pair in actors) pair.Value.SetTeamDeployment(this, pair.Key == first, pair.Key == first);
                foreach (var pair in nextActors)
                    if (pair.Key != first && pair.Value && pair.Value.Runner != null) pair.Value.Runner.Stop("队员进入后台");
                if (!isActiveAndEnabled || !IsInitialized) { reason = "初始化回调已停用队伍。"; return false; }
                return true;
            }
            finally { changing = false; }
        }

        public bool CanSwitchTo(string memberId, string actionId, bool force, out string reason)
            => CanSwitchToCore(memberId, actionId, force, false, null, out reason);
        public bool CanSwitchTo(string memberId, string actionId, bool force, ICombatConditionSource opportunityTarget, out string reason)
            => CanSwitchToCore(memberId, actionId, force, true, opportunityTarget, out reason);

        bool CanSwitchToCore(string memberId, string actionId, bool force, bool overrideTarget,
            ICombatConditionSource opportunityTarget, out string reason)
        {
            if (!ValidateSwitch(memberId, force, out var incoming, out var outgoing, out reason)) return false;
            if (overrideTarget && !ValidOpportunityTarget(opportunityTarget, incoming, out reason)) return false;
            string action = string.IsNullOrEmpty(actionId) ? members[memberId].entryActionId : actionId;
            if (string.IsNullOrEmpty(action)) return true;
            var target = incoming.CaptureConditionTargetBinding();
            var nextRunner = incoming.Runner; var oldRunner = outgoing.Runner;
            var oldAction = oldRunner.Current; string oldMember = ActiveMemberId;
            changing = true;
            try
            {
                if (overrideTarget) incoming.SetOpportunityTarget(opportunityTarget);
                else if (inheritTarget) incoming.SetConditionTarget(TransferTarget(outgoing, incoming));
                if (!nextRunner.CanRequest(EntryRequest(action), out reason)) return false;
                if (!StillAvailable(incoming, nextRunner) || incoming.Team != this ||
                    !StillBound(outgoing, oldRunner) || outgoing.Team != this || !isActiveAndEnabled ||
                    !IsInitialized || ActiveMemberId != oldMember || nextRunner.Current != null || oldRunner.Current != oldAction)
                { reason = "动作条件检查已改变队员或队伍状态，当前不能换人。"; return false; }
                if (overrideTarget && !ValidOpportunityTarget(opportunityTarget, incoming, out reason)) return false;
                if (nextRunner.ResponseLockRemaining > 0 || outgoing.health > 0 && oldRunner.ResponseLockRemaining > 0)
                { reason = "队员仍处于受击硬直中，不能交接控制权。"; return false; }
                return force || outgoing.health <= 0 || oldRunner.CanReleaseControl(out reason);
            }
            finally { if (incoming) incoming.RestoreConditionTargetBinding(target); changing = false; }
        }

        public bool TrySwitchTo(string memberId, out string reason)
            => TrySwitchTo(memberId, null, false, out reason);

        public bool TrySwitchTo(string memberId, string actionId, bool force, out string reason)
            => TrySwitchToCore(memberId, actionId, force, false, null, out reason);
        public bool TrySwitchTo(string memberId, string actionId, bool force, ICombatConditionSource opportunityTarget, out string reason)
            => TrySwitchToCore(memberId, actionId, force, true, opportunityTarget, out reason);
        internal bool TrySwitchTo(string memberId, string actionId, bool force, ICombatConditionSource opportunityTarget,
            CombatInputHistory.Record input, out string reason)
            => TrySwitchToCore(memberId, actionId, force, true, opportunityTarget, out reason, input);

        bool TrySwitchToCore(string memberId, string actionId, bool force, bool overrideTarget,
            ICombatConditionSource opportunityTarget, out string reason, CombatInputHistory.Record input = null)
        {
            if (!ValidateSwitch(memberId, force, out var incoming, out var outgoing, out reason)) return Reject(reason);
            if (overrideTarget && !ValidOpportunityTarget(opportunityTarget, incoming, out reason)) return Reject(reason);
            var oldRunner = outgoing.Runner; var nextRunner = incoming.Runner;
            var oldAction = oldRunner.Current;
            string oldMember = ActiveMemberId;
            string action = string.IsNullOrEmpty(actionId) ? members[memberId].entryActionId : actionId;
            var originalTarget = incoming.CaptureConditionTargetBinding();
            Vector3 originalPosition = incoming.transform.position; Quaternion originalRotation = incoming.transform.rotation;
            changing = true; bool committed = false;
            CombatActionInstance expectedEntry = null;
            try
            {
                if (overrideTarget) incoming.SetOpportunityTarget(opportunityTarget);
                else if (inheritTarget) incoming.SetConditionTarget(TransferTarget(outgoing, incoming));
                if (inheritPose) incoming.transform.SetPositionAndRotation(outgoing.transform.position, outgoing.transform.rotation);
                if (!string.IsNullOrEmpty(action))
                {
                    var request = EntryRequest(action);
                    if (!nextRunner.CanRequest(request, out reason)) return Reject(reason);
                    var result = nextRunner.Request(request, input);
                    if (result.State != CombatActionRequestState.Started || incoming.Runner != nextRunner ||
                        nextRunner.Current?.Serial != result.Serial)
                    { reason = result.State == CombatActionRequestState.Rejected ? result.Reason : "入场动作在启动回调中被取消或替换。"; return Reject(reason); }
                    expectedEntry = nextRunner.Current;
                }
                // User callbacks can disable a component or remove a member after admission.
                if (!StillAvailable(incoming, nextRunner) || incoming.Team != this ||
                    !StillBound(outgoing, oldRunner) || outgoing.Team != this || !isActiveAndEnabled ||
                    !IsInitialized || ActiveMemberId != oldMember || oldRunner.Current != oldAction)
                { reason = "入场回调已改变队员或队伍状态，控制权仍由原队员持有。"; return Reject(reason); }
                if (overrideTarget && !ValidOpportunityTarget(opportunityTarget, incoming, out reason)) return Reject(reason);
                if (nextRunner.ResponseLockRemaining > 0 || outgoing.health > 0 && oldRunner.ResponseLockRemaining > 0)
                { reason = "队员仍处于受击硬直中，不能交接控制权。"; return Reject(reason); }
                if (!force && outgoing.health > 0 && !oldRunner.CanReleaseControl(out reason)) return Reject(reason);
                outgoing.SetTeamDeployment(this, false, false);
                oldRunner.Stop("队伍换人退场");
                if (!StillAvailable(incoming, nextRunner) || incoming.Team != this || !isActiveAndEnabled || !IsInitialized ||
                    ActiveMemberId != oldMember || nextRunner.Current != expectedEntry || nextRunner.ResponseLockRemaining > 0 ||
                    !StillBound(outgoing, oldRunner) || oldRunner.Current != null)
                {
                    if (outgoing && outgoing.Runner == oldRunner && IsInitialized) outgoing.SetTeamDeployment(this, true, true);
                    reason = "退场回调使新队员不可用，取消控制权交接。"; return Reject(reason);
                }
                incoming.SetTeamDeployment(this, true, true);
                ActiveMemberId = memberId; readyAt = Time.timeAsDouble + switchCooldown; committed = true;
                reason = "控制权已交给「" + members[memberId].displayName + "」。";
                nextRunner.Log("队伍换人：" + reason);
                Switched?.Invoke(new CombatTeamSwitchResult(oldMember, memberId, action, outgoing, incoming, force));
                return true;
            }
            finally
            {
                if (!committed && expectedEntry != null && incoming && incoming.Runner == nextRunner && nextRunner.Current == expectedEntry)
                    nextRunner.Stop("队伍换人未完成，取消入场动作");
                if (!committed && incoming && incoming.Team == this)
                {
                    incoming.RestoreConditionTargetBinding(originalTarget);
                    incoming.transform.SetPositionAndRotation(originalPosition, originalRotation);
                    incoming.SetTeamDeployment(this, false, false);
                }
                changing = false;
            }
        }

        bool ValidateSwitch(string memberId, bool force, out CombatActionActor incoming, out CombatActionActor outgoing, out string reason)
        {
            incoming = outgoing = null; reason = "";
            if (changing) { reason = "队伍正在交接，不能再次换人。"; return false; }
            if (!isActiveAndEnabled || !IsInitialized) { reason = "队伍尚未初始化或已经停用。"; return false; }
            if (string.IsNullOrEmpty(memberId) || !members.ContainsKey(memberId)) { reason = "目标队员不在当前队伍中。"; return false; }
            if (memberId == ActiveMemberId) { reason = "目标队员已经是当前操作角色。"; return false; }
            incoming = FindMemberActor(memberId); outgoing = ActiveActor;
            if (!incoming || !incoming.isActiveAndEnabled || incoming.Runner == null || incoming.health <= 0 || incoming.Team != this)
            { reason = "目标队员已死亡、禁用或退出队伍。"; return false; }
            if (!outgoing || !outgoing.isActiveAndEnabled || outgoing.Runner == null || outgoing.Team != this)
            { reason = "当前队员不可用，无法进行控制权交接。"; return false; }
            if (Time.timeAsDouble < readyAt) { reason = "换人间隔尚未结束。"; return false; }
            if (incoming.Runner.Current != null) { reason = "目标队员仍在执行其他动作。"; return false; }
            if (incoming.Runner.ResponseLockRemaining > 0) { reason = "目标队员仍处于行动锁定中。"; return false; }
            if (outgoing.health > 0 && outgoing.Runner.ResponseLockRemaining > 0)
            { reason = "当前队员仍处于受击硬直中，不能交接控制权。"; return false; }
            return force || outgoing.health <= 0 || outgoing.Runner.CanReleaseControl(out reason);
        }
        static bool StillBound(CombatActionActor actor, CombatActionRunner runner)
            => actor && actor.isActiveAndEnabled && actor.Runner == runner;
        static bool StillAvailable(CombatActionActor actor, CombatActionRunner runner)
            => StillBound(actor, runner) && actor.health > 0;
        ICombatConditionSource TransferTarget(CombatActionActor outgoing, CombatActionActor incoming)
        {
            var target = outgoing.ConditionTarget;
            if (target is CombatActionActor actor && (!actor || !actor.isActiveAndEnabled || !actor.IsDeployed ||
                actor.health <= 0 || actor == incoming || actor.Team == this)) return null;
            return target;
        }
        bool ValidOpportunityTarget(ICombatConditionSource target, CombatActionActor incoming, out string reason)
        {
            reason = "";
            if (target is UnityEngine.Object obj && !obj)
            { reason = "动作机会的目标已经销毁。"; return false; }
            if (target is CombatActionActor actor && (!actor.isActiveAndEnabled || !actor.IsDeployed || actor.health <= 0 ||
                actor == incoming || actor.Team == this))
            { reason = "动作机会的目标已死亡、退场或属于当前队伍。"; return false; }
            return true;
        }
        static CombatActionRequest EntryRequest(string actionId) => new CombatActionRequest
        { actionId = actionId, source = CombatActionRequestSource.Ability, policy = CombatActionRequestPolicy.IdleOnly };
        bool Reject(string reason)
        { ActiveActor?.Runner?.Log("队伍换人被拒绝：" + reason); return false; }
    }
}
