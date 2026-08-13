using System.Collections.Generic;
using L2.Rendering;
using UnityEngine;

namespace L2.Editor.Rendering
{
    /// <summary>
    /// URP Forward/Forward+ only draws one material per submesh. UE2 TexEnvMap is a second
    /// blend pass on the same polys — spawn a child MeshRenderer with matching submesh count
    /// (env mat on the specular slots, ColorMask-0 placeholders elsewhere).
    /// </summary>
    public static class Ue2EnvOverlaySync
    {
        public const string ChildName = "__Ue2EnvSpecular";
        public const string InvisibleShaderName = "L2/Ue2EnvInvisible";

        static Material _invisible;

        public static bool IsOverlayRenderer(Renderer r) =>
            r != null && r.gameObject != null
            && r.gameObject.name == ChildName;

        /// <summary>
        /// <paramref name="envByBaseSlot"/> is parallel to the parent's base materials
        /// (one entry per submesh). Null entries = no env for that submesh.
        /// </summary>
        public static void Sync(Renderer parent, IList<Material> envByBaseSlot)
        {
            if (parent == null)
                return;

            Transform existing = parent.transform.Find(ChildName);
            bool anyEnv = false;
            if (envByBaseSlot != null)
            {
                for (int i = 0; i < envByBaseSlot.Count; i++)
                {
                    if (envByBaseSlot[i] != null)
                    {
                        anyEnv = true;
                        break;
                    }
                }
            }

            if (!anyEnv)
            {
                if (existing != null)
                    Object.DestroyImmediate(existing.gameObject);
                return;
            }

            Mesh mesh = GetSharedMesh(parent);
            if (mesh == null)
            {
                if (existing != null)
                    Object.DestroyImmediate(existing.gameObject);
                return;
            }

            int subCount = Mathf.Max(mesh.subMeshCount, 1);
            var overlayMats = new Material[subCount];
            var invisible = InvisibleMaterial();
            for (int i = 0; i < subCount; i++)
            {
                Material env = i < envByBaseSlot.Count ? envByBaseSlot[i] : null;
                overlayMats[i] = env != null ? env : invisible;
            }

            GameObject go;
            if (existing != null)
                go = existing.gameObject;
            else
            {
                go = new GameObject(ChildName);
                go.transform.SetParent(parent.transform, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                go.layer = parent.gameObject.layer;
            }

            var mf = go.GetComponent<MeshFilter>();
            if (mf == null) mf = go.AddComponent<MeshFilter>();
            mf.sharedMesh = mesh;

            var mr = go.GetComponent<MeshRenderer>();
            if (mr == null) mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterials = overlayMats;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            mr.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        static Mesh GetSharedMesh(Renderer parent)
        {
            if (parent is SkinnedMeshRenderer skinned)
                return skinned.sharedMesh;
            var mf = parent.GetComponent<MeshFilter>();
            return mf != null ? mf.sharedMesh : null;
        }

        static Material InvisibleMaterial()
        {
            if (_invisible != null)
                return _invisible;
            var sh = Shader.Find(InvisibleShaderName);
            if (sh == null)
                return null;
            _invisible = new Material(sh) { name = "Ue2EnvInvisible" };
            _invisible.hideFlags = HideFlags.HideAndDontSave;
            return _invisible;
        }
    }
}
