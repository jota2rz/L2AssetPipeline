using L2.UnrealPackageReader;

namespace L2.Convert.Map;

/// <summary>
/// Resolves ObjectIndex to dotted Package.Group.Name paths (imports and exports).
/// </summary>
public static class ObjectPathResolver
{
    public static string Resolve(UnrealPackage pkg, ObjectIndex idx)
    {
        if (idx.IsNull) return "None";

        if (idx.IsImport)
        {
            int i = idx.ImportIndex;
            if (i < 0 || i >= pkg.Imports.Count) return $"<BAD_IMPORT_{i}>";
            return BuildPath(pkg, pkg.Imports[i]);
        }

        int e = idx.ExportIndex;
        if (e < 0 || e >= pkg.Exports.Count) return $"<BAD_EXPORT_{e}>";
        return BuildPath(pkg, pkg.Exports[e]);
    }

    public static string ShortName(UnrealPackage pkg, ObjectIndex idx)
    {
        if (idx.IsNull) return "None";
        if (idx.IsImport)
        {
            int i = idx.ImportIndex;
            if (i < 0 || i >= pkg.Imports.Count) return "None";
            return pkg.GetName(pkg.Imports[i].ObjectNameIndex);
        }

        int e = idx.ExportIndex;
        if (e < 0 || e >= pkg.Exports.Count) return "None";
        return pkg.GetName(pkg.Exports[e].ObjectNameIndex);
    }

    private static string BuildPath(UnrealPackage pkg, ObjectTableEntry entry)
    {
        var parts = new List<string>();
        ObjectTableEntry? cur = entry;
        int guard = 0;
        while (cur != null && guard++ < 16)
        {
            parts.Add(pkg.GetName(cur.ObjectNameIndex));
            if (cur.OuterIndex.IsNull)
                break;

            if (cur.OuterIndex.IsImport)
            {
                int i = cur.OuterIndex.ImportIndex;
                cur = i >= 0 && i < pkg.Imports.Count ? pkg.Imports[i] : null;
            }
            else
            {
                int e = cur.OuterIndex.ExportIndex;
                cur = e >= 0 && e < pkg.Exports.Count ? pkg.Exports[e] : null;
            }
        }

        parts.Reverse();
        return string.Join(".", parts);
    }
}
