namespace L2.Convert.Audio;

public sealed class AudioConvertRequest
{
    public string InputPath { get; }
    public string OutputPath { get; }
    public bool Overwrite { get; }

    public AudioConvertRequest(string inputPath, string outputPath, bool overwrite = false)
    {
        InputPath = inputPath;
        OutputPath = outputPath;
        Overwrite = overwrite;
    }
}
