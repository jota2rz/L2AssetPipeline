using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace L2.Convert.Map;

/// <summary>
/// UE2 Shader <c>Opacity</c> is a separate texture from Diffuse. glTF baseColor has one
/// RGBA slot — bake diffuse RGB + opacity alpha so PF_Translucent brushes (water) match
/// the authored opacity channel instead of inventing a constant factor or using the
/// diffuse sheet's unrelated alpha (e.g. ocean011 α≈0.25 vs base1 α=150/255).
/// </summary>
public static class BrushOpacityBake
{
    public static string Ensure(string diffusePngPath, string opacityPngPath)
    {
        string dir = Path.GetDirectoryName(diffusePngPath) ?? ".";
        string name = Path.GetFileNameWithoutExtension(diffusePngPath);
        string dest = Path.Combine(dir, name + "_opac.png");

        var diffInfo = new FileInfo(diffusePngPath);
        var opacInfo = new FileInfo(opacityPngPath);
        var destInfo = new FileInfo(dest);
        if (destInfo.Exists
            && destInfo.LastWriteTimeUtc >= diffInfo.LastWriteTimeUtc
            && destInfo.LastWriteTimeUtc >= opacInfo.LastWriteTimeUtc)
            return dest;

        using var diffuse = Image.Load<Rgba32>(diffusePngPath);
        using var opacity = Image.Load<Rgba32>(opacityPngPath);
        if (opacity.Width != diffuse.Width || opacity.Height != diffuse.Height)
            opacity.Mutate(ctx => ctx.Resize(diffuse.Width, diffuse.Height));

        for (int y = 0; y < diffuse.Height; y++)
        {
            for (int x = 0; x < diffuse.Width; x++)
            {
                Rgba32 d = diffuse[x, y];
                Rgba32 o = opacity[x, y];
                // Prefer opacity alpha; if the sheet is fully opaque, use luminance
                // (common for grayscale opacity textures).
                byte a = o.A < 250 ? o.A : (byte)Math.Max(o.R, Math.Max(o.G, o.B));
                d.A = a;
                diffuse[x, y] = d;
            }
        }

        diffuse.SaveAsPng(dest);
        return dest;
    }
}
