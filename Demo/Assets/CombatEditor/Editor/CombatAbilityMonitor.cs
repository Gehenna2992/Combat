using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        public CombatSandbox MonitoredWorld => preview?.World;
        public CombatActionSet MonitoredSet => set;
        public CombatActionRequestResult? RequestMonitoredAbility(string id)
        {
            if (preview?.World == null) Begin();
            if (preview?.World == null) return null;
            var result = preview.World.player.runner.RequestAbility(id);
            if (!result.Accepted) SetCombatDiagnostic("combat.ability", CombatDiagnosticEntry.Warning("ability-rejected", "技能释放", result.Reason, set));
            else { diagnostics?.ClearGroup("combat.ability"); preview.Resume(); }
            UpdateStatus(); Repaint(); return result;
        }
        public bool RequestMonitoredOpportunity(bool target, long token, string choiceId)
        {
            if (preview?.World == null) return false;
            var runner = target ? preview.World.target.runner : preview.World.player.runner;
            bool success = runner.TryExecuteOpportunity(token, choiceId, out var reason);
            if (!success) SetCombatDiagnostic("combat.opportunity", CombatDiagnosticEntry.Warning("opportunity-rejected", "动作机会", reason, set));
            else { diagnostics?.ClearGroup("combat.opportunity"); preview.Resume(); }
            UpdateStatus(); Repaint(); return success;
        }
    }

    public sealed class CombatAbilityMonitor : EditorWindow
    {
        [SerializeField] CombatWorkbench workbench;
        bool showTarget;
        Vector2 attributeScroll, effectScroll;
        Label summary;
        public static void Open(CombatWorkbench owner)
        {
            var window = GetWindow<CombatAbilityMonitor>(); window.workbench = owner;
            window.titleContent = new GUIContent("试打状态监视"); window.minSize = new Vector2(570, 360);
            window.Show(); window.RefreshSummary();
        }
        void OnEnable() => EditorApplication.update += RefreshSummary;
        void OnDisable() => EditorApplication.update -= RefreshSummary;
        public void CreateGUI()
        {
            rootVisualElement.Clear();
            var toolbar = new Toolbar(); rootVisualElement.Add(toolbar);
            var actor = new DropdownField("观察对象", new System.Collections.Generic.List<string> { "攻击方", "目标" }, showTarget ? 1 : 0);
            actor.RegisterValueChangedCallback(evt => { showTarget = evt.newValue == "目标"; RefreshSummary(); }); toolbar.Add(actor);
            toolbar.Add(new ToolbarButton(() => { if(workbench)workbench.Show(); }) { text = "返回工作台" });
            summary = new Label { name = "状态监视摘要" }; summary.style.whiteSpace = WhiteSpace.Normal;
            summary.style.marginLeft = 7; summary.style.marginTop = 6; summary.style.marginBottom = 6; rootVisualElement.Add(summary);
            var split = CombatWorkbench.Split("属性与效果监视分隔", 0, 240, TwoPaneSplitViewOrientation.Horizontal);
            rootVisualElement.Add(split);
            var attributes = new IMGUIContainer(DrawAttributes); attributes.style.flexGrow = 1; attributes.style.minWidth = 200; split.Add(attributes);
            var effects = new IMGUIContainer(DrawEffects); effects.style.flexGrow = 1; effects.style.minWidth = 250; split.Add(effects);
            RefreshSummary();
        }
        CombatSandbox.Actor Observed => workbench && workbench.MonitoredWorld != null
            ? showTarget ? workbench.MonitoredWorld.target : workbench.MonitoredWorld.player : null;
        void RefreshSummary()
        {
            if (summary == null) return;
            var actor = Observed;
            summary.text = actor == null ? "在战斗工作台点击“开始试打”，此处会实时显示状态。" :
                $"试打时钟 {actor.runner.InputTime:F2} 秒 · 当前动作 {actor.runner.Current?.Definition.displayName ?? "空闲"} · {(showTarget ? "目标" : "攻击方")}";
            Repaint();
        }
        void DrawAttributes()
        {
            var actor = Observed; if(actor==null)return;
            attributeScroll = EditorGUILayout.BeginScrollView(attributeScroll);
            EditorGUILayout.LabelField("属性", EditorStyles.boldLabel);
            var snapshot = actor.Effects.GetSnapshot();
            foreach (var pair in snapshot.Attributes)
            {
                string label = workbench.MonitoredSet?.abilityLibrary?.FindAttribute(pair.Key)?.displayName ?? AttributeName(pair.Key);
                EditorGUILayout.LabelField(new GUIContent(label, pair.Key), new GUIContent(pair.Value.ToString("0.##") + "（基础 " + snapshot.BaseAttributes[pair.Key].ToString("0.##") + "）"));
            }
            float maximumPoise = actor.runner.Responses.initialPoise;
            float recoveryRemaining = actor.runner.PoiseRecoveryRemaining;
            string poise = maximumPoise > 0 ? $"{actor.runner.Poise:0.##} / {maximumPoise:0.##}" : "未启用韧性保护";
            if (recoveryRemaining > 0) poise += $"（{recoveryRemaining:F2} 秒后回满）";
            EditorGUILayout.LabelField(new GUIContent("韧性", "削韧归零后开始计时，结束时一次回满。"), poise);
            EditorGUILayout.Space(8); EditorGUILayout.LabelField("状态标签", EditorStyles.boldLabel);
            if(snapshot.Tags.Count==0)EditorGUILayout.LabelField("当前没有状态标签");
            foreach(string tag in snapshot.Tags)EditorGUILayout.SelectableLabel(tag, GUILayout.Height(18));
            EditorGUILayout.EndScrollView();
        }
        void DrawEffects()
        {
            var actor = Observed; if(actor==null)return;
            effectScroll = EditorGUILayout.BeginScrollView(effectScroll);
            DrawLastContact();
            EditorGUILayout.LabelField("当前 Buff", EditorStyles.boldLabel);
            var snapshot = actor.Effects.GetSnapshot();
            if(snapshot.Effects.Count==0)EditorGUILayout.LabelField("当前没有持续 Buff");
            foreach(var effect in snapshot.Effects)
                EditorGUILayout.LabelField(effect.DisplayName, effect.Stacks + " 层 · " + (effect.Remaining < 0 ? "无倒计时" : $"剩余 {effect.Remaining:F2} 秒"));
            EditorGUILayout.Space(8); EditorGUILayout.LabelField("技能冷却", EditorStyles.boldLabel);
            foreach(var cooldown in actor.runner.AbilityCooldowns)
            {
                using(new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField(cooldown.DisplayName, cooldown.Remaining > 0 ? $"{cooldown.Remaining:F2} 秒" : "可释放");
                    if(!showTarget && GUILayout.Button("释放",GUILayout.Width(45)))workbench.RequestMonitoredAbility(cooldown.Id);
                }
            }
            if(!string.IsNullOrEmpty(actor.runner.LastAbilityFailure))
                EditorGUILayout.HelpBox("最近释放失败：" + actor.runner.LastAbilityFailure, MessageType.Warning);
            var opportunities = actor.runner.Opportunities;
            if (opportunities.Count > 0)
            {
                EditorGUILayout.Space(8); EditorGUILayout.LabelField("当前动作机会", EditorStyles.boldLabel);
                foreach (var opportunity in opportunities)
                {
                    EditorGUILayout.LabelField(opportunity.DisplayName, $"剩余 {opportunity.RemainingSeconds:F2} 秒 · {opportunity.RemainingExecutions} 次");
                    using (new EditorGUI.IndentLevelScope())
                    foreach (var choice in opportunity.Choices)
                    {
                        bool available = actor.runner.CanExecuteOpportunity(opportunity.Token, choice.id, out var reason);
                        using (new EditorGUILayout.HorizontalScope())
                        {
                            EditorGUILayout.LabelField(new GUIContent(choice.displayName, choice.actionId), available ? "可执行" : reason);
                            using (new EditorGUI.DisabledScope(!available))
                                if (GUILayout.Button("执行", GUILayout.Width(45))) workbench.RequestMonitoredOpportunity(showTarget, opportunity.Token, choice.id);
                        }
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }
        void DrawLastContact()
        {
            EditorGUILayout.LabelField("双角色最近一次交互", EditorStyles.boldLabel);
            var last = workbench.MonitoredWorld.LastHit;
            if (!last.HasValue) EditorGUILayout.LabelField("尚未发生攻击接触或完美闪避威胁判定");
            else
            {
                var hit = last.Value;
                EditorGUILayout.LabelField("结果", CombatText.Outcome(hit.outcome) + (hit.threatOnly ? "（近身攻击威胁）" : ""));
                EditorGUILayout.LabelField("伤害 / 资源损失", $"{hit.damage:0.##} / {hit.resourceDamage:0.##}");
                EditorGUILayout.LabelField("削韧 / 韧性耗尽", $"{hit.poiseDamage:0.##} / {(hit.poiseBroken ? "是" : "否")}");
                EditorGUILayout.LabelField("受击动作保护", hit.reactionSuppressed ? "本次保留原动作" : "本次允许受击响应");
                if (!string.IsNullOrEmpty(hit.reason))
                    EditorGUILayout.LabelField(hit.reason, EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.Space(8);
        }
        static string AttributeName(string key) => key == CombatAttributeKeys.Health ? "生命值" : key == CombatAttributeKeys.Resource ? "战斗资源" :
            key == CombatAttributeKeys.DamageMultiplier ? "造成伤害倍率" : key == CombatAttributeKeys.DamageTakenMultiplier ? "承受伤害倍率" : key;
    }
}
