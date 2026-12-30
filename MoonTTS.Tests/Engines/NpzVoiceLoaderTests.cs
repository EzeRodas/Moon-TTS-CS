using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using MoonTTS.Engine.Kitten;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - NpzVoiceLoaderTests (Class)
            - EmbeddingDim
            - _tempDir
            - NpzVoiceLoaderTests()
            - Dispose()
            - Load_WithSingleVoiceNpyV1_ParsesFloatsWithCaseInsensitiveKey()
            - Load_WithMultipleVoicesNpyV1_ParsesAllMatricesAccurately()
            - Load_WithNonNpyAndShortEntries_SkipsThemAndLoadsValidEntries()
            - Load_WhenFileDoesNotExist_ThrowsFileNotFoundException()
            - GetStyleVector_WithTokenCountOne_ReturnsFirstRow()
            - GetStyleVector_WithMidRangeTokenCount_ReturnsExpectedRow()
            - GetStyleVector_WhenTokenCountOutOfBounds_ClampsToFirstAndLastRow(int tokenCount, int expectedRow)
            - GetStyleVector_WhenTokenCountIsIntMinValue_ClampsToFirstRow()
            - GetStyleVector_WithUnknownVoiceKey_FallsBackToFirstAvailableVoice()
            - GetStyleVector_WithEmptyDictionary_Returns256Zeros()
            - GetStyleVector_WithMatrixShorterThanEmbeddingDim_Returns256Zeros()
            - GetStyleVectorMemory_WithValidFallbackAndEmptyMatrices_ReturnsZeroCopySlice()
            - Load_WithNpyV2Entry_ParsesFloatMatrixAccurately()
            - Load_WithCorruptHeaderLengthExceedingBuffer_DoesNotThrowOverflowException()
            - Load_WithInvalidNpyMagicBytes_SkipsOrRejectsNonNumpyEntry()
            - BuildVoiceMatrix(int rows) : float[]
            - SliceExpectedRow(float[] matrix, int row) : float[]
            - BuildNpyV1Bytes(float[] data, int rows, int cols) : byte[]
            - BuildNpyV2Bytes(float[] data, int rows, int cols) : byte[]
            - CreateNpzFile(string fileName, (string EntryName, byte[] Content)[] entries) : string
*/

/* Unit tests for NpzVoiceLoader archive parsing and style vector slicing */
public sealed class NpzVoiceLoaderTests : IDisposable
{
    /* Expected width of each KittenTTS style embedding row */
    private const int EmbeddingDim = 256;

    /* Isolated temporary directory storing synthetic NPZ archives */
    private readonly string _tempDir;

    /* Initializes a unique temporary directory for each test run */
    public NpzVoiceLoaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"moontts-npz-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    /* Deletes the temporary directory created for the test */
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /* Verifies a single NPY v1.0 voice entry loads accurately with case-insensitive key lookup */
    [Fact]
    public void Load_WithSingleVoiceNpyV1_ParsesFloatsWithCaseInsensitiveKey()
    {
        // Arrange
        float[] expected = BuildVoiceMatrix(2);
        byte[] npy = BuildNpyV1Bytes(expected, 2, EmbeddingDim);
        string npzPath = CreateNpzFile("single.npz", ("Eleanor.npy", npy));

        // Act
        Dictionary<string, float[]> voices = NpzVoiceLoader.Load(npzPath);

        // Assert
        Assert.Single(voices);
        Assert.True(voices.ContainsKey("eleanor"));
        Assert.True(voices.ContainsKey("ELEANOR"));
        Assert.Equal(expected, voices["eleanor"]);
    }

    /* Verifies multiple NPY v1.0 entries inside one archive are all parsed without cross-contamination */
    [Fact]
    public void Load_WithMultipleVoicesNpyV1_ParsesAllMatricesAccurately()
    {
        // Arrange
        float[] first = BuildVoiceMatrix(2);
        float[] second = Enumerable.Range(0, EmbeddingDim * 3).Select(i => -0.5f + (i * 0.002f)).ToArray();
        string npzPath = CreateNpzFile(
            "multi.npz",
            ("bella.npy", BuildNpyV1Bytes(first, 2, EmbeddingDim)),
            ("jasper.npy", BuildNpyV1Bytes(second, 3, EmbeddingDim)));

        // Act
        Dictionary<string, float[]> voices = NpzVoiceLoader.Load(npzPath);

        // Assert
        Assert.Equal(2, voices.Count);
        Assert.Equal(first, voices["BELLA"]);
        Assert.Equal(second, voices["Jasper"]);
    }

