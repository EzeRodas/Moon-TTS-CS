using System.Buffers.Binary;
using System.IO.Compression;
using MoonTTS.Engine.Kokoro;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - KokoroDirectOnnxTests (Class)
            - Dispose() : void
            - KokoroTokenizer_Tokenize_MapsBaseIpaAndFiltersUnknownChars()
            - KokoroTokenizer_Tokenize_UsesZhV11ZhuyinAndToneOverridesOnlyWhenEnabled()
            - KokoroTokenizer_ChunkTokens_SplitsLongSequenceAtPunctuationAndFramesZeros()
            - KokoroTokenizer_ChunkTokens_HardSplitsUnbrokenSequenceAtMaxLimit()
            - KokoroVoiceLoader_ParseNpyFloat32_SupportsV1AndV2AndRejectsBadHeaders()
            - KokoroVoiceLoader_LoadArchive_ReadsBinZipEntriesAndClampsStyleRows()
            - KokoroVoiceLoader_GetStyleVectorMemory_ReturnsZeroEmbeddingForUnknownVoice()
*/

/* Unit tests for direct-ONNX Kokoro tokenizer, chunker, and zero-dependency NPY/BIN voice loader */
public sealed class KokoroDirectOnnxTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "moontts-kokoro-test-" + Guid.NewGuid().ToString("N"));

    /* Initializes an isolated temporary directory */
    public KokoroDirectOnnxTests() => Directory.CreateDirectory(_tempDir);

    /* Deletes the isolated temporary directory */
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    /* Verifies base v1.0 IPA tokenization maps known symbols accurately and drops unmapped characters */
    [Fact]
    public void KokoroTokenizer_Tokenize_MapsBaseIpaAndFiltersUnknownChars()
    {
        long[] tokens = KokoroTokenizer.Tokenize("həˈloʊ\u2603!", isZhV11: false);
        Assert.Equal(new long[] { 50, 83, 156, 54, 57, 135, 5 }, tokens);
    }

    /* Verifies v1.1-zh Zhuyin, Hanzi, and tone overrides apply only when isZhV11 is true */
    [Fact]
    public void KokoroTokenizer_Tokenize_UsesZhV11ZhuyinAndToneOverridesOnlyWhenEnabled()
    {
        long[] baseTokens = KokoroTokenizer.Tokenize("ㄅ1/", isZhV11: false);
        long[] zhTokens = KokoroTokenizer.Tokenize("ㄅ1/", isZhV11: true);

        Assert.Empty(baseTokens);
        Assert.Equal(new long[] { 30, 171, 7 }, zhTokens);
    }

    /* Verifies long sequences split cleanly at sentence punctuation and wrap each chunk in [0, ..., 0] */
    [Fact]
    public void KokoroTokenizer_ChunkTokens_SplitsLongSequenceAtPunctuationAndFramesZeros()
    {
        long[] tokens = Enumerable.Repeat(43L, 600).ToArray();
        tokens[300] = 4; /* '.' */
        tokens[301] = 16; /* ' ' */

        List<long[]> chunks = KokoroTokenizer.ChunkTokens(tokens, maxTokens: 510);

        Assert.Equal(2, chunks.Count);
        Assert.Equal(0L, chunks[0][0]);
        Assert.Equal(0L, chunks[0][^1]);
        Assert.Equal(4L, chunks[0][^2]); /* Ended right after '.' */
        Assert.Equal(0L, chunks[1][0]);
        Assert.Equal(0L, chunks[1][^1]);
        Assert.True(chunks[0].Length <= 512);
        Assert.True(chunks[1].Length <= 512);
    }

    /* Verifies unbroken sequences exceeding maxTokens hard-split without dropping tokens */
    [Fact]
    public void KokoroTokenizer_ChunkTokens_HardSplitsUnbrokenSequenceAtMaxLimit()
    {
        long[] tokens = Enumerable.Repeat(50L, 1100).ToArray();
        List<long[]> chunks = KokoroTokenizer.ChunkTokens(tokens, maxTokens: 510);

        Assert.Equal(3, chunks.Count);
        Assert.Equal(512, chunks[0].Length);
        Assert.Equal(512, chunks[1].Length);
        Assert.Equal(82, chunks[2].Length);
    }

    /* Verifies NPY v1 and v2 float32 parsing and rejection of corrupt magic headers */
    [Fact]
    public void KokoroVoiceLoader_ParseNpyFloat32_SupportsV1AndV2AndRejectsBadHeaders()
    {
        byte[] v1 = BuildNpyBytes(major: 1, [1.5f, -2.25f, 3.0f, 4.75f]);
        byte[] v2 = BuildNpyBytes(major: 2, [0.5f, -0.5f]);
        byte[] bad = "NOTNUMPYDATA"u8.ToArray();

        float[]? parsedV1 = KokoroVoiceLoader.ParseNpyFloat32(v1);
        float[]? parsedV2 = KokoroVoiceLoader.ParseNpyFloat32(v2);

        Assert.Equal(new[] { 1.5f, -2.25f, 3.0f, 4.75f }, parsedV1);
        Assert.Equal(new[] { 0.5f, -0.5f }, parsedV2);
        Assert.Null(KokoroVoiceLoader.ParseNpyFloat32(bad));
    }

    /* Verifies ZIP .bin voice archive loading and row-clamped style vector slicing */
    [Fact]
    public void KokoroVoiceLoader_LoadArchive_ReadsBinZipEntriesAndClampsStyleRows()
    {
        string archivePath = Path.Combine(_tempDir, "voices-v1.0.bin");
        float[] matrix = new float[KokoroVoiceLoader.EmbeddingDim * 3];
        matrix[0] = 10f;
        matrix[KokoroVoiceLoader.EmbeddingDim] = 20f;
        matrix[KokoroVoiceLoader.EmbeddingDim * 2] = 30f;

        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("af_heart.npy");
            using var s = entry.Open();
            byte[] npy = BuildNpyBytes(major: 1, matrix);
            s.Write(npy);
        }

        Dictionary<string, float[]> loaded = KokoroVoiceLoader.LoadArchive(archivePath);
        Assert.True(loaded.ContainsKey("af_heart"));
        Assert.Equal(10f, KokoroVoiceLoader.GetStyleVectorMemory(loaded, "af_heart", 1).Span[0]);
        Assert.Equal(20f, KokoroVoiceLoader.GetStyleVectorMemory(loaded, "af_heart", 2).Span[0]);
        Assert.Equal(30f, KokoroVoiceLoader.GetStyleVectorMemory(loaded, "af_heart", 999).Span[0]);
    }

    /* Verifies unknown voice lookups safely return a zero-filled 256-float vector */
    [Fact]
    public void KokoroVoiceLoader_GetStyleVectorMemory_ReturnsZeroEmbeddingForUnknownVoice()
    {
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        ReadOnlyMemory<float> vec = KokoroVoiceLoader.GetStyleVectorMemory(voices, "missing", 5);
        Assert.Equal(KokoroVoiceLoader.EmbeddingDim, vec.Length);
        Assert.All(vec.ToArray(), v => Assert.Equal(0f, v));
    }

    /* Builds a valid NumPy v1 or v2 .npy buffer containing the provided little-endian float32 values */
    private static byte[] BuildNpyBytes(byte major, float[] values)
    {
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"{{'descr': '<f4', 'fortran_order': False, 'shape': ({values.Length},), }}");
        int prefixLen = major == 1 ? 10 : 12;
        byte[] result = new byte[prefixLen + header.Length + values.Length * sizeof(float)];
        result[0] = 0x93;
        result[1] = (byte)'N';
        result[2] = (byte)'U';
        result[3] = (byte)'M';
        result[4] = (byte)'P';
        result[5] = (byte)'Y';
        result[6] = major;
        result[7] = 0;

        if (major == 1)
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8, 2), (ushort)header.Length);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8, 4), (uint)header.Length);

        header.CopyTo(result, prefixLen);
        Span<byte> payload = result.AsSpan(prefixLen + header.Length);
        for (int i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(payload.Slice(i * sizeof(float), sizeof(float)), values[i]);

        return result;
    }
}
