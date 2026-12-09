using System;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

internal sealed class JaneDoeUrpMaterialPostprocessor : AssetPostprocessor
{
    public override uint GetVersion() => 1;

    private void OnPreprocessMaterialDescription(
        MaterialDescription description, Material material, AnimationClip[] clips)
    {
        if (!string.Equals(Path.GetFileName(assetPath), "Avatar_Female_Size03_JaneDoe.fbx",
                StringComparison.OrdinalIgnoreCase))
            return;

        if (material.name != "MAT_JaneDoe_Hair_T" && material.name != "MAT_JaneDoe_Body_2")
            return;

        if (material.shader == null || material.shader.name != "Universal Render Pipeline/Lit")
            return;

        // URP's FBX importer enables the source emission tint without an emission mask.
        material.SetColor("_EmissionColor", Color.black);
        material.DisableKeyword("_EMISSION");
        material.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
    }
}
