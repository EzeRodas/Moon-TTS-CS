using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MoonTTS.Engine.Protocol;
using MoonTTS.Engine.Sano;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - SanoEngineTests (Class)
            - _tempDir
            - SanoEngineTests()
            - Dispose()
            - SanoMetaHeaderParser_ValidHeader_ParsesAllMacroConstants()
            - SanoMetaHeaderParser_MissingFrontBytes_ThrowsInvalidDataException()
            - SanoJsonContext_DeserializesStringAndObjectFrontends()
            - SanoVoices_StudioCoreSpecs_AreUniqueWithValidBcp47Tags()
            - SanoVoices_BuildCatalog_SupportsFlatAndNestedLayouts()
            - SanoVoices_ResolveVoice_MatchesByIdPrefixNameAndFallsBack()
            - SanoPhonemizer_ApplyMisakiE2m_NormalizesEnglishDiphthongsAndMarkers()
            - SanoPhonemizer_MapHeartNanoTokens_FramesBosEosAndRespectsMaxTokens()
            - SanoPhonemizer_MapPiperPhonemesToIds_NormalizesNfdAndMergesVowelClusters()
            - SanoNanoDsp_RfftAndIrfft_RoundTripsSignalAccurately()
            - SanoNanoDsp_SplitMix64_ProducesDeterministicExpectedHash()
            - SanoNanoDsp_ParseNpz_ReadsFloat16Float32Int64AndBoolMembers()
            - SanoWorker_ComputeLengthScale_ClampsSpeedAndHandlesInvalidInputs(float speed, float expected)
            - SanoWorker_FadeInAndFadeOut_SmoothBoundariesWithoutAlteringCenter()
            - SanoEngineManifest_HasCommitPinnedUrlsAndValidSha256Checksums()
            - TouchVoiceFiles(string prefix, bool flat, bool includePiper) : void
            - BuildNpy(string descr, int[] shape, byte[] payload) : byte[]
            - FindRepositoryRoot() : string
*/

/* Unit tests for sanoTTS configuration parsing, voice catalog, phonemizer rules, DSP primitives, and manifest integrity */
public sealed class SanoEngineTests : IDisposable
{
    private readonly string _tempDir;

    /* Creates an isolated temporary directory for voice catalog tests */
    public SanoEngineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"moontts-sano-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    /* Cleans up the temporary directory after each test */
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    /* Verifies SanoMetaHeaderParser extracts C #define integer macros accurately */
    [Fact]
    public void SanoMetaHeaderParser_ValidHeader_ParsesAllMacroConstants()
    {
        // Arrange
        const string header = """
            /* generated header */
            #pragma once
            #define NANO_VOCAB 62
            #define NANO_FRONT_BYTES 75504
            #define NANO_LOCAL_FEATURES 1
            #define NEGATIVE_TEST -5
            """;

        // Act
        Dictionary<string, int> parsed = SanoMetaHeaderParser.Parse(header);

        // Assert
        Assert.Equal(62, parsed["NANO_VOCAB"]);
        Assert.Equal(75504, parsed["NANO_FRONT_BYTES"]);
        Assert.Equal(1, parsed["NANO_LOCAL_FEATURES"]);
        Assert.Equal(-5, parsed["NEGATIVE_TEST"]);
    }

    /* Verifies SanoMetaHeaderParser rejects headers lacking NANO_FRONT_BYTES */
    [Fact]
    public void SanoMetaHeaderParser_MissingFrontBytes_ThrowsInvalidDataException()
    {
        // Arrange
        const string invalidHeader = "#define NANO_VOCAB 62\n";

        // Act & Assert
        Assert.Throws<InvalidDataException>(() => SanoMetaHeaderParser.Parse(invalidHeader));
    }

