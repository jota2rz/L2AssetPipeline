using UnityEditor;

namespace L2.Editor.Maps
{
    /// <summary>
    /// Do not park the sky shell on the Scene camera from <c>EditorApplication.update</c>.
    /// That left Game view looking at the shell from the wrong origin (yellow floor disks
    /// as a horizon band, no world fog). <see cref="L2.Gameplay.Maps.L2SkyBackdrop"/> already
    /// follows each camera on <c>Camera.onPreCull</c> + URP <c>beginCameraRendering</c>
    /// (UT2 <c>FSkySceneNode</c>). See docs/FINDINGS.md (sky / FakeBackdrop).
    /// </summary>
    [InitializeOnLoad]
    static class L2SkyBackdropSceneFollow
    {
        static L2SkyBackdropSceneFollow()
        {
            // Intentionally empty — per-camera follow only.
        }
    }
}
