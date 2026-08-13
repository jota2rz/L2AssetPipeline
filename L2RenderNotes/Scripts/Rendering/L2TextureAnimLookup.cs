using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace L2.Rendering
{
    /// <summary>Loads P1.2-08 AnimNext graph JSON from <c>Assets/_Project/Data/TextureAnims</c>.</summary>
    public static class L2TextureAnimLookup
    {
        const string Root = "Assets/_Project/Data/TextureAnims";

        [Serializable]
        public sealed class AnimFrame
        {
            public string name;
            public string png;
            public bool hasPixels;
        }

        [Serializable]
        public sealed class AnimGraph
        {
            public string package;
            public string entryName;
            public bool loop = true;
            public float minFrameRate;
            public float maxFrameRate;
            public AnimFrame[] frames;
        }

        static readonly Dictionary<string, AnimGraph> Cache =
            new(StringComparer.OrdinalIgnoreCase);

        public static bool TryGetGraph(string package, string textureLeaf, out AnimGraph graph)
        {
            graph = null;
            if (string.IsNullOrWhiteSpace(package) || string.IsNullOrWhiteSpace(textureLeaf))
                return false;

            string key = $"{package}/{textureLeaf}";
            if (Cache.TryGetValue(key, out graph))
                return graph != null;

            string path = $"{Root}/{package}/{textureLeaf}.json";
            string abs = Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
            if (!File.Exists(abs))
            {
                Cache[key] = null;
                return false;
            }

            try
            {
                graph = JsonUtility.FromJson<AnimGraph>(File.ReadAllText(abs));
                Cache[key] = graph;
                return graph?.frames != null && graph.frames.Length > 0;
            }
            catch
            {
                Cache[key] = null;
                graph = null;
                return false;
            }
        }

        /// <summary>First paintable frame leaf from graph (for lookup key mismatch).</summary>
        public static string ResolveEntryLeaf(string package, string diffuseLeaf)
        {
            if (TryGetGraph(package, diffuseLeaf, out _))
                return diffuseLeaf;

            string core = MaterialMetaChannelLookup.StripExportSuffix(diffuseLeaf);
            int dot = core.LastIndexOf('.');
            string name = dot >= 0 ? core[(dot + 1)..] : core;
            if (TryGetGraph(package, name, out _))
                return name;
            return null;
        }
    }
}
