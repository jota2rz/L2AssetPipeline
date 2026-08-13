using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace L2.Convert.Dat.Schema;

/// <summary>
/// Loads L2ClientDat-style structure XML (chronicle links + per-table versioned layouts).
/// Schemas live under schemas/ (06_interlude.xml + dats/*.xml).
/// </summary>
public sealed class SchemaCatalog
{
    private readonly List<DescriptorLink> _links = new();
    private readonly Dictionary<string, Dictionary<string, Descriptor>> _descriptors =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<ParamNode>> _definitions =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<DescriptorLink> Links => _links;

    public static SchemaCatalog Load(string schemaRoot)
    {
        var catalog = new SchemaCatalog();
        string chroniclePath = Path.Combine(schemaRoot, "06_interlude.xml");
        if (!File.Exists(chroniclePath))
            throw new FileNotFoundException("Missing Interlude chronicle map.", chroniclePath);

        string defsPath = Path.Combine(schemaRoot, "definitions.xml");
        if (File.Exists(defsPath))
            catalog.LoadDefinitions(defsPath);

        catalog.LoadLinks(chroniclePath);

        string datsDir = Path.Combine(schemaRoot, "dats");
        foreach (string file in Directory.EnumerateFiles(datsDir, "*.xml"))
            catalog.LoadDescriptorFile(file);

        return catalog;
    }

    public Descriptor? Resolve(string datFileName)
    {
        foreach (DescriptorLink link in _links)
        {
            if (!MatchesPattern(datFileName, link.Pattern))
                continue;

            if (_descriptors.TryGetValue(link.FileKey, out var versions)
                && versions.TryGetValue(link.Version, out Descriptor? desc))
            {
                return desc;
            }
        }

        return null;
    }

    private void LoadDefinitions(string path)
    {
        XDocument doc = XDocument.Load(path);
        XElement? root = doc.Root;
        if (root is null)
            return;

        foreach (XElement def in root.Elements())
        {
            if (!def.Name.LocalName.Equals("definition", StringComparison.OrdinalIgnoreCase))
                continue;
            string name = Attr(def, "name");
            List<ParamNode> nodes = ParseNodes(def, hideDefault: true, parentNodes: Array.Empty<ParamNode>());
            _definitions[name] = nodes;
        }
    }

