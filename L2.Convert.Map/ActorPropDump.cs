using System.Text;
using L2.UnrealPackageReader;

namespace L2.Convert.Map;

/// <summary>
/// Debug CLI: print every tagged property of actors whose name contains a substring.
/// Object refs are resolved to full paths (e.g. Skins → texture package leaf).
/// </summary>
public static class ActorPropDump
{
    public static int Run(string unrPath, string nameFilter)
    {
        if (!File.Exists(unrPath))
        {
            Console.WriteLine($"missing {unrPath}");
            return 1;
        }

        using var pkg = UnrealLoader.LoadPackage(unrPath);
        int shown = 0;
        foreach (var export in pkg.Exports)
        {
            string name = pkg.GetName(export.ObjectNameIndex);
            if (!name.Contains(nameFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            string cls = UnrActorReader.ClassShortName(pkg, export);
            Console.WriteLine($"=== {name} ({cls}) ===");
            Dictionary<string, TaggedPropertyReader.PropValue> props;
            try
            {
                props = UnrActorReader.ReadProperties(pkg, export);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  <props unreadable: {ex.Message}>");
                continue;
            }

            foreach (var kv in props.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                Console.WriteLine($"  {kv.Key} = {Format(pkg, kv.Value)}");
            shown++;
        }

        Console.WriteLine($"{shown} actor(s) matched '{nameFilter}'");
        return 0;
    }

    private static string Format(UnrealPackage pkg, TaggedPropertyReader.PropValue p)
    {
        byte[] v = p.Value;
        switch (p.Type)
        {
            case TaggedPropertyReader.PropTypeByte:
                return v.Length >= 1 ? $"byte {v[0]}" : "byte <empty>";
            case TaggedPropertyReader.PropTypeInt:
                return v.Length >= 4 ? $"int {BitConverter.ToInt32(v, 0)}" : "int <short>";
            case TaggedPropertyReader.PropTypeBool:
                return $"bool (size {v.Length})";
            case TaggedPropertyReader.PropTypeFloat:
                return v.Length >= 4
                    ? $"float {BitConverter.ToSingle(v, 0).ToString(System.Globalization.CultureInfo.InvariantCulture)}"
                    : "float <short>";
            case TaggedPropertyReader.PropTypeObject:
            {
                int pos = 0;
                int idx = ReadCompactIndex(v, ref pos);
                return $"object {ResolveObject(pkg, idx)}";
            }
            case TaggedPropertyReader.PropTypeName:
            {
                int pos = 0;
                int idx = ReadCompactIndex(v, ref pos);
                return $"name {SafeName(pkg, idx)}";
            }
            case TaggedPropertyReader.PropTypeStruct:
                return $"struct {p.StructName} {FormatStruct(p.StructName, v)}";
            case TaggedPropertyReader.PropTypeArray:
            {
                // Object array (e.g. Skins): compact count + compact object indexes.
                int pos = 0;
                int count = ReadCompactIndex(v, ref pos);
                if (count > 0 && count <= 32)
                {
                    var items = new List<string>(count);
                    for (int i = 0; i < count && pos < v.Length; i++)
                        items.Add(ResolveObject(pkg, ReadCompactIndex(v, ref pos)));
                    return $"array[{count}] {{ {string.Join(", ", items)} }}";
                }

                return $"array [{Hex(v)}]";
            }
            default:
                return $"type{p.Type} [{Hex(v)}]";
        }
    }

    private static string FormatStruct(string? structName, byte[] v)
    {
        switch (structName?.ToLowerInvariant())
        {
            case "vector" when v.Length >= 12:
                return $"({F(v, 0)}, {F(v, 4)}, {F(v, 8)})";
            case "rotator" when v.Length >= 12:
                return $"(P={BitConverter.ToInt32(v, 0)}, Y={BitConverter.ToInt32(v, 4)}, R={BitConverter.ToInt32(v, 8)})";
            case "color" when v.Length >= 4:
                return $"(B={v[0]}, G={v[1]}, R={v[2]}, A={v[3]})";
            default:
                return $"[{Hex(v)}]";
        }
    }

    private static string F(byte[] v, int off) =>
        BitConverter.ToSingle(v, off).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static string Hex(byte[] v)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < v.Length && i < 48; i++)
            sb.Append(v[i].ToString("x2"));
        if (v.Length > 48)
            sb.Append("…").Append(v.Length).Append('b');
        return sb.ToString();
    }

    private static string ResolveObject(UnrealPackage pkg, int objectIndex)
    {
        if (objectIndex == 0)
            return "None";
        try
        {
            var oi = new ObjectIndex(objectIndex);
            string? path = ObjectPathResolver.Resolve(pkg, oi);
            return path ?? $"<obj {objectIndex}>";
        }
        catch
        {
            return $"<obj {objectIndex}>";
        }
    }

    private static string SafeName(UnrealPackage pkg, int nameIndex)
    {
        try
        {
            return pkg.GetName(nameIndex);
        }
        catch
        {
            return $"<name {nameIndex}>";
        }
    }

    private static int ReadCompactIndex(byte[] data, ref int pos)
    {
        if (pos >= data.Length) return 0;
        byte b0 = data[pos++];
        int v = b0 & 0x3F;
        if ((b0 & 0x40) != 0)
        {
            int shift = 6;
            while (pos < data.Length)
            {
                byte b = data[pos++];
                v |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
        }

        return (b0 & 0x80) != 0 ? -v : v;
    }
}
