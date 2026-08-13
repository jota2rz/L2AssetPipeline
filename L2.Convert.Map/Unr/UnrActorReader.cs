using L2.UnrealPackageReader;

namespace L2.Convert.Map;

/// <summary>
/// Reads actor tagged properties from UNR exports (skips FStateFrame when RF_HasStack).
/// </summary>
public static class UnrActorReader
{
    public const ulong RfHasStack = 0x02000000UL;

    public static Dictionary<string, TaggedPropertyReader.PropValue> ReadProperties(
        UnrealPackage pkg, ExportTableEntry export)
    {
        byte[] data = pkg.ReadObjectData(export);
        int pos = 0;
        if ((export.ObjectFlags & RfHasStack) != 0)
            pos = SkipStateFrame(data, pkg.Summary.Version);

        var reader = new TaggedPropertyReader(data, pkg, pos);
        var props = new Dictionary<string, TaggedPropertyReader.PropValue>(StringComparer.OrdinalIgnoreCase);
        reader.ReadProperties(props);
        return props;
    }

    /// <summary>FStateFrame for UE2 v123: Node, StateNode, ProbeMask u64, LatentAction u32, Offset if Node≠null.</summary>
    public static int SkipStateFrame(byte[] data, uint version)
    {
        int pos = 0;
        int node = ReadCompactIndex(data, ref pos);
        ReadCompactIndex(data, ref pos); // StateNode

        // ProbeMask: u64 when version < 691
        pos += version < 691 ? 8 : 4;

        // LatentAction: u32 when version < 566
        pos += version < 566 ? 4 : 2;

        // StateStack when version >= 189 — L2 maps are v123, skip
        if (version >= 189)
        {
            int stackCount = ReadCompactIndex(data, ref pos);
            for (int i = 0; i < stackCount && i < 64; i++)
            {
                ReadCompactIndex(data, ref pos);
                ReadCompactIndex(data, ref pos);
                ReadCompactIndex(data, ref pos);
            }
        }

        if (node != 0)
            ReadCompactIndex(data, ref pos); // Offset

        return pos;
    }

    public static bool TryGetVector(Dictionary<string, TaggedPropertyReader.PropValue> props, string name,
        out float x, out float y, out float z)
    {
        x = y = z = 0;
        if (!props.TryGetValue(name, out var p) || p.Value.Length < 12) return false;
        x = BitConverter.ToSingle(p.Value, 0);
        y = BitConverter.ToSingle(p.Value, 4);
        z = BitConverter.ToSingle(p.Value, 8);
        return true;
    }

    public static bool TryGetRotator(Dictionary<string, TaggedPropertyReader.PropValue> props, string name,
        out int pitch, out int yaw, out int roll)
    {
        pitch = yaw = roll = 0;
        if (!props.TryGetValue(name, out var p) || p.Value.Length < 12) return false;
        pitch = BitConverter.ToInt32(p.Value, 0);
        yaw = BitConverter.ToInt32(p.Value, 4);
        roll = BitConverter.ToInt32(p.Value, 8);
        return true;
    }

    public static bool TryGetFloat(Dictionary<string, TaggedPropertyReader.PropValue> props, string name, out float value)
    {
        value = 0;
        if (!props.TryGetValue(name, out var p) || p.Value.Length < 4) return false;
        value = BitConverter.ToSingle(p.Value, 0);
        return true;
    }

    /// <summary>UE <c>FColor</c> tagged property — bytes B,G,R,A.</summary>
    public static bool TryGetColor(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        string name,
        out byte r, out byte g, out byte b, out byte a)
    {
        r = g = b = 0;
        a = 255;
        if (!props.TryGetValue(name, out var p) || p.Value.Length < 4)
            return false;
        b = p.Value[0];
        g = p.Value[1];
        r = p.Value[2];
        a = p.Value[3];
        return true;
    }

    /// <summary>
    /// BoolProperty: true is stored as a 1-byte payload; false is an empty value
    /// (bit cleared in the property tag — see <see cref="TaggedPropertyReader"/>).
    /// </summary>
    public static bool TryGetBool(Dictionary<string, TaggedPropertyReader.PropValue> props, string name, out bool value)
    {
        value = false;
        if (!props.TryGetValue(name, out var p) || p.Type != TaggedPropertyReader.PropTypeBool)
            return false;
        value = p.Value.Length > 0 && p.Value[0] != 0;
        return true;
    }

    public static bool TryGetInt(Dictionary<string, TaggedPropertyReader.PropValue> props, string name, out int value)
    {
        value = 0;
        if (!props.TryGetValue(name, out var p) || p.Value.Length < 1) return false;
        // ByteProperty enums (e.g. CsgOper) are 1 byte; IntProperty is 4.
        if (p.Value.Length >= 4)
            value = BitConverter.ToInt32(p.Value, 0);
        else
            value = p.Value[0];
        return true;
    }

    /// <summary>ByteProperty (LightHue, LightSaturation, …).</summary>
    public static bool TryGetByte(Dictionary<string, TaggedPropertyReader.PropValue> props, string name, out byte value)
    {
        value = 0;
        if (!props.TryGetValue(name, out var p) || p.Value.Length < 1)
            return false;
        value = p.Value[0];
        return true;
    }

    public static bool TryGetObject(Dictionary<string, TaggedPropertyReader.PropValue> props, string name,
        UnrealPackage pkg, out ObjectIndex index, out string path)
    {
        index = ObjectIndex.Null;
        path = "None";
        if (!props.TryGetValue(name, out var p) || p.Type != TaggedPropertyReader.PropTypeObject)
            return false;

        int pos = 0;
        int idx = ReadCompactIndex(p.Value, ref pos);
        index = new ObjectIndex(idx);
        path = ObjectPathResolver.Resolve(pkg, index);
        return !index.IsNull;
    }

