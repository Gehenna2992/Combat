using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CombatEditor.Authoring
{
    // Rebuild controller proofs immediately before the profiles enter a player build.
    // Unused authoring drafts do not prevent a build of an unrelated scene.
    public sealed class CombatLocomotionBuildValidation : IPreprocessBuildWithReport, IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var paths = AssetDatabase.FindAssets("t:CombatLocomotionProfile")
                .Concat(AssetDatabase.FindAssets("t:CombatActionSet"))
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => path.IndexOf("/Resources/", StringComparison.OrdinalIgnoreCase) >= 0);
            ValidatePaths(paths);
        }

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // This callback also runs when entering play mode; the runtime driver performs
            // editor validation itself there, without writing asset files.
            if (report == null || string.IsNullOrEmpty(scene.path)) return;
            ValidatePaths(AssetDatabase.GetDependencies(scene.path, true));
            foreach (var root in scene.GetRootGameObjects())
                foreach (var actor in root.GetComponentsInChildren<CombatActionActor>(true)) PrepareMotion(actor);
        }

        public static void ValidatePaths(IEnumerable<string> paths)
        {
            // A Resources moveset can reference a profile stored outside Resources.
            // Follow supplied build roots so their controller proofs are serialized too.
            var roots = paths?.Where(path => !string.IsNullOrEmpty(path)).Distinct().ToArray() ?? Array.Empty<string>();
            if (roots.Length == 0) return;
            var dependencies = AssetDatabase.GetDependencies(roots, true).Distinct().ToArray();
            foreach (var path in dependencies)
            {
                var profile = AssetDatabase.LoadAssetAtPath<CombatLocomotionProfile>(path);
                if (!profile) continue;
                var errors = CombatLocomotionControllerValidation.Validate(profile);
                if (errors.Count != 0)
                    throw new BuildFailedException("移动状态绑定校验失败：" + path + "\n" + string.Join("\n", errors));
                AssetDatabase.SaveAssetIfDirty(profile);
            }
            foreach (var path in dependencies)
            {
                if (!path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab) continue;
                foreach (var actor in prefab.GetComponentsInChildren<CombatActionActor>(true)) PrepareMotion(actor);
            }
        }

        static void PrepareMotion(CombatActionActor actor)
        {
            if (!actor.actionSet) return;
            var animator = actor.animator ? actor.animator : actor.GetComponentInChildren<Animator>(true);
            if (!animator) return;

            var profiles = new HashSet<CombatLocomotionProfile> { actor.actionSet.locomotionProfile };
            if (actor.actionSet.abilityLibrary)
                foreach (var effect in actor.actionSet.abilityLibrary.effects ?? Enumerable.Empty<CombatEffectDefinition>())
                    if (effect?.formChange?.enabled == true) profiles.Add(effect.formChange.locomotion);

            foreach (var profile in profiles)
            {
                if (!profile) continue;
                CombatLocomotionMotionPreparation.Prepare(profile, animator);
                foreach (var state in profile.states)
                    if (state?.footstepProfile) AssetDatabase.SaveAssetIfDirty(state.footstepProfile);
            }
        }
    }
}
