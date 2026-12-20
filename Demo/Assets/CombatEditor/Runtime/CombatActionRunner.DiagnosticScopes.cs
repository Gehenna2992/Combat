using System;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        public CombatHitResult? LastOutgoingHit { get; private set; }
        public CombatHitResult? LastIncomingHit { get; private set; }

        bool DiagnosticEnabled(CombatRuntimeDiagnosticCategory category)
            => (EnabledDiagnosticCategories & category) != 0;

        bool IsDiagnosticAbility(string actionId)
            => abilitiesByAction.ContainsKey(actionId ?? "") ||
                definitions.TryGetValue(actionId ?? "", out var action) && action.skill?.enabled == true;

        CombatRuntimeDiagnosticCategory InferDiagnosticCategory(CombatTraceKind kind, string actionId, CombatRuntimeTopic topic)
        {
            if (topic != CombatRuntimeTopic.Attack) return CombatRuntimeDiagnosticCategory.None;
            var result = kind == CombatTraceKind.Input || kind == CombatTraceKind.RuleSkipped
                ? CombatRuntimeDiagnosticCategory.Input : CombatRuntimeDiagnosticCategory.None;
            if (!definitions.TryGetValue(actionId ?? "", out var action)) return result;
            if (!string.IsNullOrEmpty(action.comboGroupId)) result |= CombatRuntimeDiagnosticCategory.Combo;
            if (IsDiagnosticAbility(actionId)) result |= CombatRuntimeDiagnosticCategory.Ability;
            if (action.sustain?.enabled == true) result |= CombatRuntimeDiagnosticCategory.Sustain;
            return result;
        }

        void AdvanceAbilityCooldownDiagnostics(double previousTime)
        {
            if (!DiagnosticEnabled(CombatRuntimeDiagnosticCategory.Cooldown)) return;
            foreach (var cooldown in cooldowns)
            {
                if (cooldown.Value <= previousTime || cooldown.Value > InputTime) continue;
                abilitiesById.TryGetValue(cooldown.Key, out var ability);
                RecordDiagnostic(CombatTraceKind.Diagnostic, ability?.actionId, cooldown.Key, 0, 0,
                    "技能冷却结束：「" + (ability?.displayName ?? cooldown.Key) + "」（" + cooldown.Key + "）可以再次尝试释放；仍需满足资源与启动条件。",
                    category: CombatRuntimeDiagnosticCategory.Cooldown);
            }
        }

        internal void RecordCommittedContact(CombatHitResult hit, CombatActionInstance action, CombatReactionRole role)
        {
            if (role == CombatReactionRole.Attacker) LastOutgoingHit = hit;
            else LastIncomingHit = hit;
            var category = role == CombatReactionRole.Attacker ? CombatRuntimeDiagnosticCategory.Hit :
                CombatRuntimeDiagnosticCategory.Hit | CombatRuntimeDiagnosticCategory.Defense;
            if (!DiagnosticEnabled(category)) return;
            bool unavailableSource = role == CombatReactionRole.Attacker && action?.Serial != hit.attackSerial;
            // A resolved contact may arrive after its originating attack was replaced. Its serial
            // belongs to the hit result; never attribute it to the participant's new action.
            var context = unavailableSource ? null : action;
            long instanceSerial = role == CombatReactionRole.Attacker ? hit.attackSerial : action?.Serial ?? 0;
            RecordDiagnostic(CombatTraceKind.Diagnostic, context?.Definition.id, hit.windowId,
                context?.RequestId ?? 0, instanceSerial,
                (role == CombatReactionRole.Attacker ? "攻击接触已结算：" : "受到攻击已结算：") + HitDiagnosticText(hit) +
                (unavailableSource ? "\n来源动作上下文已不可用；此记录仍归属上述攻击执行编号。" : ""),
                category: category);
        }

        static string Number(float value) => value.ToString("F3", CultureInfo.InvariantCulture);
        static string VectorDiagnosticText(UnityEngine.Vector3 value)
            => "(" + Number(value.x) + ", " + Number(value.y) + ", " + Number(value.z) + ")";

        static string HitDiagnosticText(CombatHitResult hit)
            => CombatText.Outcome(hit.outcome) + "；伤害 " + Number(hit.damage) + "；格挡资源消耗 " + Number(hit.resourceDamage) +
                "；削韧 " + Number(hit.poiseDamage) + (hit.poiseBroken ? "（韧性已击破）" : "") +
                "\n攻击执行编号：" + hit.attackSerial + "　命中窗口：" + hit.windowId +
                "　方向：" + DirectionDiagnosticText(hit.direction) + "　强度：" + StrengthDiagnosticText(hit.strength) +
                "\n接触位置：" + VectorDiagnosticText(hit.point) + "　接触法线：" + VectorDiagnosticText(hit.normal) +
                "\n判定原因：" + hit.reason +
                (hit.threatOnly ? "\n本次为近身威胁检测。" : "") +
                "\n受击动作：" + (hit.reactionSuppressed ? "本次保留原动作" : hit.skipHitReaction ? "命中窗口设置为跳过" : "按响应配置处理") +
                "　击退距离：" + Number(hit.knockbackDistance) + " 米　击退时间：" + Number(hit.knockbackDuration) + " 秒　攻击方弹反硬直：" + Number(hit.parryAttackerStun) + " 秒";

        static string DirectionDiagnosticText(CombatHitDirection direction)
        {
            switch (direction)
            {
                case CombatHitDirection.Front: return "前方";
                case CombatHitDirection.Back: return "后方";
                case CombatHitDirection.Left: return "左方";
                case CombatHitDirection.Right: return "右方";
                default: return "任意";
            }
        }

        static string StrengthDiagnosticText(CombatAttackStrength strength)
            => strength == CombatAttackStrength.Heavy ? "重击" : strength == CombatAttackStrength.Launch ? "击飞" : "轻击";

        public string GetHitDiagnosticSnapshot()
            => "最近攻击接触：" + (LastOutgoingHit.HasValue ? "\n" + HitDiagnosticText(LastOutgoingHit.Value) : "尚无已结算接触") +
                "\n最近受到攻击：" + (LastIncomingHit.HasValue ? "\n" + HitDiagnosticText(LastIncomingHit.Value) : "尚无已结算接触") +
                "\n以上为最后一次真实接触的结算结果；未接触敌人的挥空不会产生接触记录。";

        public string GetDefenseDiagnosticSnapshot()
        {
            var text = new StringBuilder("当前防御状态\n");
            text.Append("生命：").Append(Number(Effects.GetBase(CombatAttributeKeys.Health))).Append("　格挡资源：").Append(Number(Resource))
                .Append("　韧性：").Append(Number(Poise)).Append("／").Append(Number(MaximumPoise));
            float recoveryRemaining = PoiseRecoveryRemaining;
            if (recoveryRemaining > 0) text.Append("（").Append(Number(recoveryRemaining)).Append(" 秒后回满）");
            text.Append("\n受击硬直：").Append(Number(ResponseLockRemaining)).Append(" 秒　卡肉：").Append(Number(FreezeRemaining)).Append(" 秒")
                .Append("\n无敌：").Append(Effects.HasTag(CombatTags.Invulnerable) ? "有效" : "未持有")
                .Append("　霸体窗口：").Append(States.Has(CombatWindowKind.SuperArmor) ? "有效" : "未开放")
                .Append("　霸体标签：").Append(string.IsNullOrEmpty(Responses.superArmorTag) ? "未配置" : Responses.superArmorTag)
                .Append(Effects.HasTag(Responses.superArmorTag) ? "（已持有）" : "（未持有）");
            foreach (var window in States.ActiveArmor)
            {
                var settings = window.settings;
                text.Append("\n").Append(window.name).Append("　最高强度：").Append(StrengthDiagnosticText(settings.maximumStrength));
                if (settings.armorMode == CombatArmorMode.HitCount)
                    text.Append("　距离破霸还需命中 ").Append(window.hitsLeft).Append(" 次");
                else if (settings.armorMode == CombatArmorMode.Poise)
                    text.Append("　窗口韧性：").Append(Number(window.poiseLeft)).Append("／").Append(Number(settings.armorPoise));
                else text.Append("　无限霸体");
            }
            foreach (var kind in new[] { CombatWindowKind.Block, CombatWindowKind.Parry, CombatWindowKind.PerfectDodge })
            {
                string name = kind == CombatWindowKind.Block ? "格挡" : kind == CombatWindowKind.Parry ? "弹反" : "完美闪避";
                if (!States.Has(kind)) { text.Append("\n").Append(name).Append("窗口：未开放"); continue; }
                int displayed = 0, omitted = 0;
                foreach (var window in States.Windows(kind))
                {
                    if (displayed++ >= 16) { omitted++; continue; }
                    var defense = window?.defense;
                    text.Append("\n").Append(name).Append("窗口：").Append(window?.displayName ?? window?.id ?? "外部状态")
                        .Append("　角度：").Append(Number(defense?.angle ?? 120)).Append("°　最大强度：")
                        .Append(StrengthDiagnosticText(defense?.maximumStrength ?? CombatAttackStrength.Launch))
                        .Append("　削血比例：").Append(Number(defense?.blockedDamageMultiplier ?? 0))
                        .Append("　格挡资源倍率：").Append(Number(defense?.resourceMultiplier ?? 1));
                    if (kind == CombatWindowKind.Parry) text.Append("　攻击方硬直：").Append(Number(defense?.parryAttackerStun ?? .2f)).Append(" 秒");
                    if (kind == CombatWindowKind.PerfectDodge) text.Append("　近身威胁半径：").Append(Number(defense?.perfectDodgeThreatRadius ?? 0));
                }
                if (omitted > 0) text.Append("\n其余 ").Append(omitted).Append(" 个有效").Append(name).Append("窗口未展开。");
            }
            text.Append("\n完美闪避近身判定：").Append(CombatHitResolver.CanPerfectDodgeThreat(this) ? "可判定" : "需要同时持有完美闪避窗口与无敌状态");
            if (LastIncomingHit.HasValue) text.Append("\n最近防御结果：\n").Append(HitDiagnosticText(LastIncomingHit.Value));
            return text.ToString();
        }

        public string GetAbilityDiagnosticSnapshot()
        {
            var text = new StringBuilder("技能启动配置与运行状态\n");
            var identities = abilitiesById.Values.OrderBy(item => item.id, StringComparer.Ordinal).Take(32).ToList();
            if (identities.Count == 0) text.Append("当前动作集中没有技能身份配置。");
            foreach (var ability in identities)
            {
                if (!definitions.TryGetValue(ability.actionId ?? "", out var action)) continue;
                var costs = action.skill?.enabled == true ? action.skill.costs : null;
                text.Append(ability.displayName).Append("（").Append(ability.id).Append("）→ 动作 ").Append(action.id)
                    .Append("\n  冷却剩余：").Append(Number(CooldownRemaining(ability.id))).Append(" 秒；配置冷却：")
                    .Append(Number(action.skill?.enabled == true ? action.skill.cooldown : 0)).Append(" 秒")
                    .Append("\n  消耗：").Append(costs == null || costs.Count == 0 ? "无" : string.Join("；", costs.Select(cost =>
                        Effects.GetAttributeDisplayName(cost.attributeId) + " " + Number(cost.amount) + "（基础余额 " + Number(Effects.GetBase(cost.attributeId)) + "）")))
                    .Append("\n  启动条件：").Append(action.skill?.enabled == true ? action.skill.conditions.Count : 0)
                    .Append(" 项；动作所属当前模组：").Append(IsActionAvailable(action.id, ActiveModuleId) ? "是" : "否").Append('\n');
            }
            if (abilitiesById.Count > 32) text.Append("其余 ").Append(abilitiesById.Count - 32).Append(" 项未展开。\n");
            text.Append("最近技能启动失败：").Append(string.IsNullOrEmpty(LastAbilityFailure) ? "无" : LastAbilityFailure)
                .Append("\n快照展示已编译配置与真实失败记录，不重新执行启动条件；冷却结束仍需满足资源、条件与打断窗口。");
            return text.ToString();
        }

        public string GetSustainDiagnosticSnapshot()
        {
            var action = Current;
            var sustain = action?.Definition.sustain;
            var text = new StringBuilder("持续维持与蓄力状态\n");
            if (sustain?.enabled != true) text.Append("当前动作未启用持续维持段。");
            else
            {
                text.Append("动作：").Append(action.Definition.displayName).Append("　阶段：")
                    .Append(action.Phase == CombatActionPhase.Sustain ? "维持" : action.Phase == CombatActionPhase.Exit ? "退出" : "进入")
                    .Append("\n维持方式：").Append(sustain.mode == CombatSustainMode.WhileHeld ? "按住保持" : "连点续时")
                    .Append("　按键：").Append(sustain.inputKey).Append("　当前按住：").Append(Inputs.IsPressed(sustain.inputKey) ? "是" : "否")
                    .Append("\n维持区间：").Append(Number(sustain.start)).Append("～").Append(Number(sustain.end)).Append(" 秒")
                    .Append("　累计维持：").Append(Number(action.SustainTime)).Append(" 秒　循环次数：").Append(action.SustainLoops)
                    .Append("\n蓄力：").Append(Number(action.ChargeSeconds)).Append(" 秒／").Append(action.ChargeLevel).Append(" 级")
                    .Append("　每秒资源消耗：").Append(Number(sustain.resourcePerSecond))
                    .Append("\n最大维持时间：").Append(sustain.maximumSeconds > 0 ? Number(sustain.maximumSeconds) + " 秒" : "未设上限");
                if (sustain.mode == CombatSustainMode.RepeatPress)
                    text.Append("　续时剩余：").Append(Number(Math.Max(0, action.sustainDeadline - action.SustainTime))).Append(" 秒");
            }
            if (!string.IsNullOrEmpty(LastSustainResult.ActionId))
                text.Append("\n最近退出：").Append(LastSustainResult.ActionId).Append("；").Append(LastSustainResult.Reason)
                    .Append("；累计 ").Append(Number(LastSustainResult.SustainSeconds)).Append(" 秒／").Append(LastSustainResult.ChargeLevel).Append(" 级");
            return text.ToString();
        }

        void RecordPresentationDispatch(CombatActionInstance instance, string cueId, string message)
        {
            RecordDiagnostic(CombatTraceKind.Diagnostic, instance.Definition.id, cueId, instance.RequestId, instance.Serial,
                message, category: CombatRuntimeDiagnosticCategory.Feedback);
        }

        internal void RecordSupplementalDiagnostic(CombatRuntimeDiagnosticCategory category, CombatActionInstance instance,
            string cueId, string message, CombatRuntimeDiagnosticSeverity severity = CombatRuntimeDiagnosticSeverity.Information)
        {
            if (!DiagnosticEnabled(category)) return;
            RecordDiagnostic(CombatTraceKind.Diagnostic, instance?.Definition.id, cueId, instance?.RequestId ?? 0,
                instance?.Serial ?? 0, message, severityOverride: severity, category: category);
        }
    }
}
