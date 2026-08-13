using L2.Rendering;
using UnityEditor;
using UnityEngine;

namespace L2.Editor.Rendering
{
    public static class Ue2MaterialChannelsMenu
    {
        [MenuItem("L2/Rendering/P6.0 Apply UE2 Channels To Selection")]
        public static void ApplyToSelection()
        {
            var lookup = MaterialMetaChannelLookup.FromUnityProject();
            int applied = 0;
            foreach (var go in Selection.gameObjects)
            {
                if (go == null) continue;
                applied += Ue2InstanceMaterialPass.ApplyAll(go, lookup);
            }

            Debug.Log($"[P6.0] Apply UE2 channels (all Engine.Shader slots): applied={applied}");
        }
    }
}
