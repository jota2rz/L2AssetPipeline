using UnityEngine;

namespace L2.Gameplay.Maps
{
    /// <summary>
    /// Authored <c>ZoneInfo</c> / <c>SkyZoneInfo</c> data from map <c>*.scene.json</c>.
    /// <see cref="killZ"/> is the UE pawn fell-out plane (default −10000), not a mesh cull.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class L2ZoneInfoMarker : MonoBehaviour
    {
        public string actorClass;
        public string zoneName;

        /// <summary>UE <c>ZoneInfo.KillZ</c> in Unreal units (cm). Meaningful when <see cref="hasKillZ"/>.</summary>
        public float killZ = -10000f;

        /// <summary>UE <c>ZoneInfo.bSoftKillZ</c>.</summary>
        public bool softKillZ;

        public bool hasKillZ;

        public bool distanceFog;
        public bool clearToFogColor;
        public Color distanceFogColor = new Color(128f / 255f, 128f / 255f, 128f / 255f, 1f);
        /// <summary>UE cm.</summary>
        public float distanceFogStart = 3000f;
        /// <summary>UE cm.</summary>
        public float distanceFogEnd = 8000f;
        public Color ambientColor;
        /// <summary>L2 <c>bSunAffect</c> — hardware/NSun fill. Maze zones author false.</summary>
        public bool sunAffect = true;
    }
}
