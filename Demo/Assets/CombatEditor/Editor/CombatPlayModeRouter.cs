using UnityEditor;
using UnityEngine;

namespace CombatEditor.Authoring
{
    /// <summary>把 Unity ▶ Play 按钮路由到战斗工作台当前的 Play 模拟配置，让直接 Play 与「▶ Play 模拟」一致。</summary>
    [InitializeOnLoad]
    internal static class CombatPlayModeRouter
    {
        static CombatPlayModeRouter()
        {
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        static void OnPlayModeChanged(PlayModeStateChange state)
        {
            // 仅在 Unity 即将进入 Play Mode 前路由一次；工作台按钮已经接管的会话不再重复准备。
            if (state != PlayModeStateChange.ExitingEditMode) return;
            if (CombatSimulationSession.IsActive) return;
            var workbench = FindWorkbench();
            if (!workbench || !workbench.TryResolveSimulationLaunch(out var launch)) return;
            // 生成临时练习场并设为 Play 起始场景；CombatSimulationHost.directPlay 会自行开启 Game View 输入与血条。
            CombatSimulationSession.PrepareForPlay(launch.set, launch.playerPrefab,
                launch.withEnemy ? launch.enemy : null,
                launch.withEnemy ? launch.enemyPrefab : null,
                launch.distance, launch.lightIntensity, directPlay: true);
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