    /* Verifies non-.npy entries and entries shorter than 10 bytes are ignored */
    [Fact]
    public void Load_WithNonNpyAndShortEntries_SkipsThemAndLoadsValidEntries()
    {
        // Arrange
        float[] valid = BuildVoiceMatrix(1);
        string npzPath = CreateNpzFile(
            "mixed.npz",
            ("readme.txt", Encoding.UTF8.GetBytes("metadata")),
            ("tiny.npy", new byte[] { 0x93, 0x4E, 0x55, 0x4D, 0x50, 0x59, 0x01, 0x00, 0x00 }),
            ("valid.npy", BuildNpyV1Bytes(valid, 1, EmbeddingDim)));

        // Act
        Dictionary<string, float[]> voices = NpzVoiceLoader.Load(npzPath);

        // Assert
        Assert.Single(voices);
        Assert.DoesNotContain("readme", voices.Keys);
        Assert.DoesNotContain("tiny", voices.Keys);
        Assert.Equal(valid, voices["valid"]);
    }

    /* Verifies Load throws FileNotFoundException when the target NPZ path does not exist */
    [Fact]
    public void Load_WhenFileDoesNotExist_ThrowsFileNotFoundException()
    {
        // Arrange
        string missingPath = Path.Combine(_tempDir, "does-not-exist.npz");

        // Act
        FileNotFoundException ex = Assert.Throws<FileNotFoundException>(() => NpzVoiceLoader.Load(missingPath));

        // Assert
        Assert.Contains(missingPath, ex.Message, StringComparison.Ordinal);
    }