    /* Verifies AOT deserialization handles both string (heart-nano) and object (Clean Studio Nano) frontends */
    [Fact]
    public void SanoJsonContext_DeserializesStringAndObjectFrontends()
    {
        // Arrange
        const string heartMetaJson = """
            {
              "key": "heart-nano",
              "runtime": "snt_nano",
              "sample_rate": 24000,
              "vocab_size": 62,
              "local_features": true,
              "frontend": "misaki-normalized espeak-ng IPA"
            }
            """;
        const string piperMetaJson = """
            {
              "key": "es-nano",
              "runtime": "snt_nano",
              "sample_rate": 24000,
              "vocab_size": 166,
              "local_features": true,
              "frontend": {
                "type": "piper-espeak",
                "phoneme_config": "piper-phoneme-config.json",
                "espeak_voice": "es"
              }
            }
            """;

        // Act
        SanoVoiceMeta? heartMeta = JsonSerializer.Deserialize(heartMetaJson, SanoJsonContext.Default.SanoVoiceMeta);
        SanoVoiceMeta? piperMeta = JsonSerializer.Deserialize(piperMetaJson, SanoJsonContext.Default.SanoVoiceMeta);

        // Assert
        Assert.NotNull(heartMeta);
        Assert.Equal("heart-nano", heartMeta.Key);
        Assert.False(heartMeta.IsPiperEspeakFrontend());
        Assert.Equal(string.Empty, heartMeta.GetEspeakVoiceFallback());

        Assert.NotNull(piperMeta);
        Assert.Equal("es-nano", piperMeta.Key);
        Assert.True(piperMeta.IsPiperEspeakFrontend());
        Assert.Equal("es", piperMeta.GetEspeakVoiceFallback());
    }

