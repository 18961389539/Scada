using System.Globalization;
using System.Text;
using System.Xml;
using Scada.Core.Enums;

namespace Scada.Core.Protocols;

public sealed record Iec61850SclAttribute(
    string IedName,
    string LogicalDevice,
    string LogicalNode,
    string Fc,
    string Path,
    string NodeId,
    string? Cdc,
    string BType,
    TagDataType DataType,
    bool Writable,
    string SuggestedName);

public sealed record Iec61850SclDocument(
    IReadOnlyList<string> IedNames,
    IReadOnlyList<Iec61850SclAttribute> Attributes);

/// <summary>
/// 离线解析 SCD/ICD/CID。只用 System.Xml，不依赖 MMS 库，也不访问现场设备。
/// </summary>
public static class Iec61850Scl
{
    public const int MaxAttributes = 5000;
    public const int MaxXmlBytes = 8 * 1024 * 1024;

    public static bool TryParse(string xml, out Iec61850SclDocument document, out string? error)
    {
        document = new([], []);
        error = null;
        if (string.IsNullOrWhiteSpace(xml)) { error = "SCL 内容为空"; return false; }
        if (Encoding.UTF8.GetByteCount(xml) > MaxXmlBytes) { error = "SCL 文件过大（最多 8 MB）"; return false; }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true
        };
        XmlDocument dom;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            dom = new XmlDocument { XmlResolver = null };
            dom.Load(reader);
        }
        catch (XmlException ex)
        {
            error = $"无法解析 SCL：{ex.Message}";
            return false;
        }

        if (dom.DocumentElement is null || !Local(dom.DocumentElement, "SCL"))
        {
            error = "未识别为 SCL：根元素须为 SCL";
            return false;
        }

        var templates = ReadTemplates(dom.DocumentElement);
        var ieds = new List<string>();
        var attributes = new List<Iec61850SclAttribute>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ied in Descendants(dom.DocumentElement, "IED"))
        {
            var iedName = Attr(ied, "name");
            if (string.IsNullOrWhiteSpace(iedName)) continue;
            ieds.Add(iedName);
            foreach (var ld in Descendants(ied, "LDevice"))
            {
                var inst = Attr(ld, "inst");
                var logicalDevice = iedName + inst;
                foreach (var ln in ChildrenNamed(ld, "LN0", "LN"))
                {
                    var lnName = Attr(ln, "prefix") + Attr(ln, "lnClass") + Attr(ln, "inst");
                    var lnType = Attr(ln, "lnType");
                    IReadOnlyList<Leaf> leaves = templates.TryGetValue(lnType, out var fromType)
                        ? fromType
                        : ReadInstantiated(ln, templates);
                    foreach (var leaf in leaves)
                    {
                        if (attributes.Count >= MaxAttributes) break;
                        var nodeId = $"{logicalDevice}/{lnName}.{leaf.Fc}.{leaf.Path}";
                        if (!Iec61850Reference.TryParse(nodeId, out _, out _)) continue;
                        if (!TryMapType(leaf.BType, out var dataType)) continue;
                        var writable = leaf.Fc is "CO" or "SP" or "SE" or "CF" or "DC";
                        var suggested = UniqueName(names, lnName, leaf.Path);
                        attributes.Add(new(
                            iedName, logicalDevice, lnName, leaf.Fc, leaf.Path, nodeId,
                            leaf.Cdc, leaf.BType, dataType, writable, suggested));
                    }
                }
            }
        }

        if (ieds.Count == 0)
        {
            error = "未识别为 SCL：文件中没有 IED";
            return false;
        }

        document = new(ieds, attributes);
        return true;
    }

    private readonly record struct Leaf(string Fc, string Path, string BType, string? Cdc);

    private static Dictionary<string, List<Leaf>> ReadTemplates(XmlElement root)
    {
        var templates = ChildrenNamed(root, "DataTypeTemplates").FirstOrDefault();
        var daTypes = new Dictionary<string, List<(string Name, string BType, string Type)>>(StringComparer.Ordinal);
        var doTypes = new Dictionary<string, DoType>(StringComparer.Ordinal);
        var lnTypes = new Dictionary<string, List<Leaf>>(StringComparer.Ordinal);
        if (templates is null) return lnTypes;

        foreach (var da in ChildrenNamed(templates, "DAType"))
        {
            var id = Attr(da, "id");
            if (id.Length == 0) continue;
            var members = new List<(string, string, string)>();
            foreach (var bda in ChildrenNamed(da, "BDA"))
                members.Add((Attr(bda, "name"), Attr(bda, "bType"), Attr(bda, "type")));
            daTypes[id] = members;
        }

        foreach (var dt in ChildrenNamed(templates, "DOType"))
        {
            var id = Attr(dt, "id");
            if (id.Length == 0) continue;
            var das = new List<DaRef>();
            var sdos = new List<(string Name, string Type)>();
            foreach (var da in ChildrenNamed(dt, "DA"))
                das.Add(new(Attr(da, "name"), Attr(da, "fc"), Attr(da, "bType"), Attr(da, "type")));
            foreach (var sdo in ChildrenNamed(dt, "SDO"))
                sdos.Add((Attr(sdo, "name"), Attr(sdo, "type")));
            doTypes[id] = new(Attr(dt, "cdc"), das, sdos);
        }

        foreach (var ln in ChildrenNamed(templates, "LNodeType"))
        {
            var id = Attr(ln, "id");
            if (id.Length == 0) continue;
            var leaves = new List<Leaf>();
            foreach (var d in ChildrenNamed(ln, "DO"))
                ExpandDo(Attr(d, "name"), Attr(d, "type"), doTypes, daTypes, leaves, 0);
            lnTypes[id] = leaves;
        }

        return lnTypes;
    }

    private readonly record struct DaRef(string Name, string Fc, string BType, string Type);
    private sealed record DoType(string Cdc, List<DaRef> Das, List<(string Name, string Type)> Sdos);

    private static void ExpandDo(
        string prefix, string typeId,
        Dictionary<string, DoType> doTypes,
        Dictionary<string, List<(string Name, string BType, string Type)>> daTypes,
        List<Leaf> leaves, int depth)
    {
        if (depth > 8 || !doTypes.TryGetValue(typeId, out var dt)) return;
        foreach (var da in dt.Das)
        {
            if (string.IsNullOrEmpty(da.Fc) || string.IsNullOrEmpty(da.Name)) continue;
            var path = prefix.Length == 0 ? da.Name : prefix + "." + da.Name;
            if (IsStruct(da.BType) && da.Type.Length > 0 && daTypes.TryGetValue(da.Type, out var members))
                ExpandDa(path, da.Fc, dt.Cdc, members, daTypes, leaves, 0);
            else
                leaves.Add(new(da.Fc, path, da.BType, dt.Cdc));
        }
        foreach (var (name, type) in dt.Sdos)
        {
            if (name.Length == 0) continue;
            var path = prefix.Length == 0 ? name : prefix + "." + name;
            ExpandDo(path, type, doTypes, daTypes, leaves, depth + 1);
        }
    }

    private static void ExpandDa(
        string prefix, string fc, string? cdc,
        List<(string Name, string BType, string Type)> members,
        Dictionary<string, List<(string Name, string BType, string Type)>> daTypes,
        List<Leaf> leaves, int depth)
    {
        if (depth > 8) return;
        foreach (var (name, bType, type) in members)
        {
            if (name.Length == 0) continue;
            var path = prefix + "." + name;
            if (IsStruct(bType) && type.Length > 0 && daTypes.TryGetValue(type, out var nested))
                ExpandDa(path, fc, cdc, nested, daTypes, leaves, depth + 1);
            else
                leaves.Add(new(fc, path, bType, cdc));
        }
    }

    private static List<Leaf> ReadInstantiated(XmlElement ln, Dictionary<string, List<Leaf>> templates)
    {
        // 没有 lnType 模板时，尽量从已实例化的 DOI/DAI 收集；缺少功能约束则无法生成合法 NodeId。
        _ = templates;
        var leaves = new List<Leaf>();
        foreach (var doi in ChildrenNamed(ln, "DOI"))
            WalkInstantiated(doi, Attr(doi, "name"), leaves);
        return leaves;
    }

    private static void WalkInstantiated(XmlElement node, string prefix, List<Leaf> leaves)
    {
        var daiOrSdi = ChildrenNamed(node, "DAI", "SDI");
        if (daiOrSdi.Count == 0)
        {
            var fc = Attr(node, "fc");
            var bType = Attr(node, "bType");
            if (fc.Length > 0 && prefix.Length > 0)
                leaves.Add(new(fc, prefix, bType.Length == 0 ? "FLOAT32" : bType, null));
            return;
        }
        foreach (var child in daiOrSdi)
        {
            var name = Attr(child, "name");
            if (name.Length == 0) continue;
            var path = prefix.Length == 0 ? name : prefix + "." + name;
            if (Local(child, "SDI")) WalkInstantiated(child, path, leaves);
            else
            {
                var fc = Attr(child, "fc");
                if (fc.Length == 0) fc = Attr(node, "fc");
                var bType = Attr(child, "bType");
                if (fc.Length > 0)
                    leaves.Add(new(fc, path, bType.Length == 0 ? "FLOAT32" : bType, null));
            }
        }
    }

    private static bool IsStruct(string bType) =>
        bType.Equals("Struct", StringComparison.OrdinalIgnoreCase);

    private static bool TryMapType(string bType, out TagDataType dataType)
    {
        dataType = TagDataType.Float;
        switch (bType.Trim())
        {
            case "BOOLEAN":
                dataType = TagDataType.Bool; return true;
            case "INT8":
            case "INT16":
            case "INT32":
            case "INT8U":
            case "INT16U":
            case "INT32U":
            case "INT24":
            case "INT24U":
            case "Enum":
            case "Dbpos":
            case "Check":
            case "Quality":
                dataType = TagDataType.Int32; return true;
            case "INT64":
            case "INT64U":
            case "FLOAT64":
                dataType = TagDataType.Double; return true;
            case "FLOAT32":
            case "":
                dataType = TagDataType.Float; return true;
            case "VisString32":
            case "VisString64":
            case "VisString65":
            case "VisString129":
            case "VisString255":
            case "Unicode255":
            case "Octet64":
                dataType = TagDataType.String; return true;
            default:
                return false;
        }
    }

    private static string UniqueName(HashSet<string> used, string ln, string path)
    {
        var raw = (ln + "_" + path.Replace('.', '_')).Trim('_');
        if (raw.Length == 0) raw = "tag";
        if (raw.Length > 80) raw = raw[..80];
        var name = raw;
        var n = 2;
        while (!used.Add(name))
        {
            var suffix = "_" + n.ToString(CultureInfo.InvariantCulture);
            var stem = raw.Length + suffix.Length > 100 ? raw[..Math.Max(1, 100 - suffix.Length)] : raw;
            name = stem + suffix;
            n++;
        }
        return name;
    }

    private static bool Local(XmlNode node, string name) =>
        string.Equals(node.LocalName, name, StringComparison.Ordinal);

    private static string Attr(XmlElement element, string name) =>
        element.HasAttribute(name) ? element.GetAttribute(name).Trim() : "";

    private static List<XmlElement> ChildrenNamed(XmlElement parent, params string[] names)
    {
        var set = new HashSet<string>(names, StringComparer.Ordinal);
        var list = new List<XmlElement>();
        foreach (XmlNode child in parent.ChildNodes)
        {
            if (child is XmlElement el && set.Contains(el.LocalName))
                list.Add(el);
        }
        return list;
    }

    private static IEnumerable<XmlElement> Descendants(XmlElement parent, string name)
    {
        var list = new List<XmlElement>();
        Walk(parent, name, list);
        return list;
    }

    private static void Walk(XmlElement parent, string name, List<XmlElement> list)
    {
        foreach (XmlNode child in parent.ChildNodes)
        {
            if (child is not XmlElement el) continue;
            if (Local(el, name)) list.Add(el);
            Walk(el, name, list);
        }
    }
}
