using System.Globalization;
using System.Text;
using L2.Convert.Dat.Schema;

namespace L2.Convert.Dat.Parse;

public sealed class DatParseResult
{
    public required string TableName { get; init; }
    public required string Version { get; init; }
    public required string Text { get; init; }
    public required IReadOnlyList<Dictionary<string, object?>> Rows { get; init; }
    public int BytesConsumed { get; init; }
    public int BytesTotal { get; init; }
    public bool SafePackageOk { get; init; }
}

/// <summary>
/// Schema-driven DAT parser (L2ClientDat DescriptorReader semantics, structured + text).
/// </summary>
public sealed class DescriptorReader
{
    public DatParseResult Parse(string tableName, Descriptor desc, byte[] data)
    {
        var reader = new DatBinaryReader(data);
        var vars = new Dictionary<string, object?>(StringComparer.Ordinal);
        var text = new StringBuilder();
        var rows = new List<Dictionary<string, object?>>();

        ParseNodes(reader, desc.Nodes, vars, text, nameHidden: false, cycleLevel: 0, rows, captureRows: true);

        int pos = reader.Position;
        int limit = reader.Length;
        bool safeOk = !desc.IsSafePackage || limit <= pos + 13;

        return new DatParseResult
        {
            TableName = tableName,
            Version = desc.Version,
            Text = text.ToString().Trim(),
            Rows = rows,
            BytesConsumed = pos,
            BytesTotal = limit,
            SafePackageOk = safeOk,
        };
    }

    private void ParseNodes(
        DatBinaryReader reader,
        IReadOnlyList<ParamNode> nodes,
        Dictionary<string, object?> vars,
        StringBuilder outText,
        bool nameHidden,
        int cycleLevel,
        List<Dictionary<string, object?>>? rowSink,
        bool captureRows)
    {
        foreach (ParamNode node in nodes)
        {
            switch (node.Kind)
            {
                case ParamNodeKind.If:
                {
                    if (vars.TryGetValue(node.ParamIf, out object? v)
                        && string.Equals(System.Convert.ToString(v, CultureInfo.InvariantCulture), node.ValIf, StringComparison.OrdinalIgnoreCase))
                    {
                        ParseNodes(reader, node.Children, vars, outText, nameHidden, cycleLevel, rowSink: null, captureRows: false);
                    }
                    break;
                }
                case ParamNodeKind.Else:
                {
                    if (vars.TryGetValue(node.ParamIf, out object? v)
                        && !string.Equals(System.Convert.ToString(v, CultureInfo.InvariantCulture), node.ValIf, StringComparison.OrdinalIgnoreCase))
                    {
                        ParseNodes(reader, node.Children, vars, outText, nameHidden, cycleLevel, rowSink: null, captureRows: false);
                    }
                    break;
                }
                case ParamNodeKind.Mask:
                {
                    if (vars.TryGetValue(node.ParamMask, out object? v)
                        && System.Convert.ToInt32(v, CultureInfo.InvariantCulture) is int iv
                        && (iv & node.ValMask) == node.ValMask)
                    {
                        ParseNodes(reader, node.Children, vars, outText, nameHidden, cycleLevel, rowSink: null, captureRows: false);
                    }
                    break;
                }
                case ParamNodeKind.Wrapper:
                {
                    if (!nameHidden)
                        outText.Append('\t').Append(node.Name).Append('=');
                    ParseNodes(reader, node.Children, vars, outText, nameHidden: true, cycleLevel, rowSink: null, captureRows: false);
                    break;
                }
                case ParamNodeKind.For:
                {
                    int size = node.FixedSize >= 0
                        ? node.FixedSize
                        : System.Convert.ToInt32(vars[node.CycleName], CultureInfo.InvariantCulture);

                    if (!nameHidden && !node.Hidden)
                    {
                        // Top-level record cycle: npc_begin ... npc_end
                        for (int i = 0; i < size; i++)
                        {
                            for (int k = 0; k < cycleLevel; k++)
                                outText.Append('\t');
                            outText.Append(node.Name).Append("_begin");

                            var rowVars = new Dictionary<string, object?>(StringComparer.Ordinal);
                            // Carry iterators from parent into row scope.
                            foreach (var kv in vars)
                                rowVars[kv.Key] = kv.Value;

                            ParseNodes(reader, node.Children, rowVars, outText, nameHidden: false, cycleLevel + 1, rowSink: null, captureRows: false);

                            if (outText.Length == 0 || outText[^1] != '\n')
                                outText.Append('\t');
                            outText.Append(node.Name).Append("_end\r\n");

                            if (captureRows && rowSink is not null && cycleLevel == 0)
                            {
                                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                                foreach (var kv in rowVars)
                                {
                                    if (vars.ContainsKey(kv.Key))
                                        continue; // skip parent iterators like data count
                                    row[kv.Key] = kv.Value;
                                }
                                rowSink.Add(row);
                            }
                        }
                    }
                    else
                    {
                        // Hidden array: {a;b;c}
                        if (!node.IsIterator && !nameHidden)
                            outText.Append('\t').Append(node.Name).Append('=');
                        outText.Append('{');
                        var list = new List<object?>();
                        for (int i = 0; i < size; i++)
                        {
                            if (i > 0)
                                outText.Append(';');
                            var itemVars = new Dictionary<string, object?>(StringComparer.Ordinal);
                            foreach (var kv in vars)
                                itemVars[kv.Key] = kv.Value;
                            ParseNodes(reader, node.Children, itemVars, outText, nameHidden: true, cycleLevel, rowSink: null, captureRows: false);

                            // Collect child values for structured output.
                            foreach (ParamNode child in node.Children)
                            {
                                if (child.Kind == ParamNodeKind.Variable && itemVars.TryGetValue(child.Name, out object? cv))
                                    list.Add(cv);
                            }
                        }
                        outText.Append('}');
                        vars[node.Name] = list;
                    }
                    break;
                }
                case ParamNodeKind.Constant:
                    outText.Append(node.Name.Replace("\\t", "\t", StringComparison.Ordinal)
                        .Replace("\\r\\n", "\r\n", StringComparison.Ordinal));
                    break;
                case ParamNodeKind.Variable:
                    ReadVariable(reader, node, vars, outText, nameHidden);
                    break;
            }
        }
    }

