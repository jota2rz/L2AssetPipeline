using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace L2.Convert.Mesh;

/// <summary>
/// UE <c>OB_Brighten</c> (additive) sprites often ship with opaque alpha and black RGB.
/// glTF BLEND still draws that black quad; bake luminance into alpha so black is transparent.
/// </summary>
public static class AdditiveAlphaPng
{
    public static string Ensure(string sourcePngPath)
    {
        string dir = Path.GetDirectoryName(sourcePngPath) ?? ".";
        string name = Path.GetFileNameWithoutExtension(sourcePngPath);
        string dest = Path.Combine(dir, name + "_brighten.png");

        var srcInfo = new FileInfo(sourcePngPath);
        var destInfo = new FileInfo(dest);
        if (destInfo.Exists && destInfo.LastWriteTimeUtc >= srcInfo.LastWriteTimeUtc)
            return dest;

        using var image = Image.Load<Rgba32>(sourcePngPath);
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height; y++)
            {
                Span<Rgba32> row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    ref Rgba32 p = ref row[x];
                    byte a = Math.Max(p.R, Math.Max(p.G, p.B));
                    p.A = a;
                }
            }
        });
        image.SaveAsPng(dest);
        return dest;
    }
}