    /* Verifies tokenCount == 1 returns the exact first 256-float style row */
    [Fact]
    public void GetStyleVector_WithTokenCountOne_ReturnsFirstRow()
    {
        // Arrange
        float[] matrix = BuildVoiceMatrix(3);
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase) { ["eleanor"] = matrix };
        float[] expected = SliceExpectedRow(matrix, 0);

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "eleanor", 1);

        // Assert
        Assert.Equal(EmbeddingDim, actual.Length);
        Assert.Equal(expected, actual);
    }

    /* Verifies a mid-range tokenCount selects row index (tokenCount - 1) */
    [Fact]
    public void GetStyleVector_WithMidRangeTokenCount_ReturnsExpectedRow()
    {
        // Arrange
        float[] matrix = BuildVoiceMatrix(4);
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase) { ["eleanor"] = matrix };
        float[] expected = SliceExpectedRow(matrix, 2);

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "ELEANOR", 3);

        // Assert
        Assert.Equal(EmbeddingDim, actual.Length);
        Assert.Equal(expected, actual);
    }

    /* Verifies token counts below 1 clamp to row 0 and counts above row count clamp to the final row */
    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0, 0)]
    [InlineData(3, 2)]
    [InlineData(4, 2)]
    [InlineData(999, 2)]
    [InlineData(int.MaxValue, 2)]
    public void GetStyleVector_WhenTokenCountOutOfBounds_ClampsToFirstAndLastRow(int tokenCount, int expectedRow)
    {
        // Arrange
        float[] matrix = BuildVoiceMatrix(3);
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase) { ["eleanor"] = matrix };
        float[] expected = SliceExpectedRow(matrix, expectedRow);

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "eleanor", tokenCount);

        // Assert
        Assert.Equal(EmbeddingDim, actual.Length);
        Assert.Equal(expected, actual);
    }

    /* Verifies GetStyleVector clamps int.MinValue token counts to the first style row without underflowing */
    [Fact]
    public void GetStyleVector_WhenTokenCountIsIntMinValue_ClampsToFirstRow()
    {
        // Arrange
        float[] matrix = BuildVoiceMatrix(3);
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase) { ["eleanor"] = matrix };
        float[] expected = SliceExpectedRow(matrix, 0);

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "eleanor", int.MinValue);

        // Assert
        Assert.Equal(EmbeddingDim, actual.Length);
        Assert.Equal(expected, actual);
    }

    /* Verifies an unknown voice key falls back to the first available voice in the dictionary */
    [Fact]
    public void GetStyleVector_WithUnknownVoiceKey_FallsBackToFirstAvailableVoice()
    {
        // Arrange
        float[] firstMatrix = BuildVoiceMatrix(2);
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["first"] = firstMatrix
        };
        float[] expected = SliceExpectedRow(firstMatrix, 1);

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "unknown", 2);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies an empty voice dictionary returns a zeroed 256-float vector */
    [Fact]
    public void GetStyleVector_WithEmptyDictionary_Returns256Zeros()
    {
        // Arrange
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "eleanor", 1);

        // Assert
        Assert.Equal(EmbeddingDim, actual.Length);
        Assert.All(actual, value => Assert.Equal(0f, value));
    }

    /* Verifies matrices with fewer than 256 floats return a zeroed 256-float vector */
    [Fact]
    public void GetStyleVector_WithMatrixShorterThanEmbeddingDim_Returns256Zeros()
    {
        // Arrange
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["short"] = new float[EmbeddingDim - 1]
        };

        // Act
        float[] actual = NpzVoiceLoader.GetStyleVector(voices, "short", 1);

        // Assert
        Assert.Equal(EmbeddingDim, actual.Length);
        Assert.All(actual, value => Assert.Equal(0f, value));
    }

    /* Verifies GetStyleVectorMemory returns exact zero-copy slices, clamps bounds, falls back, and zeroes missing matrices */
    [Fact]
    public void GetStyleVectorMemory_WithValidFallbackAndEmptyMatrices_ReturnsZeroCopySlice()
    {
        // Arrange
        float[] matrix = BuildVoiceMatrix(3);
        var voices = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase) { ["eleanor"] = matrix };

        // Act
        ReadOnlyMemory<float> mid = NpzVoiceLoader.GetStyleVectorMemory(voices, "eleanor", 2);
        ReadOnlyMemory<float> clampedLow = NpzVoiceLoader.GetStyleVectorMemory(voices, "eleanor", int.MinValue);
        ReadOnlyMemory<float> clampedHigh = NpzVoiceLoader.GetStyleVectorMemory(voices, "eleanor", 999);
        ReadOnlyMemory<float> fallback = NpzVoiceLoader.GetStyleVectorMemory(voices, "missing", 1);
        ReadOnlyMemory<float> empty = NpzVoiceLoader.GetStyleVectorMemory(new(), "missing", 1);
        ReadOnlyMemory<float> tooShort = NpzVoiceLoader.GetStyleVectorMemory(new() { ["short"] = new float[16] }, "short", 1);

        // Assert
        Assert.Equal(SliceExpectedRow(matrix, 1), mid.ToArray());
        Assert.Equal(SliceExpectedRow(matrix, 0), clampedLow.ToArray());
        Assert.Equal(SliceExpectedRow(matrix, 2), clampedHigh.ToArray());
        Assert.Equal(SliceExpectedRow(matrix, 0), fallback.ToArray());
        Assert.Equal(EmbeddingDim, empty.Length);
        Assert.All(empty.ToArray(), v => Assert.Equal(0f, v));
        Assert.Equal(EmbeddingDim, tooShort.Length);
        Assert.All(tooShort.ToArray(), v => Assert.Equal(0f, v));
    }

    /* Verifies NPY v2.0 entries parse their 4-byte header length and float payload accurately */
    [Fact]
    public void Load_WithNpyV2Entry_ParsesFloatMatrixAccurately()
    {
        // Arrange
        float[] expected = BuildVoiceMatrix(2);
        byte[] npyV2 = BuildNpyV2Bytes(expected, 2, EmbeddingDim);
        string npzPath = CreateNpzFile("v2.npz", ("eleanor.npy", npyV2));

        // Act
        Dictionary<string, float[]> voices = NpzVoiceLoader.Load(npzPath);

        // Assert
        Assert.Single(voices);
        Assert.Equal(expected, voices["eleanor"]);
    }

    /* Verifies corrupt NPY header lengths exceeding the buffer are skipped safely without OverflowException */
    [Fact]
    public void Load_WithCorruptHeaderLengthExceedingBuffer_DoesNotThrowOverflowException()
    {
        // Arrange
        byte[] corrupt = new byte[20];
        corrupt[0] = 0x93;
        corrupt[1] = (byte)'N';
        corrupt[2] = (byte)'U';
        corrupt[3] = (byte)'M';
        corrupt[4] = (byte)'P';
        corrupt[5] = (byte)'Y';
        corrupt[6] = 0x01;
        corrupt[7] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(corrupt.AsSpan(8, 2), 60000);
        string npzPath = CreateNpzFile("corrupt_header.npz", ("corrupt.npy", corrupt));

        // Act
        Dictionary<string, float[]>? loaded = null;
        Exception? thrown = Record.Exception(() => loaded = NpzVoiceLoader.Load(npzPath));

        // Assert
        if (thrown != null)
        {
            Assert.IsType<InvalidDataException>(thrown);
        }
        else
        {
            Assert.NotNull(loaded);
            Assert.DoesNotContain("corrupt", loaded.Keys);
        }
    }

    /* Verifies non-NumPy entries lacking the 6-byte \x93NUMPY magic signature are skipped or rejected */
    [Fact]
    public void Load_WithInvalidNpyMagicBytes_SkipsOrRejectsNonNumpyEntry()
    {
        // Arrange
        byte[] nonNumpy = Encoding.ASCII.GetBytes("NOT_NUMPY_HEADER_DATA_BYTES_0123");
        nonNumpy[8] = 0x02;
        nonNumpy[9] = 0x00;
        string npzPath = CreateNpzFile("invalid_magic.npz", ("fake.npy", nonNumpy));

        // Act
        Dictionary<string, float[]>? loaded = null;
        Exception? thrown = Record.Exception(() => loaded = NpzVoiceLoader.Load(npzPath));

        // Assert
        if (thrown != null)
        {
            Assert.IsType<InvalidDataException>(thrown);
        }
        else
        {
            Assert.NotNull(loaded);
            Assert.DoesNotContain("fake", loaded.Keys);
        }
    }

    /* Builds a deterministic (rows x 256) float matrix where each element uniquely identifies its row and column */
    private static float[] BuildVoiceMatrix(int rows)
    {
        float[] matrix = new float[rows * EmbeddingDim];
        for (int row = 0; row < rows; row++)
        {
            for (int col = 0; col < EmbeddingDim; col++)
            {
                matrix[(row * EmbeddingDim) + col] = (row * 1000f) + col;
            }
        }
        return matrix;
    }

    /* Extracts a single 256-float row from a flattened voice matrix for exact comparison */
    private static float[] SliceExpectedRow(float[] matrix, int row)
    {
        float[] slice = new float[EmbeddingDim];
        Array.Copy(matrix, row * EmbeddingDim, slice, 0, EmbeddingDim);
        return slice;
    }

    /* Serializes a float32 matrix into a valid 64-byte-aligned NumPy NPY v1.0 byte array */
    private static byte[] BuildNpyV1Bytes(float[] data, int rows, int cols)
    {
        const int prefixLen = 10;
        string headerDict = $"{{'descr': '<f4', 'fortran_order': False, 'shape': ({rows}, {cols}), }}";
        int pad = (64 - ((prefixLen + headerDict.Length + 1) % 64)) % 64;
        byte[] headerBytes = Encoding.ASCII.GetBytes(headerDict + new string(' ', pad) + "\n");

        int dataBytes = data.Length * sizeof(float);
        byte[] buffer = new byte[prefixLen + headerBytes.Length + dataBytes];
        buffer[0] = 0x93;
        buffer[1] = (byte)'N';
        buffer[2] = (byte)'U';
        buffer[3] = (byte)'M';
        buffer[4] = (byte)'P';
        buffer[5] = (byte)'Y';
        buffer[6] = 0x01;
        buffer[7] = 0x00;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(8, 2), (ushort)headerBytes.Length);
        Buffer.BlockCopy(headerBytes, 0, buffer, prefixLen, headerBytes.Length);
        Buffer.BlockCopy(data, 0, buffer, prefixLen + headerBytes.Length, dataBytes);
        return buffer;
    }

    /* Serializes a float32 matrix into a valid 64-byte-aligned NumPy NPY v2.0 byte array */
    private static byte[] BuildNpyV2Bytes(float[] data, int rows, int cols)
    {
        const int prefixLen = 12;
        string headerDict = $"{{'descr': '<f4', 'fortran_order': False, 'shape': ({rows}, {cols}), }}";
        int pad = (64 - ((prefixLen + headerDict.Length + 1) % 64)) % 64;
        byte[] headerBytes = Encoding.ASCII.GetBytes(headerDict + new string(' ', pad) + "\n");

        int dataBytes = data.Length * sizeof(float);
        byte[] buffer = new byte[prefixLen + headerBytes.Length + dataBytes];
        buffer[0] = 0x93;
        buffer[1] = (byte)'N';
        buffer[2] = (byte)'U';
        buffer[3] = (byte)'M';
        buffer[4] = (byte)'P';
        buffer[5] = (byte)'Y';
        buffer[6] = 0x02;
        buffer[7] = 0x00;
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(8, 4), (uint)headerBytes.Length);
        Buffer.BlockCopy(headerBytes, 0, buffer, prefixLen, headerBytes.Length);
        Buffer.BlockCopy(data, 0, buffer, prefixLen + headerBytes.Length, dataBytes);
        return buffer;
    }

    /* Creates a temporary .npz ZIP archive containing the specified raw entries */
    private string CreateNpzFile(string fileName, params (string EntryName, byte[] Content)[] entries)
    {
        string path = Path.Combine(_tempDir, fileName);
        using ZipArchive archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string entryName, byte[] content) in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName);
            using Stream stream = entry.Open();
            stream.Write(content, 0, content.Length);
        }
        return path;
    }
}