    /// <summary>
    /// L2 <c>TextureModifyinfo</c> — StructProperty payload is nested tagged props
    /// (bUseModify / bTwoSide / bAlphaBlend / Color / AlphaOp / ColorOp), not a packed C++ bitfield.
    /// Returns null when absent or Interlude default (all bools false, Color white, ops=1).
    /// </summary>
    public static TexModifyInfoDto? TryReadTexModifyInfo(
        Dictionary<string, TaggedPropertyReader.PropValue> props,
        UnrealPackage pkg)
    {
        if (!props.TryGetValue("TexModifyInfo", out var p) || p.Value.Length < 4)
            return null;

        var nested = new Dictionary<string, TaggedPropertyReader.PropValue>(StringComparer.OrdinalIgnoreCase);
        new TaggedPropertyReader(p.Value, pkg, 0).ReadProperties(nested);

        bool useModify = TryGetBool(nested, "bUseModify", out bool um) && um;
        bool twoSide = TryGetBool(nested, "bTwoSide", out bool ts) && ts;
        bool alphaBlend = TryGetBool(nested, "bAlphaBlend", out bool ab) && ab;

        byte r = 255, g = 255, b = 255, a = 255;
        if (nested.TryGetValue("Color", out var colorProp) && colorProp.Value.Length >= 4)
        {
            // UE FColor: B,G,R,A
            b = colorProp.Value[0];
            g = colorProp.Value[1];
            r = colorProp.Value[2];
            a = colorProp.Value[3];
        }

        int alphaOp = 1, colorOp = 1;
        if (TryGetInt(nested, "AlphaOp", out int ao)) alphaOp = ao;
        if (TryGetInt(nested, "ColorOp", out int co)) colorOp = co;

        bool colorDefault = r == 255 && g == 255 && b == 255 && a == 255;
        bool opDefault = alphaOp == 1 && colorOp == 1;
        if (!useModify && !twoSide && !alphaBlend && colorDefault && opDefault)
            return null;

        return new TexModifyInfoDto
        {
            UseModify = useModify,
            TwoSide = twoSide,
            AlphaBlend = alphaBlend,
            ColorR = r,
            ColorG = g,
            ColorB = b,
            ColorA = a,
            AlphaOp = alphaOp,
            ColorOp = colorOp,
        };
    }

    public static List<SkinSlotDto> ReadSkins(
        Dictionary<string, TaggedPropertyReader.PropValue> props, UnrealPackage pkg)
    {
        var skins = new List<SkinSlotDto>();

        // Indexed form: Skins[0], Skins[1], ... (ObjectProperty)
        foreach (var kv in props)
        {
            if (!kv.Key.StartsWith("Skins[", StringComparison.OrdinalIgnoreCase))
                continue;
            if (kv.Value.Type != TaggedPropertyReader.PropTypeObject)
                continue;

            int pos = 0;
            int idx = ReadCompactIndex(kv.Value.Value, ref pos);
            var oi = new ObjectIndex(idx);
            skins.Add(new SkinSlotDto
            {
                Slot = kv.Value.ArrayIndex >= 0 ? kv.Value.ArrayIndex : skins.Count,
                Material = oi.IsNull ? null : ObjectPathResolver.Resolve(pkg, oi),
            });
        }

        // Dynamic array form: Skins ArrayProperty = count + ObjectIndex[]
        if (skins.Count == 0
            && props.TryGetValue("Skins", out var arr)
            && arr.Type == TaggedPropertyReader.PropTypeArray)
        {
            int pos = 0;
            int count = ReadCompactIndex(arr.Value, ref pos);
            if (count < 0) count = 0;
            if (count > 256) count = 256;
            for (int i = 0; i < count && pos < arr.Value.Length; i++)
            {
                int idx = ReadCompactIndex(arr.Value, ref pos);
                var oi = new ObjectIndex(idx);
                skins.Add(new SkinSlotDto
                {
                    Slot = i,
                    Material = oi.IsNull ? null : ObjectPathResolver.Resolve(pkg, oi),
                });
            }
        }

        skins.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        return skins;
    }

    public static string ClassShortName(UnrealPackage pkg, ExportTableEntry export)
    {
        string raw = pkg.ResolveObjectIndex(export.ClassIndex);
        int p = raw.IndexOf(" (", StringComparison.Ordinal);
        return p > 0 ? raw[..p] : raw;
    }

    private static int ReadCompactIndex(byte[] d, ref int pos)
    {
        if (pos >= d.Length) return -1;
        int v = 0;
        byte b0 = d[pos++];
        if ((b0 & 0x40) != 0)
        {
            if (pos >= d.Length) return -1;
            byte b1 = d[pos++];
            if ((b1 & 0x80) != 0)
            {
                if (pos >= d.Length) return -1;
                byte b2 = d[pos++];
                if ((b2 & 0x80) != 0)
                {
                    if (pos >= d.Length) return -1;
                    byte b3 = d[pos++];
                    if ((b3 & 0x80) != 0)
                    {
                        if (pos >= d.Length) return -1;
                        byte b4 = d[pos++];
                        v = b4;
                    }
                    v = (v << 7) | (b3 & 0x7F);
                }
                v = (v << 7) | (b2 & 0x7F);
            }
            v = (v << 7) | (b1 & 0x7F);
        }
        v = (v << 6) | (b0 & 0x3F);
        return (b0 & 0x80) != 0 ? -v : v;
    }
}