    private static void ReadVariable(
        DatBinaryReader reader,
        ParamNode node,
        Dictionary<string, object?> vars,
        StringBuilder outText,
        bool nameHidden)
    {
        object? value = node.Type switch
        {
            ParamType.UChar => (int)(sbyte)reader.ReadUChar(),
            ParamType.UByte => reader.ReadUByte(),
            ParamType.Short => (int)reader.ReadShort(),
            ParamType.UShort => reader.ReadUShort(),
            ParamType.Int => reader.ReadInt(),
            ParamType.UInt => reader.ReadUInt(),
            ParamType.Cntr => reader.ReadCompactInt(),
            ParamType.Long => reader.ReadLong(),
            ParamType.Float => reader.ReadFloat(),
            ParamType.Double => reader.ReadDouble(),
            ParamType.Unicode => reader.ReadUnicode(),
            ParamType.Ascf => reader.ReadAscf(),
            ParamType.Rgb => reader.ReadRgb(),
            ParamType.Rgba => reader.ReadRgba(),
            ParamType.Hex => reader.ReadHexByte(),
            ParamType.MapInt => reader.ReadUInt(),
            _ => throw new NotSupportedException($"Type {node.Type}"),
        };

        vars[node.Name] = value;

        if (node.IsIterator)
            return;

        if (!nameHidden)
        {
            // Match L2ClientDat: emit name= for hidden-by-default variables at cycle level.
            if (node.Hidden || node.Kind == ParamNodeKind.Wrapper)
                outText.Append('\t').Append(node.Name).Append('=');
        }

        AppendValue(outText, node.Type, value, nameHidden);
    }

    private static void AppendValue(StringBuilder outText, ParamType? type, object? value, bool nameHidden)
    {
        _ = nameHidden;
        if (type is ParamType.Unicode or ParamType.Ascf)
        {
            outText.Append('[').Append(value).Append(']');
            return;
        }

        outText.Append(System.Convert.ToString(value, CultureInfo.InvariantCulture));
    }
}
