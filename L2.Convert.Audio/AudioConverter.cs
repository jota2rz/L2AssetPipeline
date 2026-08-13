using L2.UnrealPackageReader;

namespace L2.Convert.Audio;

/// <summary>
/// Converts Interlude audio: UAX → WAV (USound RawData) and L2SD/OGG → standard OGG.
/// </summary>
public sealed class AudioConverter
{
    public AudioConvertResult Convert(AudioConvertRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string inputPath = Path.GetFullPath(request.InputPath);
        string outputPath = Path.GetFullPath(request.OutputPath);

        if (!File.Exists(inputPath) && !Directory.Exists(inputPath))
            return AudioConvertResult.Fail(inputPath, outputPath, "Input path not found.");

        try
        {
            var attr = File.GetAttributes(inputPath);
            if (attr.HasFlag(FileAttributes.Directory))
                return ConvertDirectory(inputPath, outputPath, request.Overwrite);

            string category = GuessCategory(inputPath) ?? DefaultCategoryForExt(inputPath);
            string destDir = Path.Combine(outputPath, category);
            return ConvertSingleFile(inputPath, destDir, request.Overwrite);
        }
        catch (Exception ex)
        {
            return AudioConvertResult.Fail(inputPath, outputPath, ex.Message);
        }
    }

