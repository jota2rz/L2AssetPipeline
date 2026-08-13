#if UNITY_EDITOR
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace L2.Editor.Diagnostics
{
    /// <summary>
    /// One-shot polarity check: glTF file AABB vs imported MeshFilter bounds after glTFast.
    /// Trigger: create file <c>Temp/l2-dump-glb-bounds.request</c> (deleted after run),
    /// or menu <c>L2/Diagnostics/Dump house_1 Mesh Bounds</c>.
    /// </summary>
    [InitializeOnLoad]
    public static class DumpGlbMeshBounds
    {
        private const string RequestPath = "Temp/l2-dump-glb-bounds.request";
        private const string ResultPath = "Temp/l2-dump-glb-bounds.txt";
        private const string HouseGlb = "Assets/_Project/Art/StaticMeshes/field_deco_artifact_s/house_1.glb";
        private const string BrushGlb = "Assets/_Project/Art/Maps/17_25/Geometry/Polys384.glb";

        static DumpGlbMeshBounds()
        {
            EditorApplication.update += PollRequestFile;
        }

        [MenuItem("L2/Diagnostics/Dump house_1 Mesh Bounds")]
        public static void DumpFromMenu() => Dump();

        private static void PollRequestFile()
        {
            string abs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", RequestPath));
            if (!File.Exists(abs))
                return;
            try
            {
                File.Delete(abs);
            }
            catch
            {
                return;
            }

            Dump();
        }

        public static void Dump()
        {
            var sb = new StringBuilder();
            sb.AppendLine($"time={System.DateTime.Now:o}");
            DumpAsset(HouseGlb, sb);
            DumpAsset(BrushGlb, sb);

            string outAbs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ResultPath));
            Directory.CreateDirectory(Path.GetDirectoryName(outAbs)!);
            File.WriteAllText(outAbs, sb.ToString());
            Debug.Log($"[L2] Wrote mesh bounds dump → {outAbs}\n{sb}");
        }

        private static void DumpAsset(string assetPath, StringBuilder sb)
        {
            sb.AppendLine($"--- {assetPath} ---");
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (go == null)
            {
                sb.AppendLine("GameObject: null");
                return;
            }

            var filters = go.GetComponentsInChildren<MeshFilter>(true);
            if (filters.Length == 0)
            {
                sb.AppendLine("MeshFilter: none");
                // Also try Mesh on sub-assets
                foreach (var obj in AssetDatabase.LoadAllAssetsAtPath(assetPath))
                {
                    if (obj is Mesh mesh)
                    {
                        var b = mesh.bounds;
                        sb.AppendLine(
                            $"MeshAsset '{mesh.name}' bounds min=({b.min.x:F4},{b.min.y:F4},{b.min.z:F4}) max=({b.max.x:F4},{b.max.y:F4},{b.max.z:F4}) center.x={b.center.x:F4}");
                    }
                }

                return;
            }

            foreach (var mf in filters)
            {
                var mesh = mf.sharedMesh;
                if (mesh == null)
                {
                    sb.AppendLine($"{mf.name}: sharedMesh null");
                    continue;
                }

                var b = mesh.bounds;
                sb.AppendLine(
                    $"{mf.name} mesh='{mesh.name}' bounds min=({b.min.x:F4},{b.min.y:F4},{b.min.z:F4}) max=({b.max.x:F4},{b.max.y:F4},{b.max.z:F4}) center.x={b.center.x:F4}");
                sb.AppendLine(
                    $"  verdict: expected house_1 after glTFast +X (~7..16); negative X means import left baked -X");
            }
        }
    }
}
#endif

