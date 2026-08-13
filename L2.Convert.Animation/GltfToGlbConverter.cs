using System;
using System.IO;
using System.Text;

namespace L2.Convert.Animation;

/// <summary>
/// Converts glTF (JSON + BIN) to GLB (binary container) for Unity glTFast import.
/// glTFast prefers .glb files over .gltf+.bin pairs.
/// </summary>
public static class GltfToGlbConverter
{
    public static void Convert(string gltfPath)
    {
        string jsonPath = gltfPath;
        string binPath = Path.ChangeExtension(gltfPath, ".bin");
        string glbPath = Path.ChangeExtension(gltfPath, ".glb");

        if (!File.Exists(jsonPath))
            throw new FileNotFoundException($"glTF not found: {jsonPath}");
        if (!File.Exists(binPath))
            throw new FileNotFoundException($"BIN not found: {binPath}");

        byte[] json = File.ReadAllBytes(jsonPath);
        byte[] bin = File.ReadAllBytes(binPath);

        // Pad JSON to 4-byte alignment with spaces
        int jsonPad = (4 - json.Length % 4) % 4;
        if (jsonPad > 0)
        {
            Array.Resize(ref json, json.Length + jsonPad);
            for (int i = json.Length - jsonPad; i < json.Length; i++)
                json[i] = 0x20;
        }

        // Pad BIN to 4-byte alignment with zeros
        int binPad = (4 - bin.Length % 4) % 4;
        if (binPad > 0)
        {
            Array.Resize(ref bin, bin.Length + binPad);
        }

        // GLB header
        uint magic = 0x46546C67; // "glTF"
        uint version = 2;
        uint totalLength = (uint)(12 + 8 + json.Length + 8 + bin.Length);

        using var fs = File.Create(glbPath);
        var bw = new BinaryWriter(fs);

        // Header
        bw.Write(magic);
        bw.Write(version);
        bw.Write(totalLength);

        // JSON chunk
        bw.Write((uint)json.Length);
        bw.Write(0x4E4F534Au); // "JSON"
        bw.Write(json);

        // BIN chunk
        bw.Write((uint)bin.Length);
        bw.Write(0x004E4942u); // "BIN\0"
        bw.Write(bin);

        Console.WriteLine($"  GLB: {Path.GetFileName(glbPath)} ({totalLength} bytes)");
    }

    /// <summary>
    /// Converts all glTF files in a directory to GLB.
    /// </summary>
    public static int ConvertDirectory(string gltfDir)
    {
        int count = 0;
        foreach (string gltf in Directory.GetFiles(gltfDir, "*.gltf"))
        {
            try
            {
                Convert(gltf);
                count++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  GLB convert error: {Path.GetFileName(gltf)}: {ex.Message}");
            }
        }
        return count;
    }
}