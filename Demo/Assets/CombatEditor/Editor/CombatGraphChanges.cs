using System;

namespace CombatEditor.Authoring
{
    // Notify other graph hosts after a commit without changing or saving the asset.
    internal static class CombatGraphChanges
    {
        public static event Action<UnityEngine.Object, object> Changed;

        public static void Publish(UnityEngine.Object asset, object source)
        {
            if (asset) Changed?.Invoke(asset, source);
        }
    }
}
