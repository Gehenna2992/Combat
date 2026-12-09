using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Playables;

namespace CombatEditor
{
    public sealed partial class CombatAnimationDriver
    {
        public CombatRuntimeRecordBuffer RuntimeDiagnostics { get; } = new CombatRuntimeRecordBuffer();
        readonly Dictionary<int, string> diagnosticControllerStates = new Dictionary<int, string>();
        readonly Dictionary<int, string> diagnosticParameterValues = new Dictionary<int, string>();
        double diagnosticTime;
        bool diagnosticBlendPending;
        string lastAnimationFailure = "";
        string lastDiagnosticLocomotionReason = "";

        static string Number(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
        void RecordAnimation(string message, string detail = "", CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None)
        {
            if (!RuntimeDiagnostics.Enabled) return;
            lastAnimationFailure = "";
            RuntimeDiagnostics.Record(diagnosticTime, CombatRuntimeDiagnosticSeverity.Information, message, detail, category);
        }
        bool AnimationFailure(string message, CombatRuntimeDiagnosticCategory category = CombatRuntimeDiagnosticCategory.None)
        {
            if (RuntimeDiagnostics.Enabled && lastAnimationFailure != message)
            {
                RuntimeDiagnostics.Record(diagnosticTime, CombatRuntimeDiagnosticSeverity.Warning, message, category: category);
                lastAnimationFailure = message;
            }
            return false;
        }

        bool ParameterFailure(int hash, string operation, bool invalidValue = false)
        {
            if (!RuntimeDiagnostics.Enabled) return false;
            return AnimationFailure(operation + "失败：参数「" + ParameterName(hash) + "」不存在、类型不符" +
                (invalidValue ? "、控制器未就绪或数值无效" : "或控制器未就绪"));
        }

        string ParameterName(int hash)
        {
            if (HasController)
                for (int i = 0; i < ControllerParameterCount; i++)
                { var parameter = controller.GetParameter(i); if (parameter.nameHash == hash) return parameter.name; }
            return "标识 " + hash;
        }
        void RecordParameter(int hash, string value, bool transient = false)
        {
            if (!RuntimeDiagnostics.Enabled) return;
            if (!transient && diagnosticParameterValues.TryGetValue(hash, out var previous) && previous == value) return;
            if (!transient) diagnosticParameterValues[hash] = value;
            RecordAnimation("基础动画参数「" + ParameterName(hash) + "」：" + value, "参数标识：" + hash);
        }

        void ObserveAnimationState()
        {
            if (!RuntimeDiagnostics.Enabled) return;
            if (HasController)
            {
                for (int layer = 0; layer < ControllerLayerCount; layer++)
                {
                    var current = controller.GetCurrentAnimatorStateInfo(layer);
                    bool transition = controller.IsInTransition(layer);
                    var next = transition ? controller.GetNextAnimatorStateInfo(layer) : default;
                    string signature = current.fullPathHash + "/" + transition + "/" + next.fullPathHash;
                    if (!diagnosticControllerStates.TryGetValue(layer, out var previous) || previous != signature)
                    {
                        diagnosticControllerStates[layer] = signature;
                        RecordAnimation("基础动画层「" + controller.GetLayerName(layer) + "」" +
                            (transition ? "进入过渡" : "当前状态"), ControllerLayerDescription(layer));
                    }
                }
                for (int i = 0; i < ControllerParameterCount; i++)
                {
                    var parameter = controller.GetParameter(i);
                    if (parameter.type == AnimatorControllerParameterType.Trigger) continue;
                    RecordParameter(parameter.nameHash, ParameterValue(parameter.nameHash, parameter.type));
                }
            }
            if (LastLocomotionReason != lastDiagnosticLocomotionReason)
            {
                lastDiagnosticLocomotionReason = LastLocomotionReason;
                if (!string.IsNullOrEmpty(LastLocomotionReason))
                    RecordAnimation("移动动画衔接：" + LastLocomotionReason, LocomotionDescription(), CombatRuntimeDiagnosticCategory.Movement);
            }
        }

        string ParameterValue(int hash, AnimatorControllerParameterType type)
        {
            switch (type)
            {
                case AnimatorControllerParameterType.Float: return controller.GetFloat(hash).ToString("G9", CultureInfo.InvariantCulture);
                case AnimatorControllerParameterType.Int: return controller.GetInteger(hash).ToString(CultureInfo.InvariantCulture);
                case AnimatorControllerParameterType.Bool: return controller.GetBool(hash) ? "开启" : "关闭";
                default: return "触发器（通过事件记录设置／重置）";
            }
        }

        string ControllerLayerDescription(int layer)
        {
            var state = controller.GetCurrentAnimatorStateInfo(layer);
            bool transition = controller.IsInTransition(layer);
            string description = "层「" + controller.GetLayerName(layer) + "」 · 权重 " + Number(layer == 0 ? 1 : controller.GetLayerWeight(layer)) +
                " · 当前状态标识 " + state.fullPathHash + " · 相位 " + Number(state.normalizedTime) +
                " · 速度 " + Number(state.speed * state.speedMultiplier) + " · 动画：" + ControllerClips(layer, false);
            if (transition)
            {
                var next = controller.GetNextAnimatorStateInfo(layer);
                description += "\n  过渡目标标识 " + next.fullPathHash + " · 相位 " + Number(next.normalizedTime) +
                    " · 动画：" + ControllerClips(layer, true);
            }
            return description;
        }
        string ControllerClips(int layer, bool next)
        {
            var infos = next ? controller.GetNextAnimatorClipInfo(layer) : controller.GetCurrentAnimatorClipInfo(layer);
            var builder = new StringBuilder();
            for (int i = 0; i < Math.Min(4, infos.Length); i++)
            {
                if (i > 0) builder.Append("、");
                builder.Append(infos[i].clip ? infos[i].clip.name : "空片段").Append("（权重 ").Append(Number(infos[i].weight)).Append('）');
            }
            if (infos.Length > 4) builder.Append("，另有 ").Append(infos.Length - 4).Append(" 个片段");
            return builder.Length == 0 ? "无片段" : builder.ToString();
        }
        string LocomotionDescription()
        {
            if (locomotionPlan == null) return "当前没有移动相位衔接计划";
            return "来源：" + locomotionPlan.Source.displayName + " → 目标：" + locomotionPlan.Target.displayName +
                " · 混合 " + Number(locomotionPlan.BlendSeconds) + " 秒 · 目标素材切入 " + Number(locomotionPlan.TargetTime) +
                " 秒 · " + (locomotionCoordinating ? "正在协调脚步速度" : "保持目标原有速度");
        }

        /// <summary>Reads the current phase plan and ControllerPlayable without evaluating or requesting a transition.</summary>
        public string GetLocomotionDiagnosticSnapshot()
        {
            if (disposed) return "移动衔接：动画驱动已释放";
            if (!animator || !graph.IsValid()) return "移动衔接：Animator 或播放图尚未就绪";
            var text = new StringBuilder("移动衔接状态\n最近结果：")
                .Append(string.IsNullOrEmpty(LastLocomotionReason) ? "尚未请求" : LastLocomotionReason)
                .Append('\n').Append(LocomotionDescription());
            if (locomotionPlan != null)
            {
                text.Append("\n规则：").Append(locomotionPlan.Rule == null ? "直接请求（未指定规则）" :
                    locomotionPlan.Rule.displayName + "（" + locomotionPlan.Rule.id + "）")
                    .Append("　模式：").Append(locomotionPlan.Mode == CombatLocomotionTransitionMode.FixedStart ? "固定起点" : "脚步同步")
                    .Append("\n目标速度倍率：").Append(Number(locomotionPlan.TargetSpeedMultiplier))
                    .Append("　衔接累计时间：").Append(Number(locomotionElapsed)).Append(" 秒");
                if (locomotionPlan.Mode == CombatLocomotionTransitionMode.FootstepSync)
                    text.Append("\n匹配脚：").Append(locomotionPlan.Match.sourcePhase.foot == CombatFoot.Left ? "左脚" : "右脚")
                        .Append("　阶段：").Append(locomotionPlan.Match.sourcePhase.contact ? "支撑" : "双脚腾空")
                        .Append("　来源进度：").Append(Number(locomotionPlan.Match.sourcePhase.progress))
                        .Append("\n来源接触：左脚 ").Append(locomotionPlan.Match.sourceLeftContact ? "落地" : "离地")
                        .Append("／右脚 ").Append(locomotionPlan.Match.sourceRightContact ? "落地" : "离地")
                        .Append("　目标接触：左脚 ").Append(locomotionPlan.Match.targetLeftContact ? "落地" : "离地")
                        .Append("／右脚 ").Append(locomotionPlan.Match.targetRightContact ? "落地" : "离地");
            }
            if (!HasController) text.Append("\n基础控制器：未绑定，移动状态无法衔接");
            else for (int layer = 0; layer < Math.Min(6, ControllerLayerCount); layer++)
                text.Append('\n').Append(ControllerLayerDescription(layer));
            string result = text.ToString();
            return result.Length <= 4000 ? result : result.Substring(0, 4000) + "\n…（其余移动信息未展开）";
        }

        /// <summary>Reads actual Playables only. Does not evaluate the graph, set parameters or advance time.</summary>
        public string GetDiagnosticSnapshot()
        {
            if (disposed) return "动画状态：播放驱动已释放";
            if (!animator) return "动画状态：没有绑定 Animator，无法播放角色动画";
            if (!graph.IsValid()) return "动画状态：播放图未就绪";
            var builder = new StringBuilder("动画状态 · 手动求值 Playables\n");
            builder.Append("Animator：").Append(animator.name).Append(animator.isActiveAndEnabled ? " · 已启用" : " · 未启用")
                .Append(" · 播放图有效 · 实际片段 ").Append(ActiveClipCount).Append(" 个\n");
            if (!HasController) builder.Append("基础动画：没有绑定 Animator Controller\n");
            else
            {
                builder.Append("基础控制器：").Append(previousController ? previousController.name : "未命名控制器").Append("（保留在 ControllerPlayable 中）\n");
                for (int i = 0; i < Math.Min(6, ControllerLayerCount); i++) builder.Append(ControllerLayerDescription(i)).Append('\n');
                if (ControllerLayerCount > 6) builder.Append("其余 ").Append(ControllerLayerCount - 6).Append(" 层未展开\n");
                builder.Append("基础动画参数：");
                if (ControllerParameterCount == 0) builder.Append("无");
                for (int i = 0; i < Math.Min(16, ControllerParameterCount); i++)
                {
                    var parameter = controller.GetParameter(i);
                    if (i > 0) builder.Append("、");
                    builder.Append(parameter.name).Append('＝').Append(ParameterValue(parameter.nameHash, parameter.type));
                }
                if (ControllerParameterCount > 16) builder.Append("，其余 ").Append(ControllerParameterCount - 16).Append(" 项未展开");
                builder.Append('\n');
            }
            builder.Append("战斗动画层：权重 ").Append(Number(layerWeight)).Append(" · ")
                .Append(fadingOut ? "正在淡出" : diagnosticBlendPending ? "正在混合" : "稳定播放")
                .Append(" · 遮罩：").Append(incoming >= 0 && incoming < definitions.Count && definitions[incoming]?.mask ? definitions[incoming].mask.name : "全身").Append('\n');
            int shown = 0;
            for (int i = 0; i < clips.Count; i++)
            {
                if (!clips[i].IsValid()) continue;
                shown++;
                var definition = definitions[i];
                builder.Append(i == incoming ? "当前片段：" : "混合来源：").Append(definition.displayName).Append("（").Append(definition.id).Append("） · ")
                    .Append(definition.clip ? definition.clip.name : "已释放片段").Append(" · 素材时间 ").Append(Number(clips[i].GetTime())).Append(" 秒 · 权重 ").Append(Number(weights[i]))
                    .Append(" · 动作倍率 ").Append(Number(definition.playbackSpeed)).Append("（手动采样，Playable速度 ").Append(Number(clips[i].GetSpeed())).Append("）\n");
            }
            if (shown == 0) builder.Append("战斗片段：无\n");
            builder.Append("移动衔接：").Append(string.IsNullOrEmpty(LastLocomotionReason) ? "尚未请求" : LastLocomotionReason).Append('\n').Append(LocomotionDescription());
            string result = builder.ToString();
            return result.Length <= 4000 ? result : result.Substring(0, 4000) + "\n…（其余动画信息未展开）";
        }
    }
}