    /* Verifies StudioCoreSpecs contains 22 unique voices with non-blank display names and BCP-47 language tags */
    [Fact]
    public void SanoVoices_StudioCoreSpecs_AreUniqueWithValidBcp47Tags()
    {
        // Arrange
        IReadOnlyList<SanoVoiceSpec> specs = SanoVoices.StudioCoreSpecs;

        // Act
        int distinctIds = specs.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        int distinctPrefixes = specs.Select(s => s.PackagePrefix).Distinct(StringComparer.OrdinalIgnoreCase).Count();

        // Assert
        Assert.Equal(22, specs.Count);
        Assert.Equal(specs.Count, distinctIds);
        Assert.Equal(specs.Count, distinctPrefixes);
        Assert.All(specs, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.DisplayName));
            Assert.Matches("^[a-z]{2}-[A-Z]{2}$", s.LanguageTag);
            Assert.Equal(SanoFrontendKind.PiperEspeak, s.FrontendKind);
        });
    }

    /* Verifies BuildCatalog discovers both flat-prefixed and nested voice folder layouts */
    [Fact]
    public void SanoVoices_BuildCatalog_SupportsFlatAndNestedLayouts()
    {
        // Arrange
        TouchVoiceFiles("heartnano-f16", flat: true, includePiper: false);
        TouchVoiceFiles("es-davefx-nano", flat: false, includePiper: true);

        // Act
        List<SanoVoiceSpec> heartCatalog = SanoVoices.BuildCatalog(SanoVoices.HeartNanoModelId, _tempDir);
        List<SanoVoiceSpec> studioCatalog = SanoVoices.BuildCatalog(SanoVoices.StudioCoreModelId, _tempDir);

        // Assert
        Assert.Single(heartCatalog);
        Assert.Equal("heart-nano", heartCatalog[0].Id);
        Assert.Single(studioCatalog);
        Assert.Equal("es_davefx", studioCatalog[0].Id);
    }

    /* Verifies ResolveVoice matches exact ID, package prefix, display name, and falls back to catalog[0] */
    [Fact]
    public void SanoVoices_ResolveVoice_MatchesByIdPrefixNameAndFallsBack()
    {
        // Arrange
        IReadOnlyList<SanoVoiceSpec> catalog = SanoVoices.StudioCoreSpecs;

        // Act & Assert
        Assert.Equal("es_davefx", SanoVoices.ResolveVoice(catalog, "ES_DAVEFX")?.Id);
        Assert.Equal("fr_siwis", SanoVoices.ResolveVoice(catalog, "fr-siwis-nano")?.Id);
        Assert.Equal("de_thorsten", SanoVoices.ResolveVoice(catalog, "Thorsten (German)")?.Id);
        Assert.Equal(catalog[0].Id, SanoVoices.ResolveVoice(catalog, "unknown_voice")?.Id);
        Assert.Equal(catalog[0].Id, SanoVoices.ResolveVoice(catalog, null)?.Id);
        Assert.Null(SanoVoices.ResolveVoice([], "en_amy"));
    }

    /* Verifies Misaki E2M English normalization matches upstream nano_frontend.py rules */
    [Fact]
    public void SanoPhonemizer_ApplyMisakiE2m_NormalizesEnglishDiphthongsAndMarkers()
    {
        // Arrange
        const string rawIpa = "(en)həlo͡ʊ t͡ʃa͡ɪld ɾe͡ɪn bʌʔn̩";

        // Act
        string normalized = SanoPhonemizer.ApplyMisakiE2m(rawIpa);

        // Assert
        Assert.Equal("həlO ʧIld TAn bʌtn", normalized);
    }

    /* Verifies Heart Nano token mapping wraps BOS/EOS, drops unknown chars, and obeys maxTokens */
    [Fact]
    public void SanoPhonemizer_MapHeartNanoTokens_FramesBosEosAndRespectsMaxTokens()
    {
        // Arrange
        const string phonemes = "həlO★!";

        // Act
        int[] full = SanoPhonemizer.MapHeartNanoTokens(phonemes, maxTokens: 32);
        int[] truncated = SanoPhonemizer.MapHeartNanoTokens(phonemes, maxTokens: 5);

        // Assert
        Assert.Equal([1, 22, 42, 26, 15, 4, 2], full);
        Assert.Equal([1, 22, 42, 26, 2], truncated);
    }

    /* Verifies Piper NFD mapping strips language flags, skips pad tokens, and merges longest vowel clusters first */
    [Fact]
    public void SanoPhonemizer_MapPiperPhonemesToIds_NormalizesNfdAndMergesVowelClusters()
    {
        // Arrange
        var config = new SanoPiperPhonemeConfig
        {
            PhonemeIdMap = new Dictionary<string, int[]>(StringComparer.Ordinal)
            {
                ["_"] = [0],
                ["^"] = [1],
                ["$"] = [2],
                ["a"] = [14],
                ["ɪ"] = [59],
                ["aɪ"] = [120],
                ["t"] = [32]
            },
            VowelClusters = [["a", "ɪ"]]
        };

        // Act
        int[] ids = SanoPhonemizer.MapPiperPhonemesToIds("(en)taɪ", config, maxTokens: 32);

        // Assert
        Assert.Equal([1, 32, 120, 2], ids);
    }

    /* Verifies Rfft followed by IrfftInto reconstructs a test waveform to machine precision */
    [Fact]
    public void SanoNanoDsp_RfftAndIrfft_RoundTripsSignalAccurately()
    {
        // Arrange
        const int n = 1024;
        var signal = new double[n];
        for (int i = 0; i < n; i++)
            signal[i] = 0.6 * Math.Sin(2.0 * Math.PI * 7 * i / n) + 0.3 * Math.Cos(2.0 * Math.PI * 31 * i / n);

        // Act
        (double[] re, double[] im) = SanoNanoDsp.Rfft(n, signal, 0);
        var reconstructed = new double[n];
        SanoNanoDsp.IrfftInto(n, re, im, 0, reconstructed, 0);

        // Assert
        double maxErr = 0.0;
        for (int i = 0; i < n; i++)
            maxErr = Math.Max(maxErr, Math.Abs(signal[i] - reconstructed[i]));
        Assert.True(maxErr < 1e-12, $"Expected FFT round-trip error < 1e-12, got {maxErr}");
    }

    /* Verifies SplitMix64 matches the canonical 64-bit SplitMix64 test vector */
    [Fact]
    public void SanoNanoDsp_SplitMix64_ProducesDeterministicExpectedHash()
    {
        // Arrange & Act
        ulong h0 = SanoNanoDsp.SplitMix64(0UL);
        ulong h1 = SanoNanoDsp.SplitMix64(1UL);

        // Assert
        Assert.Equal(0xE220A8397B1DCDAFUL, h0);
        Assert.Equal(0x910A2DEC89025CC1UL, h1);
    }

    /* Verifies ParseNpz parses float16, float32, int64, and bool .npy entries from a compressed archive */
    [Fact]
    public void SanoNanoDsp_ParseNpz_ReadsFloat16Float32Int64AndBoolMembers()
    {
        // Arrange
        byte[] f16Payload = new byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(f16Payload.AsSpan(0, 2), BitConverter.HalfToUInt16Bits((Half)1.5f));
        BinaryPrimitives.WriteUInt16LittleEndian(f16Payload.AsSpan(2, 2), BitConverter.HalfToUInt16Bits((Half)(-2.25f)));

        byte[] f32Payload = new byte[4];
        BinaryPrimitives.WriteSingleLittleEndian(f32Payload, 3.5f);

        byte[] i64Payload = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(i64Payload.AsSpan(0, 8), 40);
        BinaryPrimitives.WriteInt64LittleEndian(i64Payload.AsSpan(8, 8), 24);

        byte[] boolPayload = [1];

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] data)
            {
                ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
                using Stream s = e.Open();
                s.Write(data);
            }

            Add("w16.npy", BuildNpy("<f2", [2], f16Payload));
            Add("w32.npy", BuildNpy("<f4", [1], f32Payload));
            Add("bands.npy", BuildNpy("<i8", [2], i64Payload));
            Add("minphase.npy", BuildNpy("|b1", [1], boolPayload));
        }

        // Act
        Dictionary<string, NpyArray> parsed = SanoNanoDsp.ParseNpz(ms.ToArray());

        // Assert
        Assert.Equal(4, parsed.Count);
        Assert.True(parsed["w16"].IsFloat);
        Assert.Equal(1.5, parsed["w16"].FloatData[0], 3);
        Assert.Equal(-2.25, parsed["w16"].FloatData[1], 3);
        Assert.Equal(3.5, parsed["w32"].FloatData[0], 5);
        Assert.Equal([40L, 24L], parsed["bands"].IntData);
        Assert.Equal([1L], parsed["minphase"].IntData);
    }

    /* Verifies speed clamping and invalid-value fallback in SanoWorker.ComputeLengthScale */
    [Theory]
    [InlineData(1.0f, 1.0f)]
    [InlineData(2.0f, 0.5f)]
    [InlineData(0.5f, 2.0f)]
    [InlineData(5.0f, 0.5f)]
    [InlineData(0.1f, 2.0f)]
    [InlineData(0.0f, 1.0f)]
    [InlineData(-1.0f, 1.0f)]
    [InlineData(float.NaN, 1.0f)]
    [InlineData(float.PositiveInfinity, 1.0f)]
    public void SanoWorker_ComputeLengthScale_ClampsSpeedAndHandlesInvalidInputs(float speed, float expected)
    {
        // Act
        float actual = SanoWorker.ComputeLengthScale(speed);

        // Assert
        Assert.Equal(expected, actual, 4);
    }

    /* Verifies streaming boundary fade-in and fade-out ramp edges to zero while preserving center samples */
    [Fact]
    public void SanoWorker_FadeInAndFadeOut_SmoothBoundariesWithoutAlteringCenter()
    {
        // Arrange
        var samples = new float[512];
        Array.Fill(samples, 1.0f);
        int fadeInRemaining = 72;

        // Act
        SanoWorker.ApplyFadeIn(samples, ref fadeInRemaining);
        SanoWorker.ApplyFadeOut(samples);

        // Assert
        Assert.Equal(0, fadeInRemaining);
        Assert.Equal(0.0f, samples[0]);
        Assert.Equal(1.0f, samples[256]);
        Assert.Equal(0.0f, samples[^1]);
    }

    /* Verifies Engines/Sano/engine.json is valid AOT JSON with commit-pinned URLs and 64-hex SHA-256 checksums */
    [Fact]
    public void SanoEngineManifest_HasCommitPinnedUrlsAndValidSha256Checksums()
    {
        // Arrange
        string manifestPath = Path.Combine(FindRepositoryRoot(), "Engines", "Sano", "engine.json");
        Assert.True(File.Exists(manifestPath), $"Missing Sano manifest at '{manifestPath}'.");

        // Act
        string json = File.ReadAllText(manifestPath);
        EngineManifest? manifest = JsonSerializer.Deserialize(json, EngineProtocolJsonContext.Default.EngineManifest);

        // Assert
        Assert.NotNull(manifest);
        Assert.Equal("sano", manifest.Id);
        Assert.Equal("sano-worker", manifest.Executable);
        Assert.Equal(2, manifest.Models.Count);
        Assert.Contains(manifest.Models, m => m.Id == SanoVoices.HeartNanoModelId);
        Assert.Contains(manifest.Models, m => m.Id == SanoVoices.StudioCoreModelId);

        var sha256Regex = new Regex("^[0-9a-f]{64}$", RegexOptions.Compiled);
        foreach (EngineModelManifest model in manifest.Models)
        {
            Assert.NotEmpty(model.DownloadFiles);
            Assert.NotNull(model.FileChecksums);
            Assert.Equal(model.DownloadFiles.Count, model.FileChecksums.Count);

            foreach ((string file, string url) in model.DownloadFiles)
            {
                Assert.DoesNotContain("/resolve/main/", url, StringComparison.OrdinalIgnoreCase);
                Assert.Matches(@"/resolve/[0-9a-f]{40}/", url);
                Assert.True(model.FileChecksums.TryGetValue(file, out string? sha), $"Missing SHA-256 for '{file}'.");
                Assert.Matches(sha256Regex, sha);
            }
        }
    }

    /* Creates placeholder files for one voice package in either flat or nested directory layout */
    private void TouchVoiceFiles(string prefix, bool flat, bool includePiper)
    {
        string[] files = includePiper
            ? ["meta.json", "nano_q8_meta.h", "front_q8.bin", "dsp_decoder.npz", "piper-phoneme-config.json"]
            : ["meta.json", "nano_q8_meta.h", "front_q8.bin", "dsp_decoder.npz"];

        foreach (string fn in files)
        {
            string fullPath = flat
                ? Path.Combine(_tempDir, $"{prefix}__{fn}")
                : Path.Combine(_tempDir, prefix, fn);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllBytes(fullPath, [0]);
        }
    }

    /* Builds a valid NumPy v1.0 .npy byte buffer for unit tests */
    private static byte[] BuildNpy(string descr, int[] shape, byte[] payload)
    {
        string shapeStr = shape.Length == 1 ? $"{shape[0]}," : string.Join(", ", shape);
        string headerBody = $"{{'descr': '{descr}', 'fortran_order': False, 'shape': ({shapeStr}), }}";
        int unpaddedLen = 10 + headerBody.Length + 1;
        int pad = (16 - (unpaddedLen % 16)) % 16;
        string header = headerBody + new string(' ', pad) + "\n";

        var result = new byte[10 + header.Length + payload.Length];
        result[0] = 0x93;
        Encoding.ASCII.GetBytes("NUMPY").CopyTo(result, 1);
        result[6] = 1;
        result[7] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(8, 2), (ushort)header.Length);
        Encoding.Latin1.GetBytes(header).CopyTo(result, 10);
        payload.CopyTo(result, 10 + header.Length);
        return result;
    }

    /* Walks up from the test assembly directory to locate the Moon-TTS-CS repository root */
    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MoonTTS.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate MoonTTS.slnx repository root.");
    }
}