    private void LoadLinks(string path)
    {
        XDocument doc = XDocument.Load(path);
        XElement? list = doc.Root;
        if (list is null || !list.Name.LocalName.Equals("list", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Invalid chronicle schema: {path}");

        foreach (XElement link in list.Elements())
        {
            if (!link.Name.LocalName.Equals("link", StringComparison.OrdinalIgnoreCase))
                continue;

            _links.Add(new DescriptorLink
            {
                Pattern = Attr(link, "pattern"),
                FileKey = Attr(link, "file"),
                Version = Attr(link, "version"),
            });
        }
    }

    private void LoadDescriptorFile(string path)
    {
        string fileKey = Path.GetFileNameWithoutExtension(path);
        XDocument doc = XDocument.Load(path);
        XElement? list = doc.Root;
        if (list is null)
            return;

        var versions = new Dictionary<string, Descriptor>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement file in list.Elements())
        {
            if (!file.Name.LocalName.Equals("file", StringComparison.OrdinalIgnoreCase))
                continue;

            string version = Attr(file, "pattern");
            var desc = new Descriptor
            {
                FileKey = fileKey,
                Version = version,
                IsSafePackage = BoolAttr(file, "isSafePackage", false),
                IsRawData = BoolAttr(file, "isRaw", false),
            };
            desc.Nodes.AddRange(ParseNodes(file, hideDefault: false, parentNodes: Array.Empty<ParamNode>()));
            versions[version] = desc;
        }

        _descriptors[fileKey] = versions;
    }

    private List<ParamNode> ParseNodes(XElement parent, bool hideDefault, IReadOnlyList<ParamNode> parentNodes)
    {
        var nodes = new List<ParamNode>();
        foreach (XElement el in parent.Elements())
        {
            string tag = el.Name.LocalName.ToLowerInvariant();
            if (tag is "#text" or "#comment")
                continue;

            if (tag == "else")
            {
                ParamNode? prev = nodes.Count > 0 ? nodes[^1] : null;
                if (prev is null || prev.Kind != ParamNodeKind.If)
                    continue;

                var elseNode = new ParamNode
                {
                    Name = prev.Name,
                    Kind = ParamNodeKind.Else,
                    ParamIf = prev.ParamIf,
                    ValIf = prev.ValIf,
                };
                elseNode.Children.AddRange(ParseNodes(el, hideDefault: false, parentNodes: nodes));
                nodes.Add(elseNode);
                continue;
            }

            string? name = el.Attribute("name")?.Value;
            if (name is null)
                continue;

            // L2ClientDat: isHideName || parseBoolNode(node, "hidden", /*default*/ true)
            bool hidden = hideDefault || BoolAttr(el, "hidden", true);

            switch (tag)
            {
                case "node":
                {
                    string reader = Attr(el, "reader");
                    if (_definitions.TryGetValue(reader, out List<ParamNode>? defNodes))
                    {
                        foreach (ParamNode defNode in defNodes)
                        {
                            ParamNode copied = CloneNode(defNode, name);
                            if (hidden)
                                copied.Hidden = true;
                            nodes.Add(copied);
                        }
                        break;
                    }

                    var node = new ParamNode
                    {
                        Name = name,
                        Kind = ParamNodeKind.Variable,
                        Type = ParseParamType(reader),
                        Hidden = hidden,
                    };
                    nodes.Add(node);
                    break;
                }
                case "for":
                {
                    string cycleName = name;
                    int fixedSize = -1;
                    string? sizeAttr = el.Attribute("size")?.Value;
                    if (!string.IsNullOrEmpty(sizeAttr))
                    {
                        if (sizeAttr.StartsWith('#'))
                            cycleName = sizeAttr[1..];
                        else
                            fixedSize = int.Parse(sizeAttr, CultureInfo.InvariantCulture);
                    }

                    var forNode = new ParamNode
                    {
                        Name = name,
                        Kind = ParamNodeKind.For,
                        Hidden = hidden,
                        FixedSize = fixedSize,
                        CycleName = cycleName,
                    };
                    forNode.Children.AddRange(ParseNodes(el, hideDefault: false, parentNodes: nodes));
                    nodes.Add(forNode);

                    // Mark iterator among siblings or parents.
                    bool found = false;
                    foreach (ParamNode n in nodes)
                    {
                        if (n.Name == cycleName)
                        {
                            n.IsIterator = true;
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                    {
                        foreach (ParamNode n in parentNodes)
                        {
                            if (n.Name == cycleName)
                            {
                                n.IsIterator = true;
                                break;
                            }
                        }
                    }
                    break;
                }
                case "wrapper":
                {
                    var wrap = new ParamNode
                    {
                        Name = name,
                        Kind = ParamNodeKind.Wrapper,
                        Hidden = hidden,
                    };
                    wrap.Children.AddRange(ParseNodes(el, hideDefault: true, parentNodes: nodes));
                    nodes.Add(wrap);
                    break;
                }
                case "write":
                {
                    nodes.Add(new ParamNode
                    {
                        Name = name,
                        Kind = ParamNodeKind.Constant,
                        Type = ParamType.Ascf,
                        Hidden = true,
                    });
                    break;
                }
                case "if":
                {
                    string param = Attr(el, "param");
                    if (!param.StartsWith('#'))
                        throw new InvalidDataException($"Invalid if param '{param}'");
                    var ifNode = new ParamNode
                    {
                        Name = name,
                        Kind = ParamNodeKind.If,
                        ParamIf = param[1..],
                        ValIf = Attr(el, "val"),
                    };
                    ifNode.Children.AddRange(ParseNodes(el, hideDefault: false, parentNodes: nodes));
                    nodes.Add(ifNode);
                    break;
                }
                case "mask":
                {
                    string param = Attr(el, "param");
                    if (!param.StartsWith('#'))
                        throw new InvalidDataException($"Invalid mask param '{param}'");
                    var mask = new ParamNode
                    {
                        Name = name,
                        Kind = ParamNodeKind.Mask,
                        ParamMask = param[1..],
                        ValMask = int.Parse(Attr(el, "val"), CultureInfo.InvariantCulture),
                    };
                    mask.Children.AddRange(ParseNodes(el, hideDefault: false, parentNodes: nodes));
                    nodes.Add(mask);
                    break;
                }
            }
        }

        return nodes;
    }

    private static ParamNode CloneNode(ParamNode source, string name)
    {
        var copy = new ParamNode
        {
            Name = name,
            Kind = source.Kind,
            Type = source.Type,
            Hidden = source.Hidden,
            IsIterator = source.IsIterator,
            FixedSize = source.FixedSize,
            CycleName = source.CycleName == source.Name ? name : source.CycleName,
            ParamIf = source.ParamIf,
            ValIf = source.ValIf,
            ParamMask = source.ParamMask,
            ValMask = source.ValMask,
        };
        foreach (ParamNode child in source.Children)
            copy.Children.Add(CloneNode(child, child.Name));
        return copy;
    }

    private static ParamType ParseParamType(string reader) =>
        reader.ToUpperInvariant() switch
        {
            "UCHAR" => ParamType.UChar,
            "CNTR" => ParamType.Cntr,
            "UBYTE" => ParamType.UByte,
            "USHORT" => ParamType.UShort,
            "SHORT" => ParamType.Short,
            "UINT" => ParamType.UInt,
            "INT" => ParamType.Int,
            "UNICODE" => ParamType.Unicode,
            "ASCF" => ParamType.Ascf,
            "DOUBLE" => ParamType.Double,
            "FLOAT" => ParamType.Float,
            "LONG" => ParamType.Long,
            "RGBA" => ParamType.Rgba,
            "RGB" => ParamType.Rgb,
            "HEX" => ParamType.Hex,
            "MAP_INT" => ParamType.MapInt,
            _ => throw new NotSupportedException($"Unknown reader type '{reader}'"),
        };

    private static bool MatchesPattern(string fileName, string pattern)
    {
        // Chronicle XML patterns are already Java/PCRE-ish regexes (e.g. itemname-[\w]+\.dat).
        string regex = "^" + pattern + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(
            fileName,
            regex,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
            | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }

    private static string Attr(XElement el, string name) =>
        el.Attribute(name)?.Value
        ?? throw new InvalidDataException($"Missing attribute '{name}' on <{el.Name.LocalName}>");

    private static bool BoolAttr(XElement el, string name, bool def)
    {
        string? v = el.Attribute(name)?.Value;
        if (v is null)
            return def;
        return v.Equals("true", StringComparison.OrdinalIgnoreCase);
    }
}
