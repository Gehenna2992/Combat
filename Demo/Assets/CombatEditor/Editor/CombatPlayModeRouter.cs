using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace CombatEditor.Authoring
{
    /// <summary>为演示场景提供直接试玩入口，其他场景仍可使用工作台的试打配置。</summary>
    [InitializeOnLoad]
    internal static class CombatPlayModeRouter
    {
        const string DemoScenePath = "Assets/Scenes/CombatDemo.unity";
        const string SampleScenePath = "Assets/Scenes/SampleScene.unity";
        const string SavedPlayOptions = "CombatPlayModeRouter.SavedPlayOptions";

        static CombatPlayModeRouter()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredEditMode)
            {
                RestorePlaySettings();
                return;
            }

            if (state != PlayModeStateChange.ExitingEditMode || CombatSimulationSession.IsActive ||
                EditorSceneManager.playModeStartScene) return;

            string scenePath = EditorSceneManager.GetActiveScene().path;
            if (scenePath == DemoScenePath) return;
            if (scenePath == SampleScenePath || string.IsNullOrEmpty(scenePath))
            {
                UseDemoStartScene();
                return;
            }

            var workbench = FindWorkbench();
            if (!workbench || !workbench.TryResolveSimulationLaunch(out var launch)) return;
            // 生成临时练习场并设为 Play 起始场景；CombatSimulationHost.directPlay 会自行开启 Game View 输入与血条。
            CombatSimulationSession.PrepareForPlay(launch.set, launch.playerPrefab,
                launch.withEnemy ? launch.enemy : null,
                launch.withEnemy ? launch.enemyPrefab : null,
                launch.distance, launch.lightIntensity, directPlay: true);
        }

        static void UseDemoStartScene()
        {
            var demoScene = AssetDatabase.LoadAssetAtPath<SceneAsset>(DemoScenePath);
            if (!demoScene)
            {
                Debug.LogError($"找不到战斗试玩场景：{DemoScenePath}");
                return;
            }

            SessionState.SetInt(SavedPlayOptions, (int)EditorSettings.enterPlayModeOptions);
            if (EditorSettings.enterPlayModeOptionsEnabled)
                EditorSettings.enterPlayModeOptions &= ~EnterPlayModeOptions.DisableSceneReload;
            EditorSceneManager.playModeStartScene = demoScene;
        }

        static void RestorePlaySettings()
        {
            int options = SessionState.GetInt(SavedPlayOptions, -1);
            if (options < 0) return;

            if (AssetDatabase.GetAssetPath(EditorSceneManager.playModeStartScene) == DemoScenePath)
                EditorSceneManager.playModeStartScene = null;
            if (EditorSettings.enterPlayModeOptionsEnabled)
                EditorSettings.enterPlayModeOptions = (EnterPlayModeOptions)options;
            SessionState.EraseInt(SavedPlayOptions);
        }

        static CombatWorkbench FindWorkbench()
        {
            var windows = Resources.FindObjectsOfTypeAll<CombatWorkbench>();
            foreach (var window in windows)
                if (window) return window;
            return null;
        }
    }
}
