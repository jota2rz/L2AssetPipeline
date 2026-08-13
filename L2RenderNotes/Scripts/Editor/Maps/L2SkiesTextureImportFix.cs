using System.IO;
using UnityEditor;
using UnityEngine;

namespace L2.Editor.Maps
{
    /// <summary>
    /// L2_Skies opacity maps (WhiteRing / WhiteCloud / Cloud_Final*) are SRCALPHA
    /// blend, same as D3D. Import must keep the alpha channel and generate mips by
    /// box-filter (DXT/D3D behavior). <see cref="TextureImporter.alphaIsTransparency"/>
    /// premultiplies before mip gen and destroys sparse coverage — grazing Cloud_Final
    /// then goes α≈0, leaving a blue gap above HazeRing (fake roof). Aniso 8 was an
    /// earlier unfaithful "fix"; Interlude D3DDrv is <c>LevelOfAnisotropy=1</c>.
    /// </summary>
    public static class L2SkiesTextureImportFix
    {
        const string SkiesTexFolder = "Assets/_Project/Art/Textures/l2_skies";

        static readonly string[] OpacityMaps =
        {
            "WhiteRing.png",
            "WhiteRing_opac.png",
            "WhiteCloud.png",
            "Cloud_Final01.png",
            "Cloud_Final02.png",
            "Cloud_Final03.png",
            "Cloud_Final04.png",
            "Cloud_Final05.png",
            "Cloud_Final06.png",
            "Cloud_Final07.png",
            "Cloud_Final08.png",
            "Cloud_Blood01.png",
            "Cloud_Blood02.png",
            "Cloud_Blood03.png",
        };

        [InitializeOnLoadMethod]
        static void EnsureAlphaOnLoad()
        {
            EditorApplication.delayCall += () => EnsureOpacityImports(log: false);
        }

        [MenuItem("L2/Maps/Fix L2_Skies Texture Alpha")]
        static void MenuFix()
        {
            int n = EnsureOpacityImports(log: true);
            EditorUtility.DisplayDialog(
                "L2_Skies Opacity Import",
                n > 0 ? $"Updated {n} texture importer(s)." : "All L2_Skies opacity maps already OK.",
                "OK");
        }

        public static int EnsureOpacityImports(bool log)
        {
            if (!AssetDatabase.IsValidFolder(SkiesTexFolder))
                return 0;

            int updated = 0;
            foreach (string file in OpacityMaps)
            {
                string path = $"{SkiesTexFolder}/{file}";
                if (!File.Exists(Path.GetFullPath(Path.Combine(Application.dataPath, "..", path))))
                    continue;

                var imp = AssetImporter.GetAtPath(path) as TextureImporter;
                if (imp == null)
                    continue;

                bool dirty = false;
                if (imp.alphaIsTransparency)
                {
                    imp.alphaIsTransparency = false;
                    dirty = true;
                }

                if (imp.alphaSource != TextureImporterAlphaSource.FromInput)
                {
                    imp.alphaSource = TextureImporterAlphaSource.FromInput;
                    dirty = true;
                }

                if (imp.filterMode != FilterMode.Trilinear)
                {
                    imp.filterMode = FilterMode.Trilinear;
                    dirty = true;
                }

                // D3DDrv Option.ini / DevMode.ini: LevelOfAnisotropy=1, DefaultTexMipBias=-0.5.
                if (imp.anisoLevel != 1)
                {
                    imp.anisoLevel = 1;
                    dirty = true;
                }

                if (imp.wrapMode != TextureWrapMode.Repeat)
                {
                    imp.wrapModeU = TextureWrapMode.Repeat;
                    imp.wrapModeV = TextureWrapMode.Repeat;
                    imp.wrapMode = TextureWrapMode.Repeat;
                    dirty = true;
                }

                if (!dirty)
                    continue;

                imp.SaveAndReimport();
                updated++;
                if (log)
                    Debug.Log($"[L2_Skies] opacity mips (no alphaIsTransparency, aniso 1) → {path}");
            }

            return updated;
        }
    }
}
