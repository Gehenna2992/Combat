namespace CombatEditor
{
    public sealed partial class CombatActionRunner
    {
        /// <summary>The currently associated behavior tree, for read-only diagnostics.</summary>
        public CombatEnemyBrain EnemyBrain { get; internal set; }
    }
}
