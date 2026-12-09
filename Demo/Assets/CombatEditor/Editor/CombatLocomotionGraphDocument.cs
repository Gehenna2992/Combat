using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    // Authoring positions and camera framing never change the executable movement profile.
    public sealed class CombatLocomotionGraphDocument : ScriptableObject
    {
        [Serializable] public sealed class NodePosition
        {
            public string stateId;
            public Vector2 position;
        }

        [HideInInspector] public string profileGuid;
        [HideInInspector] public List<NodePosition> positions = new List<NodePosition>();
        [HideInInspector] public bool hasView;
        [HideInInspector] public float zoom = 1;
        [HideInInspector] public Vector2 pan;

        public bool TryGetPosition(string id, out Vector2 position)
        {
            var saved = positions?.FirstOrDefault(item => item != null && item.stateId == id);
            position = saved == null ? Vector2.zero : saved.position;
            return saved != null;
        }

        public static string PathFor(CombatLocomotionProfile profile)
        {
            string assetPath = profile ? AssetDatabase.GetAssetPath(profile) : "";
            string guid = string.IsNullOrEmpty(assetPath) ? "" : AssetDatabase.AssetPathToGUID(assetPath);
            return string.IsNullOrEmpty(guid) ? "" : "Assets/CombatEditor/EditorData/LocomotionGraphs/" + guid + ".asset";
        }

        public static CombatLocomotionGraphDocument For(CombatLocomotionProfile profile, bool create = false)
        {
            string path = PathFor(profile);
            if (string.IsNullOrEmpty(path)) return null;
            var document = AssetDatabase.LoadAssetAtPath<CombatLocomotionGraphDocument>(path);
            if (document || !create) return document;
            EnsureFolder("Assets/CombatEditor", "EditorData");
            EnsureFolder("Assets/CombatEditor/EditorData", "LocomotionGraphs");
            document = CreateInstance<CombatLocomotionGraphDocument>();
            document.name = profile.displayName + "移动关系图布局";
            document.profileGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(profile));
            AssetDatabase.CreateAsset(document, path);
            return document;
        }

        static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder(parent + "/" + name)) AssetDatabase.CreateFolder(parent, name);
        }
    }
}