    private AudioConvertResult ConvertDirectory(string inputDir, string outputRoot, bool overwrite)
    {
        int converted = 0, skipped = 0, failed = 0;

        // If input is already a category folder (music/sounds/Voice), write flat into outputRoot.
        string inputLeaf = Path.GetFileName(inputDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (inputLeaf.Equals("sounds", StringComparison.OrdinalIgnoreCase)
            || inputLeaf.Equals("music", StringComparison.OrdinalIgnoreCase)
            || inputLeaf.Equals("voice", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string file in Directory.EnumerateFiles(inputDir, "*.*", SearchOption.AllDirectories))
            {
                if (!IsAudioExt(Path.GetExtension(file)))
                    continue;

                string? parent = Path.GetDirectoryName(file);
                string rel = parent == null ? "" : Path.GetRelativePath(inputDir, parent);
                string fileDest = string.IsNullOrEmpty(rel) || rel == "."
                    ? outputRoot
                    : Path.Combine(outputRoot, rel);

                Accumulate(ConvertSingleFile(file, fileDest, overwrite),
                    ref converted, ref skipped, ref failed);
            }

            string msgCat = $"Audio convert: {converted} written, {skipped} skipped, {failed} failed → {outputRoot}";
            bool okCat = failed == 0 || converted > 0;
            return okCat
                ? AudioConvertResult.Ok(inputDir, outputRoot, msgCat, converted, skipped, failed)
                : AudioConvertResult.Fail(inputDir, outputRoot, msgCat);
        }

        bool sawKnownLayout = false;

        foreach (string category in new[] { "sounds", "music", "Voice" })
        {
            string catDir = Path.Combine(inputDir, category);
            if (!Directory.Exists(catDir))
                continue;

            sawKnownLayout = true;
            string outCategory = category.Equals("Voice", StringComparison.OrdinalIgnoreCase)
                ? "voice"
                : category.ToLowerInvariant();
            string destDir = Path.Combine(outputRoot, outCategory);

            foreach (string file in Directory.EnumerateFiles(catDir, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file);
                if (!IsAudioExt(ext))
                    continue;

                string? parent = Path.GetDirectoryName(file);
                string rel = parent == null ? "" : Path.GetRelativePath(catDir, parent);
                string fileDest = string.IsNullOrEmpty(rel) || rel == "."
                    ? destDir
                    : Path.Combine(destDir, rel);

                Accumulate(ConvertSingleFile(file, fileDest, overwrite),
                    ref converted, ref skipped, ref failed);
            }
        }

        if (!sawKnownLayout)
        {
            foreach (string file in Directory.EnumerateFiles(inputDir, "*.*", SearchOption.AllDirectories))
            {
                if (!IsAudioExt(Path.GetExtension(file)))
                    continue;

                string category = GuessCategory(file) ?? DefaultCategoryForExt(file);
                string destDir = Path.Combine(outputRoot, category);
                Accumulate(ConvertSingleFile(file, destDir, overwrite),
                    ref converted, ref skipped, ref failed);
            }
        }

        string msg = $"Audio convert: {converted} written, {skipped} skipped, {failed} failed → {outputRoot}";
        bool ok = failed == 0 || converted > 0;
        return ok
            ? AudioConvertResult.Ok(inputDir, outputRoot, msg, converted, skipped, failed)
            : AudioConvertResult.Fail(inputDir, outputRoot, msg);
    }

    private AudioConvertResult ConvertSingleFile(string inputFile, string destDir, bool overwrite)
    {
        string ext = Path.GetExtension(inputFile);
        if (ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
            return ConvertOggFile(inputFile, destDir, overwrite);
        if (ext.Equals(".uax", StringComparison.OrdinalIgnoreCase))
            return ConvertUaxFile(inputFile, destDir, overwrite);
        return AudioConvertResult.Fail(inputFile, destDir, $"Unsupported audio input '{ext}'.");
    }

    private static AudioConvertResult ConvertOggFile(string inputFile, string destDir, bool overwrite)
    {
        Directory.CreateDirectory(destDir);
        string stem = Path.GetFileNameWithoutExtension(inputFile);
        string oggOut = Path.Combine(destDir, stem + ".ogg");
        string wavOut = Path.Combine(destDir, stem + ".wav");

        byte[] raw = File.ReadAllBytes(inputFile);
        var norm = OggNormalizer.Normalize(raw);
        if (norm.Kind == OggNormalizer.NormalizeKind.NotOgg)
            return AudioConvertResult.Fail(inputFile, destDir, "Not a recognizable OGG/L2SD file.");

        bool toWav = OggWavTranscoder.NeedsUnityWavTranscode(norm.Data);
        string outFile = toWav ? wavOut : oggOut;
        string otherFile = toWav ? oggOut : wavOut;

        if (!overwrite && File.Exists(outFile))
            return AudioConvertResult.Ok(inputFile, outFile, $"Skipped existing {Path.GetExtension(outFile)}.", 0, 1, 0);

        try
        {
            if (toWav)
            {
                // Decode via temp normalized ogg so NVorbis sees OggS magic
                string temp = Path.Combine(Path.GetTempPath(), "l2-norm-" + Guid.NewGuid().ToString("N") + ".ogg");
                try
                {
                    File.WriteAllBytes(temp, norm.Data);
                    OggWavTranscoder.TranscodeFileToWav(temp, wavOut);
                }
                finally
                {
                    try { File.Delete(temp); } catch { /* ignore */ }
                }

                if (File.Exists(oggOut))
                    File.Delete(oggOut);
            }
            else
            {
                File.WriteAllBytes(oggOut, norm.Data);
                if (File.Exists(wavOut))
                    File.Delete(wavOut);
            }

            // Clean opposite extension left from prior runs when overwrite
            if (overwrite && File.Exists(otherFile) && !otherFile.Equals(outFile, StringComparison.OrdinalIgnoreCase))
            {
                // already deleted above for the common cases
            }

            string magicNote = norm.Kind == OggNormalizer.NormalizeKind.L2SdRestored ? "L2SD→OggS" : "OggS";
            string formatNote = toWav ? "legacy Vorbis→WAV (FSBTool)" : "OGG";
            Console.WriteLine($"  {stem}: {magicNote}, {formatNote}");
            return AudioConvertResult.Ok(inputFile, outFile, $"{formatNote}: {Path.GetFileName(outFile)}", 1, 0, 0);
        }
        catch (Exception ex)
        {
            return AudioConvertResult.Fail(inputFile, outFile, $"OGG convert failed: {ex.Message}");
        }
    }

    private AudioConvertResult ConvertUaxFile(string inputFile, string destDir, bool overwrite)
    {
        using var pkg = UnrealLoader.LoadPackage(inputFile);
        var reader = new Ue2SoundReader(pkg);
        string packageOut = Path.Combine(destDir, pkg.PackageName);
        Directory.CreateDirectory(packageOut);

        int converted = 0, skipped = 0, failed = 0;

        for (int i = 0; i < pkg.Exports.Count; i++)
        {
            Ue2SoundReader.SoundInfo? sound;
            try
            {
                sound = reader.ReadSound(pkg.Exports[i]);
            }
            catch (Exception ex)
            {
                string expName = pkg.GetName(pkg.Exports[i].ObjectNameIndex);
                Console.Error.WriteLine($"  WARN: ReadSound failed for '{expName}' in {pkg.PackageName}: {ex.Message}");
                failed++;
                continue;
            }

            if (sound == null)
                continue;

            string fileExt = NormalizeExtension(sound.FileType, sound.Data);
            string outFile = Path.Combine(packageOut, sound.Name + fileExt);

            if (!overwrite && File.Exists(outFile))
            {
                skipped++;
                continue;
            }

            try
            {
                byte[] payload = sound.Data;
                if (fileExt.Equals(".ogg", StringComparison.OrdinalIgnoreCase))
                {
                    var norm = OggNormalizer.Normalize(payload);
                    if (norm.Kind != OggNormalizer.NormalizeKind.NotOgg)
                        payload = norm.Data;
                }

                File.WriteAllBytes(outFile, payload);
                converted++;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"  WARN: Write failed for '{sound.Name}': {ex.Message}");
                failed++;
            }
        }

        string msg = $"{pkg.PackageName}: {converted} sounds, {skipped} skipped, {failed} failed";
        Console.WriteLine($"  {msg}");
        bool ok = failed == 0 || converted > 0;
        return ok
            ? AudioConvertResult.Ok(inputFile, packageOut, msg, converted, skipped, failed)
            : AudioConvertResult.Fail(inputFile, packageOut, msg);
    }

    private static void Accumulate(AudioConvertResult r, ref int converted, ref int skipped, ref int failed)
    {
        converted += r.Converted;
        skipped += r.Skipped;
        failed += r.Failed;
        if (!r.Success && r.Converted == 0 && r.Skipped == 0)
            failed++;
    }

    private static bool IsAudioExt(string ext) =>
        ext.Equals(".uax", StringComparison.OrdinalIgnoreCase)
        || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeExtension(string fileType, byte[] data)
    {
        string ft = (fileType ?? "").Trim().TrimStart('.');
        if (ft.Equals("wav", StringComparison.OrdinalIgnoreCase)
            || ft.Equals("wave", StringComparison.OrdinalIgnoreCase))
            return ".wav";
        if (ft.Equals("ogg", StringComparison.OrdinalIgnoreCase)
            || ft.Equals("oga", StringComparison.OrdinalIgnoreCase))
            return ".ogg";

        if (data.Length >= 4
            && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F')
            return ".wav";
        if (data.Length >= 4
            && ((data[0] == (byte)'O' && data[1] == (byte)'g' && data[2] == (byte)'g' && data[3] == (byte)'S')
                || (data[0] == (byte)'L' && data[1] == (byte)'2' && data[2] == (byte)'S' && data[3] == (byte)'D')))
            return ".ogg";

        return string.IsNullOrEmpty(ft) ? ".wav" : "." + ft.ToLowerInvariant();
    }

    private static string? GuessCategory(string path)
    {
        string full = Path.GetFullPath(path);
        var parts = full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            if (parts[i].Equals("sounds", StringComparison.OrdinalIgnoreCase)) return "sounds";
            if (parts[i].Equals("music", StringComparison.OrdinalIgnoreCase)) return "music";
            if (parts[i].Equals("voice", StringComparison.OrdinalIgnoreCase)) return "voice";
        }

        return null;
    }

    private static string DefaultCategoryForExt(string path)
    {
        string ext = Path.GetExtension(path);
        if (ext.Equals(".uax", StringComparison.OrdinalIgnoreCase)) return "sounds";
        return "music";
    }
}
