using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] CombatPaneLayout combatPaneLayout, enemyPaneLayout;
        readonly List<CombatPaneLayoutBinding> paneLayouts = new List<CombatPaneLayoutBinding>();
        // Tests use an isolated preference scope; regular windows share project-local layout preferences.
        [NonSerialized] string layoutPersistenceScope = "workbench";
        string PaneLayoutScope(string page) => (layoutPersistenceScope ?? "workbench") + "." + page;
        CombatPaneLayout CurrentPaneLayout
        {
            get
            {
                if (showEnemy) return enemyPaneLayout ??= CombatPaneLayout.Load(PaneLayoutScope("enemy"));
                return combatPaneLayout ??= CombatPaneLayout.Load(PaneLayoutScope("combat"));
            }
        }

        void BindPaneLayouts()
        {
            foreach (string name in new[] { "列表分隔", "配置分隔", "预览分隔" })
                paneLayouts.Add(new CombatPaneLayoutBinding(combatPage.Q<TwoPaneSplitView>(name),
                    () => CurrentPaneLayout, () => !showLocomotion,
                    () => CurrentPaneLayout.Save(PaneLayoutScope(showEnemy ? "enemy" : "combat"))));
        }

        void RestorePaneLayouts() { foreach (var binding in paneLayouts) binding.Restore(immediately: true); }
        void FinishPaneResizes() { foreach (var binding in paneLayouts) binding.FinishResize(); }
        void ReleasePaneLayouts()
        {
            foreach (var binding in paneLayouts) binding.Dispose();
            paneLayouts.Clear();
        }
    }
}
