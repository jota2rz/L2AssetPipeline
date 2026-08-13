using System.Globalization;
using System.Text;

namespace L2.Convert.Env;

/// <summary>
/// Lineage2Ver111 <c>.int</c> body after XOR 0xAC is 8-bit INI (ASCII keys; CP949 comments).
/// </summary>
public static class IntIniParser
{
    public sealed class Document
    {
        public List<string> SectionOrder { get; } = [];
        public Dictionary<string, Dictionary<string, string>> Sections { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static string DecodeToText(byte[] decrypted)
    {
        // Protocol 111 payload is 8-bit, not UTF-16. Latin1 preserves bytes for ASCII keys.
        return Encoding.Latin1.GetString(decrypted);
    }

    public static Document Parse(string text)
    {
        var doc = new Document();
        string section = "";
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == ';')
                continue;

            if (line[0] == '[' && line.Contains(']'))
            {
                int end = line.IndexOf(']');
                section = line[1..end].Trim();
                if (!doc.Sections.ContainsKey(section))
                {
                    doc.SectionOrder.Add(section);
                    doc.Sections[section] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (!doc.Sections.TryGetValue(section, out var map))
            {
                doc.SectionOrder.Add(section);
                map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                doc.Sections[section] = map;
            }

            map[key] = value;
        }

        return doc;
    }

    public static bool TryGet(Document doc, string section, string key, out string value)
    {
        value = "";
        if (!doc.Sections.TryGetValue(section, out var map))
            return false;
        return map.TryGetValue(key, out value!);
    }

    public static bool TryGetBool(Document doc, string section, string key, out bool value)
    {
        value = false;
        if (!TryGet(doc, section, key, out string raw))
            return false;
        if (bool.TryParse(raw, out value))
            return true;
        if (raw.Equals("1", StringComparison.OrdinalIgnoreCase))
        {
            value = true;
            return true;
        }

        if (raw.Equals("0", StringComparison.OrdinalIgnoreCase))
        {
            value = false;
            return true;
        }

        return false;
    }

    public static bool TryGetInt(Document doc, string section, string key, out int value)
    {
        value = 0;
        return TryGet(doc, section, key, out string raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryGetFloat(Document doc, string section, string key, out float value)
    {
        value = 0;
        return TryGet(doc, section, key, out string raw)
            && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public static List<ColorKey> ReadColorKeys(Document doc, string section)
    {
        var list = new List<ColorKey>();
        if (!doc.Sections.TryGetValue(section, out var map))
            return list;

        foreach (var kv in map)
        {
            if (!IsIndexed(kv.Key, "COLOR", "Color"))
                continue;
            if (!TryParseColorTuple(kv.Value, out var key))
                continue;
            list.Add(key);
        }

        list.Sort((a, b) => a.T.CompareTo(b.T));
        return list;
    }

    public static List<ScaleKey> ReadScaleKeys(Document doc, string section)
    {
        var list = new List<ScaleKey>();
        if (!doc.Sections.TryGetValue(section, out var map))
            return list;

        foreach (var kv in map)
        {
            if (!IsIndexed(kv.Key, "SCALE", "Scale"))
                continue;
            if (!TryParseScaleTuple(kv.Value, out var key))
                continue;
            list.Add(key);
        }

        list.Sort((a, b) => a.T.CompareTo(b.T));
        return list;
    }

    /// <summary>
    /// Hourly light keys: <c>LightN=(T=t, Hue=h, Sat=s, Bri=b)</c> in the
    /// <c>[HSV*Light]</c> sections (UE byte HSV, converted by Engine FGetHSV).
    /// </summary>
    public static List<HsvKey> ReadHsvKeys(Document doc, string section)
    {
        var list = new List<HsvKey>();
        if (!doc.Sections.TryGetValue(section, out var map))
            return list;

        foreach (var kv in map)
        {
            if (!IsIndexed(kv.Key, "LIGHT", "Light"))
                continue;
            if (!TryParseHsvTuple(kv.Value, out var key))
                continue;
            list.Add(key);
        }

        list.Sort((a, b) => a.T.CompareTo(b.T));
        return list;
    }

    public static Dictionary<string, string> ParseTuple(string value)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string inner = value.Trim();
        if (inner.StartsWith('(') && inner.EndsWith(')'))
            inner = inner[1..^1];

        foreach (string part in inner.Split(','))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0)
                continue;
            result[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }

        return result;
    }

    public static bool TryParseColorTuple(string value, out ColorKey key)
    {
        key = default;
        var t = ParseTuple(value);
        if (!t.TryGetValue("T", out string? ts)
            || !t.TryGetValue("R", out string? rs)
            || !t.TryGetValue("G", out string? gs)
            || !t.TryGetValue("B", out string? bs))
            return false;
        if (!float.TryParse(ts, NumberStyles.Float, CultureInfo.InvariantCulture, out float time))
            return false;
        if (!int.TryParse(rs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r))
            return false;
        if (!int.TryParse(gs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g))
            return false;
        if (!int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
            return false;
        key = new ColorKey(time, ClampByte(r), ClampByte(g), ClampByte(b));
        return true;
    }

    public static bool TryParseScaleTuple(string value, out ScaleKey key)
    {
        key = default;
        var t = ParseTuple(value);
        if (!t.TryGetValue("T", out string? ts) || !t.TryGetValue("S", out string? ss))
            return false;
        if (!float.TryParse(ts, NumberStyles.Float, CultureInfo.InvariantCulture, out float time))
            return false;
        if (!float.TryParse(ss, NumberStyles.Float, CultureInfo.InvariantCulture, out float s))
            return false;
        key = new ScaleKey(time, s);
        return true;
    }

    public static bool TryParseHsvTuple(string value, out HsvKey key)
    {
        key = default;
        var t = ParseTuple(value);
        if (!t.TryGetValue("T", out string? ts)
            || !t.TryGetValue("Hue", out string? hs)
            || !t.TryGetValue("Sat", out string? ss)
            || !t.TryGetValue("Bri", out string? bs))
            return false;
        if (!float.TryParse(ts, NumberStyles.Float, CultureInfo.InvariantCulture, out float time))
            return false;
        if (!int.TryParse(hs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int h))
            return false;
        if (!int.TryParse(ss, NumberStyles.Integer, CultureInfo.InvariantCulture, out int s))
            return false;
        if (!int.TryParse(bs, NumberStyles.Integer, CultureInfo.InvariantCulture, out int b))
            return false;
        key = new HsvKey(time, ClampByte(h), ClampByte(s), ClampByte(b));
        return true;
    }

    static bool IsIndexed(string key, params string[] prefixes)
    {
        foreach (string p in prefixes)
        {
            if (key.StartsWith(p, StringComparison.OrdinalIgnoreCase)
                && key.Length > p.Length
                && char.IsDigit(key[p.Length]))
                return true;
        }

        return false;
    }

    static int ClampByte(int v) => Math.Clamp(v, 0, 255);

    public readonly record struct ColorKey(float T, int R, int G, int B);

    public readonly record struct ScaleKey(float T, float S);

    public readonly record struct HsvKey(float T, int Hue, int Sat, int Bri);
}
