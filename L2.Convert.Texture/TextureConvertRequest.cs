namespace L2.Convert.Texture;

public enum TextureOutputFormat
{
    Dds,
    Png,
    Tga,
}

public sealed record TextureConvertRequest(
    string InputPath,
    string OutputPath,
    bool Overwrite = false,
    TextureOutputFormat OutputFormat = TextureOutputFormat.Tga
);
