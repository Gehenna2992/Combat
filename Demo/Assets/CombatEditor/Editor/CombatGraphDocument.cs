using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    // Editor geometry is intentionally stored outside the executable action asset.
    public sealed class CombatGraphDocument : ScriptableObject
    {
        [Serializable] public sealed class NodePosition
        {
            public string actionId;
            public Vector2 position;
        }

        [HideInInspector] public string actionSetGuid;
        [HideInInspector] public List<NodePosition> positions = new List<NodePosition>();
        [HideInInspector] public bool hasView;
        [HideInInspector] public float zoom = 1;
        [HideInInspector] public Vector2 pan;
        // List presentation belongs to the editor layout, never the runtime action order.
        [HideInInspector] public List<string> actionListOrder = new List<string>();
        [HideInInspector] public List<string> collapsedActionCategories = new List<string>();

        public bool TryGetPosition(string id, out Vector2 position)
        {
            var saved = positions.FirstOrDefault(item => item.actionId == id);
            position = saved == null ? Vector2.zero : saved.position;
            return saved != null;
        }

        public static string PathFor(CombatActionSet set)
        {
            string assetPath = set ? AssetDatabase.GetAssetPath(set) : "";
            string guid = string.IsNullOrEmpty(assetPath) ? "" : AssetDatabase.AssetPathToGUID(assetPath);
            return string.IsNullOrEmpty(guid) ? "" : "Assets/CombatEditor/EditorData/Graphs/" + guid + ".asset";
        }

        public static CombatGraphDocument For(CombatActionSet set, bool create = false)
        {
            string path = PathFor(set);
            if (string.IsNullOrEmpty(path)) return null;
            var document = AssetDatabase.LoadAssetAtPath<CombatGraphDocument>(path);
            if (document || !create) return document;
            EnsureFolder("Assets/CombatEditor", "EditorData");
            EnsureFolder("Assets/CombatEditor/EditorData", "Graphs");
            document = CreateInstance<CombatGraphDocument>();
            document.name = set.displayName + "关系图布局";
            document.actionSetGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(set));
            AssetDatabase.CreateAsset(document, path);
            return document;
        }

        static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder(parent + "/" + name)) AssetDatabase.CreateFolder(parent, name);
        }
    }
}
