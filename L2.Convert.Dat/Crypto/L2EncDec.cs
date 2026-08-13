using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace L2.Convert.Dat.Crypto;

/// <summary>
/// C# port of open-l2encdec decode path (XOR 111/120/121, Blowfish 211/212, RSA 411–414).
/// Interlude system/*.dat uses Lineage2Ver413 (RSA + zlib).
/// </summary>
public static class L2EncDec
{
    public const int HeaderSize = 28;
    public const int TailSize = 20;
    public const string HeaderPrefix = "Lineage2Ver";

    private const int RsaBlockSize = 128;
    private const int RsaBodySize = 124;

    // open-l2encdec MODERN_RSA_PARAMS (default for 411–414 unless legacy flag).
    private const string ModernModulusHex =
        "75b4d6de5c016544068a1acf125869f43d2e09fc55b8b1e289556daf9b8757635593446288b3653da1ce91c87bb1a5c18f16323495c55d7d72c0890a83f69bfd1fd9434eb1c02f3e4679edfa43309319070129c267c85604d87bb65bae205de3707af1d2108881abb567c3b3d069ae67c3a4c6a3aa93d26413d4c66094ae2039";
    private const string ModernPrivateExpHex = "1d";

    private static readonly Dictionary<int, string> LegacyModuli = new()
    {
        [411] = "8c9d5da87b30f5d7cd9dc88c746eaac5bb180267fa11737358c4c95d9adf59dd37689f9befb251508759555d6fe0eca87bebe0a10712cf0ec245af84cd22eb4cb675e98eaf5799fca62a20a2baa4801d5d70718dcd43283b8428f1387aec6600f937bfc7bb72404d187d3a9c438f1ffce9ce365dccf754232ff6def038a41385",
        [412] = "a465134799cf2c45087093e7d0f0f144e6d528110c08f674730d436e40827330eccea46e70acf10cdda7d8f710e3b44dcca931812d76cd7494289bca8b73823f57efc0515b97e4a2a02612ccfa719cf7885104b06f2e7e2cc967b62e3d3b1aadb925db94cbc8cd3070a4bb13f7e202c7733a67b1b94c1ebc0afcbe1a63b448cf",
        [413] = "97df398472ddf737ef0a0cd17e8d172f0fef1661a38a8ae1d6e829bc1c6e4c3cfc19292dda9ef90175e46e7394a18850b6417d03be6eea274d3ed1dde5b5d7bde72cc0a0b71d03608655633881793a02c9a67d9ef2b45eb7c08d4be329083ce450e68f7867b6749314d40511d09bc5744551baa86a89dc38123dc1668fd72d83",
        [414] = "ad70257b2316ce09dfaf2ebc3f63b3d673b0c98a403950e26bb87379b11e17aed0e45af23e7171e5ec1fbc8d1ae32ffb7801b31266eef9c334b53469d4b7cbe83284273d35a9aab49b453e7012f374496c65f8089f5d134b0eb3d1e3b22051ed5977a6dd68c4f85785dfcc9f4412c81681944fc4b8ce27caf0242deaa5762e8d",
    };

    private static readonly Dictionary<int, string> LegacyPrivateExps = new()
    {
        [411] = "1d",
        [412] = "25",
        [413] = "35",
        [414] = "25",
    };

    public static int DetectProtocol(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            return 0;

        string header = Encoding.Unicode.GetString(data[..HeaderSize]);
        if (!header.StartsWith(HeaderPrefix, StringComparison.Ordinal))
            return 0;

        return int.TryParse(header.AsSpan(HeaderPrefix.Length), out int protocol) ? protocol : 0;
    }

    public static int DetectProtocol(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        Span<byte> header = stackalloc byte[HeaderSize];
        int read = fs.Read(header);
        return read < HeaderSize ? 0 : DetectProtocol(header);
    }

    public static byte[] DecodeFile(string filePath, bool useLegacyRsa = false)
    {
        byte[] input = File.ReadAllBytes(filePath);
        int protocol = DetectProtocol(input);
        if (protocol == 0)
            throw new InvalidDataException($"Not an L2-encrypted file: {filePath}");

        string filename = Path.GetFileName(filePath);
        return Decode(input, protocol, filename, useLegacyRsa);
    }

