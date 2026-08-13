using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace L2.Convert.Dat.Export;

/// <summary>
/// Writes Unity YAML ScriptableObject assets + companion JSON for L2 DAT tables.
/// </summary>
public static class UnityDatAssetWriter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    public static void WriteTable(
        string outputDir,
        string tableName,
        string version,
        IReadOnlyList<Dictionary<string, object?>> rows,
        string scriptGuid)
    {
        Directory.CreateDirectory(outputDir);

        string jsonPath = Path.Combine(outputDir, $"{tableName}.json");
        string assetPath = Path.Combine(outputDir, $"{tableName}.asset");
        string metaPath = assetPath + ".meta";

        var serializableRows = rows.Select(RowToJsonObject).ToList();
        string json = JsonSerializer.Serialize(new
        {
            table = tableName,
            version,
            rowCount = rows.Count,
            rows = serializableRows,
        }, JsonOpts);
        File.WriteAllText(jsonPath, json, Encoding.UTF8);

        string assetGuid = StableGuid($"{tableName}.asset");
        string yaml = BuildYaml(tableName, version, rows.Count, json, scriptGuid);
        File.WriteAllText(assetPath, yaml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(metaPath, BuildMeta(assetGuid), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static Dictionary<string, object?> RowToJsonObject(Dictionary<string, object?> row)
    {
        var o = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in row)
            o[kv.Key] = Normalize(kv.Value);
        return o;
    }

    private static object? Normalize(object? value) => value switch
    {
        null => null,
        string or int or long or float or double or bool => value,
        IEnumerable<object?> list => list.Select(Normalize).ToList(),
        _ => System.Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    private static string BuildYaml(string tableName, string version, int rowCount, string json, string scriptGuid)
    {
        string escaped = json
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        string oneLine = Regex.Replace(escaped, "\r?\n", "\\n");

        return string.Join('\n',
            "%YAML 1.1",
            "%TAG !u! tag:unity3d.com,2011:",
            "--- !u!114 &11400000",
            "MonoBehaviour:",
            "  m_ObjectHideFlags: 0",
            "  m_CorrespondingSourceObject: {fileID: 0}",
            "  m_PrefabInstance: {fileID: 0}",
            "  m_PrefabAsset: {fileID: 0}",
            "  m_GameObject: {fileID: 0}",
            "  m_Enabled: 1",
            "  m_EditorHideFlags: 0",
            $"  m_Script: {{fileID: 11500000, guid: {scriptGuid}, type: 3}}",
            $"  m_Name: {tableName}",
            "  m_EditorClassIdentifier: ",
            $"  tableName: {tableName}",
            $"  version: {version}",
            $"  rowCount: {rowCount}",
            $"  rowsJson: \"{oneLine}\"",
            "");
    }

    private static string BuildMeta(string guid) =>
        string.Join('\n',
            "fileFormatVersion: 2",
            $"guid: {guid}",
            "NativeFormatImporter:",
            "  externalObjects: {}",
            "  mainObjectFileID: 11400000",
            "  userData: ",
            "  assetBundleName: ",
            "  assetBundleVariant: ",
            "");

    public static string StableGuid(string seed)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes("L2.Convert.Dat|" + seed));
        return System.Convert.ToHexString(hash).ToLowerInvariant();
    }
}
