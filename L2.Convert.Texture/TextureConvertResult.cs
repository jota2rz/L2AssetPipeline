namespace L2.Convert.Texture;

public sealed record TextureConvertResult(
    bool Success,
    string Message,
    string InputPath,
    string OutputPath
)
{
    public static TextureConvertResult NotImplemented(string inputPath, string outputPath)
    {
        return new TextureConvertResult(
            false, "Texture conversion is not implemented yet.", inputPath, outputPath);
    }

    public static TextureConvertResult Ok(string inputPath, string outputPath, string message)
    {
        return new TextureConvertResult(true, message, inputPath, outputPath);
    }

    public static TextureConvertResult Fail(string inputPath, string outputPath, string message)
    {
        return new TextureConvertResult(false, message, inputPath, outputPath);
    }
}
