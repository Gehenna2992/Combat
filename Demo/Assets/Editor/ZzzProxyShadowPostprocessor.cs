using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class ZzzProxyShadowPostprocessor : AssetPostprocessor
{
    private const string ProxyShadowMaterial = "MAT_CharacterProxyShadow";

    private void OnPostprocessModel(GameObject root)
    {
        if (!assetPath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase))
            return;

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer))
                continue;

            var materials = renderer.sharedMaterials;
            if (materials.Length > 0 && Array.TrueForAll(materials, IsProxyShadowMaterial))
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
        }
    }

    private static bool IsProxyShadowMaterial(Material material)
    {
        return material != null && material.name == ProxyShadowMaterial;
    }
}
