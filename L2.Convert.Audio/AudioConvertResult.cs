namespace L2.Convert.Audio;

public sealed class AudioConvertResult
{
    public bool Success { get; }
    public string Message { get; }
    public int Converted { get; }
    public int Skipped { get; }
    public int Failed { get; }
    public string InputPath { get; }
    public string OutputPath { get; }

    private AudioConvertResult(
        bool success,
        string message,
        string inputPath,
        string outputPath,
        int converted = 0,
        int skipped = 0,
        int failed = 0)
    {
        Success = success;
        Message = message;
        InputPath = inputPath;
        OutputPath = outputPath;
        Converted = converted;
        Skipped = skipped;
        Failed = failed;
    }

    public static AudioConvertResult Ok(
        string input,
        string output,
        string message,
        int converted,
        int skipped,
        int failed) =>
        new(true, message, input, output, converted, skipped, failed);

    public static AudioConvertResult Fail(string input, string output, string message) =>
        new(false, message, input, output);
}