    public static byte[] Decode(ReadOnlySpan<byte> input, int protocol, string filename = "", bool useLegacyRsa = false)
    {
        if (input.Length < HeaderSize + TailSize)
            throw new InvalidDataException("Input too short for L2 header+tail.");

        ReadOnlySpan<byte> body = input.Slice(HeaderSize, input.Length - HeaderSize - TailSize);

        return protocol switch
        {
            111 => XorConstant(body, 0xAC),
            120 => XorPositional(body, 0xE6),
            121 => XorConstant(body, FilenameXorKey(filename)),
            211 or 212 => throw new NotSupportedException($"Blowfish protocol {protocol} not needed for Interlude DAT; use open-l2encdec if required."),
            411 or 412 or 413 or 414 => DecodeRsa(body, protocol, useLegacyRsa),
            _ => throw new NotSupportedException($"Unsupported L2 protocol {protocol}."),
        };
    }

    public static byte FilenameXorKey(string filename)
    {
        string name = Path.GetFileName(filename).ToLowerInvariant();
        int acc = 0;
        foreach (char c in name)
            acc += c;
        return (byte)(acc & 0xFF);
    }

    private static byte[] XorConstant(ReadOnlySpan<byte> body, byte key)
    {
        byte[] output = body.ToArray();
        for (int i = 0; i < output.Length; i++)
            output[i] ^= key;
        return output;
    }

    private static byte[] XorPositional(ReadOnlySpan<byte> body, int startIndex)
    {
        byte[] output = body.ToArray();
        int ind = startIndex;
        for (int i = 0; i < output.Length; i++)
            output[i] ^= (byte)PositionalKey(ind++);
        return output;
    }

    private static int PositionalKey(int index)
    {
        int d1 = index & 0xf;
        int d2 = (index >> 4) & 0xf;
        int d3 = (index >> 8) & 0xf;
        int d4 = (index >> 12) & 0xf;
        return ((d2 ^ d4) << 4) | (d1 ^ d3);
    }

    private static byte[] DecodeRsa(ReadOnlySpan<byte> body, int protocol, bool useLegacyRsa)
    {
        if (body.Length % RsaBlockSize != 0)
            throw new InvalidDataException($"RSA body length {body.Length} is not a multiple of {RsaBlockSize}.");

        string modHex = useLegacyRsa ? LegacyModuli[protocol] : ModernModulusHex;
        string expHex = useLegacyRsa ? LegacyPrivateExps[protocol] : ModernPrivateExpHex;
        BigInteger modulus = HexToBigInteger(modHex);
        BigInteger exponent = HexToBigInteger(expHex);

        byte[] bodyBytes = body.ToArray();
        byte[] decrypted = new byte[bodyBytes.Length];
        int blocks = bodyBytes.Length / RsaBlockSize;

        Parallel.For(0, blocks, i =>
        {
            int offset = i * RsaBlockSize;
            Span<byte> block = decrypted.AsSpan(offset, RsaBlockSize);
            bodyBytes.AsSpan(offset, RsaBlockSize).CopyTo(block);

            var bi = new BigInteger(block, isUnsigned: true, isBigEndian: true);
            BigInteger result = BigInteger.ModPow(bi, exponent, modulus);
            byte[] written = result.ToByteArray(isUnsigned: true, isBigEndian: true);
            block.Clear();
            written.AsSpan().CopyTo(block[(RsaBlockSize - written.Length)..]);
        });

        byte[] compressed = RemoveRsaPadding(decrypted);
        return ZlibUnpack(compressed);
    }

    private static byte[] RemoveRsaPadding(ReadOnlySpan<byte> input)
    {
        using var ms = new MemoryStream(input.Length);
        for (int offset = 0; offset + RsaBlockSize <= input.Length; offset += RsaBlockSize)
        {
            int sizeByte = input[offset + 3];
            int chunkSize = Math.Min(sizeByte, RsaBodySize);
            int dataOffset = offset + RsaBlockSize - Align4(chunkSize);
            if (dataOffset + chunkSize > input.Length)
                break;
            ms.Write(input.Slice(dataOffset, chunkSize));
        }
        return ms.ToArray();
    }

    private static int Align4(int x) => (x + 3) & ~3;

    private static byte[] ZlibUnpack(ReadOnlySpan<byte> input)
    {
        if (input.Length < 4)
            throw new InvalidDataException("RSA payload missing zlib size header.");

        int expected = BitConverter.ToInt32(input[..4]);
        using var inputStream = new MemoryStream(input[4..].ToArray());
        using var zlib = new ZLibStream(inputStream, CompressionMode.Decompress);
        using var output = new MemoryStream(expected > 0 ? expected : 4096);
        zlib.CopyTo(output);
        byte[] result = output.ToArray();
        if (expected > 0 && result.Length != expected)
            throw new InvalidDataException($"Zlib size mismatch: got {result.Length}, expected {expected}.");
        return result;
    }

    private static BigInteger HexToBigInteger(string hex)
    {
        if (hex.Length % 2 != 0)
            hex = "0" + hex;
        byte[] bytes = System.Convert.FromHexString(hex);
        return new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
    }
}
