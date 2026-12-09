using System.Linq;
using UnityEngine;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] string graphActionId;
        CombatActionSet graphRevisionSet;
        CombatBehaviorTree graphRevisionTree;
        int graphSetRevision, graphTreeRevision;

        void OpenRelationshipWindow() => CombatGraphWindow.OpenRelationships(set, Selected?.id,
            timeline?.SelectionKind == CombatTimelineItem.Transition ? timeline.SelectionId : null);

        void OpenBehaviorTreeWindow() => CombatGraphWindow.OpenBehaviorTree(enemy ? enemy.behaviorTree : null, set, enemyNodeId);

        void OnGraphUndoRedo()
        {
            if (!string.IsNullOrEmpty(graphActionId))
                selected = set ? set.actions?.FindIndex(action => action != null && action.id == graphActionId) ?? -1 : -1;
            RefreshAll();
        }

        void OnGraphAssetChanged(UnityEngine.Object asset, object source)
        {
            if (source == this || source == relationships || source == behaviorTreeView || showLocomotion || assets == null) return;
            if (asset is CombatGraphDocument document && document == CombatGraphDocument.For(set))
            { RefreshList(); return; }
            var currentTree = EnemyMode && enemy ? enemy.behaviorTree : null;
            bool actionsChanged = asset && (asset == set || set && set.modules?.Any(module => module && (asset == module || asset == module.actionSet)) == true);
            if (!actionsChanged && asset != currentTree) return;
            EndCameraShotPlacement();
            RememberGraphRevisions();
            if (actionsChanged)
            {
                selected = set ? set.actions?.FindIndex(action => action != null && action.id == graphActionId) ?? -1 : -1;
                RefreshList();
            }
            RefreshSelection();
            if (asset == set) relationships?.ReloadLayout();
            Repaint();
        }

        // Existing authoring paths converge here after edits. Compare dirty revisions so
        // selecting a node does not broadcast a change or disturb another window's gesture.
        void PublishGraphEdits()
        {
            var previousSet = graphRevisionSet; var previousTree = graphRevisionTree;
            int previousSetRevision = graphSetRevision, previousTreeRevision = graphTreeRevision;
            RememberGraphRevisions();
            graphActionId = Selected?.id;
            if (set && set == previousSet && graphSetRevision != previousSetRevision) CombatGraphChanges.Publish(set, this);
            if (graphRevisionTree && graphRevisionTree == previousTree && graphTreeRevision != previousTreeRevision) CombatGraphChanges.Publish(graphRevisionTree, this);
        }

        void RememberGraphRevisions()
        {
            graphRevisionSet = set; graphSetRevision = set ? UnityEditor.EditorUtility.GetDirtyCount(set) : 0;
            graphRevisionTree = EnemyMode && enemy ? enemy.behaviorTree : null;
            graphTreeRevision = graphRevisionTree ? UnityEditor.EditorUtility.GetDirtyCount(graphRevisionTree) : 0;
        }
    }
}
