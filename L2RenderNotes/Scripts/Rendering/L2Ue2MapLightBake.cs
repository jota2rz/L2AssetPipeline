using UnityEngine;

namespace L2.Rendering
{
    /// <summary>
    /// Bake-source ALights on a map (no URP <see cref="Light"/> — those were Interlude
    /// lightmap/vertex sources). Gizmos only when selected.
    /// </summary>
    public sealed class L2Ue2MapLightBake : MonoBehaviour
    {
        public L2Ue2LightEval.Source[] sources;

        void OnDrawGizmosSelected()
        {
            if (sources == null) return;
            Gizmos.color = new Color(1f, 0.85f, 0.2f, 0.25f);
            int n = Mathf.Min(sources.Length, 64);
            for (int i = 0; i < n; i++)
            {
                var s = sources[i];
                Gizmos.DrawWireSphere(s.Position, s.Radius);
            }
        }
    }
}
