using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        void RequestDeleteAction(CombatActionSet owner, string actionId)
        {
            if (!owner || set != owner || owner.actions == null) return;
            var action = owner.actions.Find(item => item != null && item.id == actionId); if (action == null) return;
            var references = CombatReferenceImpact.FindActionReferences(owner, actionId);
            if (references.Count == 0) { DeleteAction(owner, actionId); return; }
            CombatReferenceImpactWindow.Open(owner, "删除动作 · " + action.displayName, references,
                () => CombatReferenceImpact.FindActionReferences(owner, actionId),
                () => this && owner && owner.actions?.Any(item => item != null && item.id == actionId) == true,
                () =>
                {
                    // Locating a reference may switch the workbench. Confirmation always targets the captured stable ID.
                    if (set != owner) ApplyActionSet(owner, actionId);
                    DeleteAction(owner, actionId);
                });
        }

        void ShowCurrentReferenceImpact()
        {
            UnityEngine.Object asset = cameraProfileViewing ? (UnityEngine.Object)set?.cameraProfile : EnemyMode && !string.IsNullOrEmpty(enemyNodeId) ? (UnityEngine.Object)enemy?.behaviorTree :
                reactionProfileViewing ? (UnityEngine.Object)set?.reactionProfile : EnemyMode && enemyOverviewViewing ? (UnityEngine.Object)enemy : set;
            if (!cameraProfileViewing && !reactionProfileViewing && !targetSelectionViewing && !enemyOverviewViewing && string.IsNullOrEmpty(enemyNodeId) &&
                hitInspectorPage == 2 && timeline?.SelectionKind == CombatTimelineItem.Window && timeline.SelectedWindow?.kind == CombatWindowKind.Hit)
            {
                var hit = SelectedHitConfiguration();
                asset = feedbackEditorOutcome < 0 ? hit.feedback : hit.outcomeFeedbacks?.Find(item => item != null && (int)item.outcome == feedbackEditorOutcome)?.feedback;
            }
            if (!asset) return;
            if (asset == set && Selected != null && !targetSelectionViewing)
            {
                var owner = set; string id = Selected.id;
                CombatReferenceImpactWindow.Open(owner, "引用位置 · " + Selected.displayName,
                    CombatReferenceImpact.FindActionReferences(owner, id), () => CombatReferenceImpact.FindActionReferences(owner, id));
            }
            else
                CombatReferenceImpactWindow.Open(asset, "共享配置 · " + asset.name,
                    CombatReferenceImpact.FindAssetReferences(asset), () => CombatReferenceImpact.FindAssetReferences(asset));
        }

        internal static void LocateTimelineReference(CombatActionSet owner, string actionId, CombatTimelineItem kind, string itemId,
            string branchId = null, int hitPage = -1)
        {
            var window = GetWindow<CombatWorkbench>();
            if (window.combatPage == null) window.CreateGUI();
            window.SetWorkbenchPage(false); window.ApplyActionSet(owner, actionId); window.ShowEditorTab(true);
            switch (kind)
            {
                case CombatTimelineItem.Window:
                    if (string.IsNullOrEmpty(branchId) || !window.timeline.SelectBuffBranch(kind, itemId, branchId)) window.timeline.SelectWindow(itemId);
                    if (hitPage >= 0) window.SetHitInspectorPage(hitPage);
                    break;
                case CombatTimelineItem.Transition: window.timeline.SelectTransition(itemId); break;
                case CombatTimelineItem.InterruptWindow: window.timeline.SelectInterruptWindow(itemId); break;
                case CombatTimelineItem.Buff: window.timeline.SelectBuff(itemId); break;
                case CombatTimelineItem.Sustain: window.timeline.SelectSustain(); break;
                case CombatTimelineItem.Tracking: window.timeline.SelectTracking(itemId); break;
                case CombatTimelineItem.Activation: window.timeline.SelectActivation(); break;
                default: window.ShowActionOverview(); break;
            }
            window.timeline.RevealSelection(); window.Show();
        }

        internal static void LocateReactionReference(CombatActionSet owner)
        {
            var window = GetWindow<CombatWorkbench>();
            if (window.combatPage == null) window.CreateGUI();
            window.SetWorkbenchPage(false); window.ApplyActionSet(owner, null); window.ShowReactionProfile(); window.Show();
        }
    }
}
