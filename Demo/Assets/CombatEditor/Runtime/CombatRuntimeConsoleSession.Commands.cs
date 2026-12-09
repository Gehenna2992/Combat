using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatEditor
{
    public enum CombatRuntimeConsoleView
    {
        All, Attack, Buff, Animation, EnemyAI, Input, Combo, Ability, Cooldown,
        Hit, Defense, Attribute, Tag, Movement, Blackboard, Feedback, Sustain, Speed
    }

    public sealed partial class CombatRuntimeConsoleSession
    {
        sealed class CommandDefinition
        {
            internal readonly string name, title, group, description, example;
            internal readonly string[] aliases;
            internal readonly CombatRuntimeConsoleView? view;
            internal CommandDefinition(string name, string title, string group, string description, string example,
                CombatRuntimeConsoleView? view, params string[] aliases)
            { this.name = name; this.title = title; this.group = group; this.description = description; this.example = example; this.view = view; this.aliases = aliases; }
        }

        static readonly CommandDefinition[] commands =
        {
            new CommandDefinition("CharactorInfo", "角色全部信息", "总览", "汇总输入、动作、技能、攻防、Buff、动画、移动衔接、表现与行为树。", "CharactorInfo", CombatRuntimeConsoleView.All, "characterinfo", "角色信息", "角色"),
            new CommandDefinition("CharactorAttack", "攻击与连招", "输入与动作", "查看从输入到动作执行的完整过程、派生与未执行原因。", "CharactorAttack", CombatRuntimeConsoleView.Attack, "characterattack", "attack", "攻击", "连招", "攻击信息"),
            new CommandDefinition("Input", "输入", "输入与动作", "查看收到的按键、手势、方向、组合键及输入消费状态。", "Input", CombatRuntimeConsoleView.Input, "inputs", "输入", "输入缓存"),
            new CommandDefinition("Combo", "连招记忆", "输入与动作", "查看连招段数、记忆保留与清除，以及连招动作的请求和执行。", "Combo", CombatRuntimeConsoleView.Combo, "连招记忆", "连招段数"),
            new CommandDefinition("Sustain", "持续维持", "输入与动作", "查看格挡或蓄力的维持阶段、循环、输入退出与蓄力等级。", "Sustain", CombatRuntimeConsoleView.Sustain, "持续维持", "蓄力", "维持"),
            new CommandDefinition("Ability", "技能", "技能与状态", "查看技能身份、配置消耗、冷却、实际启动与失败原因。快照不会重新执行启动条件。", "Ability", CombatRuntimeConsoleView.Ability, "skill", "技能", "技能启动"),
            new CommandDefinition("Cooldown", "冷却", "技能与状态", "查看全部技能的冷却余量、冷却开始与结束。", "Cooldown", CombatRuntimeConsoleView.Cooldown, "cd", "冷却", "技能冷却"),
            new CommandDefinition("Buff", "Buff与属性", "技能与状态", "查看Buff实例、层数、施加和失效，以及属性、标签和规则条件变化。", "Buff", CombatRuntimeConsoleView.Buff, "buff信息", "效果"),
            new CommandDefinition("Attribute", "属性", "技能与状态", "查看基础值与有效值、资源消耗及Buff造成的属性变化。", "Attribute", CombatRuntimeConsoleView.Attribute, "attributes", "属性", "角色属性"),
            new CommandDefinition("Tags", "标签", "技能与状态", "查看当前有效标签及标签获得、失去。", "Tags", CombatRuntimeConsoleView.Tag, "tag", "标签", "状态标签"),
            new CommandDefinition("Hit", "命中", "命中与防御", "查看已提交的攻击结算：结果、伤害、命中窗口与接触位置；重复接触不会重复打印。", "Hit", CombatRuntimeConsoleView.Hit, "命中", "命中判定"),
            new CommandDefinition("Defense", "防御", "命中与防御", "查看格挡、弹反、完美闪避、受击结算、韧性与硬直原因。", "Defense", CombatRuntimeConsoleView.Defense, "防御", "受击", "格挡", "弹反", "完美闪避"),
            new CommandDefinition("Feedback", "打击表现", "命中与防御", "查看卡肉、时间轴音效和特效调度，以及角色实际播放或挂点失败。记录会区分调度与播放。", "Feedback", CombatRuntimeConsoleView.Feedback, "presentation", "打击表现", "表现", "音效", "特效"),
            new CommandDefinition("Anim", "动画", "动画与移动", "查看实际Animator控制器状态、参数、Playables片段、权重和混合。", "Anim", CombatRuntimeConsoleView.Animation, "animation", "动画", "动画信息"),
            new CommandDefinition("Locomotion", "移动衔接", "动画与移动", "查看移动衔接规则、脚步相位、目标切入时间与请求失败原因。", "Locomotion", CombatRuntimeConsoleView.Movement, "move", "movement", "移动", "移动衔接", "脚步同步"),
            new CommandDefinition("Speed", "移动速度", "动画与移动", "查看玩家当前实际水平移动速度（米/秒），持续记录速度变化。默认选择玩家；可指定角色编号或名称。关闭Console后仍记录，使用 /Speed off 停止。", "Speed", CombatRuntimeConsoleView.Speed, "速度", "移动速度"),
            new CommandDefinition("EnemyAI", "敌人行为树", "敌人决策", "查看实际节点路径、状态、决策原因、动作请求与黑板。", "EnemyAI", CombatRuntimeConsoleView.EnemyAI, "ai", "敌人ai", "敌人行为", "行为树"),
            new CommandDefinition("Blackboard", "黑板", "敌人决策", "查看行为树黑板变量、实际写入、写入失败与重置。", "Blackboard", CombatRuntimeConsoleView.Blackboard, "黑板", "黑板变量"),
            new CommandDefinition("Snapshot", "快照", "控制台工具", "补打当前范围状态，保持当前角色和范围。", "Snapshot", null, "状态", "快照"),
            new CommandDefinition("Off", "停止", "控制台工具", "停止跟踪并恢复各来源原来的诊断开关。任意查看命令加off也可停止。", "Off", null, "停止"),
            new CommandDefinition("Characters", "角色列表", "控制台工具", "列出已注册角色和编号；重名角色请用编号选择。", "Characters", null, "角色列表"),
            new CommandDefinition("Clear", "清空", "控制台工具", "清空已有显示记录；继续跟踪新事件。", "Clear", null, "清空"),
            new CommandDefinition("Close", "关闭", "控制台工具", "关闭窗口，仍在后台记录；用Off停止。", "Close", null, "关闭"),
            new CommandDefinition("Help", "帮助", "控制台工具", "按用途显示指令；可查询命令、中文别名、分组或关键词。", "Help 防御", null, "帮助")
        };

        static CommandDefinition FindCommand(string key) => commands.FirstOrDefault(command =>
            string.Equals(command.name, key, StringComparison.OrdinalIgnoreCase) ||
            command.aliases.Any(alias => string.Equals(alias, key, StringComparison.OrdinalIgnoreCase)));

        public CombatRuntimeConsoleView View { get; private set; }
        public static string ViewName(CombatRuntimeConsoleView view) => commands.First(command => command.view == view).title;
        static string ViewCommand(CombatRuntimeConsoleView view) => commands.First(command => command.view == view).name;
        static CombatRuntimeTopic ViewTopic(CombatRuntimeConsoleView view)
        {
            switch (view)
            {
                case CombatRuntimeConsoleView.All: return CombatRuntimeTopic.All;
                case CombatRuntimeConsoleView.Buff: case CombatRuntimeConsoleView.Attribute: case CombatRuntimeConsoleView.Tag: return CombatRuntimeTopic.Buff;
                case CombatRuntimeConsoleView.Animation: case CombatRuntimeConsoleView.Movement: case CombatRuntimeConsoleView.Speed: return CombatRuntimeTopic.Animation;
                case CombatRuntimeConsoleView.EnemyAI: case CombatRuntimeConsoleView.Blackboard: return CombatRuntimeTopic.EnemyAI;
                default: return CombatRuntimeTopic.Attack;
            }
        }
        static bool RequiresBrain(CombatRuntimeConsoleView view) => view == CombatRuntimeConsoleView.EnemyAI || view == CombatRuntimeConsoleView.Blackboard;
        static CombatRuntimeDiagnosticCategory ViewCategory(CombatRuntimeConsoleView view)
        {
            switch (view)
            {
                case CombatRuntimeConsoleView.Input: return CombatRuntimeDiagnosticCategory.Input;
                case CombatRuntimeConsoleView.Combo: return CombatRuntimeDiagnosticCategory.Combo;
                case CombatRuntimeConsoleView.Ability: return CombatRuntimeDiagnosticCategory.Ability;
                case CombatRuntimeConsoleView.Cooldown: return CombatRuntimeDiagnosticCategory.Cooldown;
                case CombatRuntimeConsoleView.Hit: return CombatRuntimeDiagnosticCategory.Hit;
                case CombatRuntimeConsoleView.Defense: return CombatRuntimeDiagnosticCategory.Defense;
                case CombatRuntimeConsoleView.Attribute: return CombatRuntimeDiagnosticCategory.Attribute;
                case CombatRuntimeConsoleView.Tag: return CombatRuntimeDiagnosticCategory.Tag;
                case CombatRuntimeConsoleView.Movement: case CombatRuntimeConsoleView.Speed: return CombatRuntimeDiagnosticCategory.Movement;
                case CombatRuntimeConsoleView.Blackboard: return CombatRuntimeDiagnosticCategory.Blackboard;
                case CombatRuntimeConsoleView.Feedback: return CombatRuntimeDiagnosticCategory.Feedback;
                case CombatRuntimeConsoleView.Sustain: return CombatRuntimeDiagnosticCategory.Sustain;
                default: return CombatRuntimeDiagnosticCategory.All;
            }
        }
        bool IncludesRecord(CombatRuntimeTopic topic, CombatRuntimeDiagnosticCategory category)
            => View != CombatRuntimeConsoleView.Speed && Includes(topic) &&
                (ViewCategory(View) == CombatRuntimeDiagnosticCategory.All || (ViewCategory(View) & category) != 0);

        void PrintHelp(string argument)
        {
            string query = argument.Trim().TrimStart('\\', '/');
            var exact = FindCommand(query);
            if (exact != null)
            {
                Add(CombatRuntimeDiagnosticSeverity.Information, "\\" + exact.name + " · " + exact.title + "\n" + exact.description +
                    "\n用法：\\" + exact.name + (exact.view.HasValue ? " [角色编号或名称]；\\" + exact.name + " off 停止" : exact.name == "Help" ? " [命令／分组／关键词]" : "") +
                    "\n别名：" + string.Join("、", exact.aliases) + "\n示例：\\" + exact.example);
                return;
            }
            var matches = commands.Where(command => query.Length == 0 ||
                (command.name + " " + command.title + " " + command.group + " " + command.description + " " + string.Join(" ", command.aliases))
                    .IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 0)
            { Add(CombatRuntimeDiagnosticSeverity.Warning, "没有与「" + query + "」匹配的指令。使用 \\Help 查看全部分组。"); return; }
            foreach (var group in matches.GroupBy(command => command.group))
                Add(CombatRuntimeDiagnosticSeverity.Information, group.Key + "\n" + string.Join("\n", group.Select(command =>
                    "\\" + command.name + "（" + command.title + "）：" + command.description)));
            Add(CombatRuntimeDiagnosticSeverity.Information,
                "查看命令会打印快照并持续跟踪；可加编号或名称，如 \\Hit 1234。每次切换一个角色和范围，已有记录保留。\n" +
                "关闭窗口仍记录，使用 \\Off 停止。支持中英文别名、大小写、\\或/前缀；Charactor与Character拼写均可用。\n" +
                "用 \\Help 命令 查看详细说明，例如 \\Help 技能；也可搜索分组或关键词，例如 \\Help 动画与移动。");
        }
    }
}
