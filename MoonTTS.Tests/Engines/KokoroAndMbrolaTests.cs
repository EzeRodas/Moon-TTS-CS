using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using MoonTTS.Engine.Kokoro;
using MoonTTS.Engine.Mbrola;
using MoonTTS.Engine.Protocol;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - KokoroAndMbrolaTests (Class)
            - KokoroVoices_Ids_AreNonEmptyUniqueAndNonBlank()
            - KokoroVoices_Describe_MatchesIdsCountAndFormatsEveryVoice()
            - KokoroVoices_Describe_MapsAllLanguagePrefixesAndCapitalizesNames(string voiceId, string expectedLanguage, string expectedName)
            - MbrolaVoices_Describe_Returns49UniqueEntriesWithFormattedNamesAndBcp47Tags()
            - MbrolaVoices_Ids_MatchesCaseInsensitively()
            - ResamplePcm16Cubic_WithEmptyInput_ReturnsEmptyByteArray()
            - ResamplePcm16Cubic_Upsampling16000To22050_ReturnsExactOutputByteLength(int sampleCount)
            - ResamplePcm16Cubic_WithAllZeroSilence_RemainsAllZero()
            - ResamplePcm16Cubic_WithConstantDcSignal_PreservesConstantAmplitude()
            - ResamplePcm16Cubic_WithSharpMinToMaxStep_ClampsWithoutIntegerWraparound()
            - ResamplePcm16Cubic_Downsampling48000To22050_ReturnsExactShortenedOutputByteLength(int sampleCount)
            - ResamplePcm16Cubic_WithNonPositiveSampleRate_ReturnsEmptyWithoutDividingByZero(int sourceRate, int targetRate)
*/

/* Unit tests for KokoroVoices, MbrolaVoices, and MbrolaWorker cubic PCM16 resampling */
public sealed class KokoroAndMbrolaTests
{
    /* Verifies KokoroVoices.Ids contains non-blank, case-insensitively unique identifiers */
    [Fact]
    public void KokoroVoices_Ids_AreNonEmptyUniqueAndNonBlank()
    {
        // Arrange
        string[] ids = KokoroVoices.Ids;

        // Act
        int distinctCount = ids.Distinct(StringComparer.OrdinalIgnoreCase).Count();

        // Assert
        Assert.NotEmpty(ids);
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
        Assert.Equal(ids.Length, distinctCount);
    }

    /* Verifies KokoroVoices.Describe returns one fully populated VoiceEntry per id in KokoroVoices.Ids */
    [Fact]
    public void KokoroVoices_Describe_MatchesIdsCountAndFormatsEveryVoice()
    {
        // Arrange
        string[] expectedIds = KokoroVoices.Ids;

        // Act
        List<VoiceEntry> entries = KokoroVoices.Describe();

        // Assert
        Assert.Equal(expectedIds.Length, entries.Count);
        for (int i = 0; i < expectedIds.Length; i++)
        {
            Assert.Equal(expectedIds[i], entries[i].Id);
            Assert.NotNull(entries[i].Name);
            Assert.False(string.IsNullOrWhiteSpace(entries[i].Name));
            Assert.True(char.IsUpper(entries[i].Name![0]));
            Assert.False(string.IsNullOrWhiteSpace(entries[i].Language));
        }
    }

    /* Verifies KokoroVoices.Describe maps every supported language prefix and capitalizes voice names */
    [Theory]
    [InlineData("af_heart", "en-US", "Heart")]
    [InlineData("bf_alice", "en-GB", "Alice")]
    [InlineData("ef_dora", "es", "Dora")]
    [InlineData("ff_siwis", "fr", "Siwis")]
    [InlineData("hf_alpha", "hi", "Alpha")]
    [InlineData("if_sara", "it", "Sara")]
    [InlineData("jf_alpha", "ja", "Alpha")]
    [InlineData("pf_dora", "pt-BR", "Dora")]
    [InlineData("zf_xiaobei", "zh", "Xiaobei")]
    public void KokoroVoices_Describe_MapsAllLanguagePrefixesAndCapitalizesNames(
        string voiceId,
        string expectedLanguage,
        string expectedName)
    {
        // Arrange
        List<VoiceEntry> entries = KokoroVoices.Describe();

        // Act
        VoiceEntry? match = entries.SingleOrDefault(v => string.Equals(v.Id, voiceId, StringComparison.Ordinal));

        // Assert
        Assert.NotNull(match);
        Assert.Equal(expectedLanguage, match.Language);
        Assert.Equal(expectedName, match.Name);
    }

    /* Verifies MbrolaVoices.Describe returns 49 entries matching MbrolaVoices.Ids with "<NativeName> · <Gender>" names and BCP-47 tags */
    [Fact]
    public void MbrolaVoices_Describe_Returns49UniqueEntriesWithFormattedNamesAndBcp47Tags()
    {
        // Arrange
        HashSet<string> expectedIds = MbrolaVoices.Ids;

        // Act
        List<VoiceEntry> entries = MbrolaVoices.Describe();
        HashSet<string> describedIds = new(entries.Select(e => e.Id), StringComparer.OrdinalIgnoreCase);

        // Assert
        Assert.Equal(49, entries.Count);
        Assert.Equal(49, expectedIds.Count);
        Assert.Equal(entries.Count, describedIds.Count);
        Assert.True(describedIds.SetEquals(expectedIds));

        foreach (VoiceEntry entry in entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Id));
            Assert.NotNull(entry.Name);

            string[] nameParts = entry.Name.Split(" · ");
            Assert.Equal(2, nameParts.Length);
            Assert.False(string.IsNullOrWhiteSpace(nameParts[0]));
            Assert.True(nameParts[1] is "Male" or "Female", $"Unexpected gender label '{nameParts[1]}' for '{entry.Id}'.");

            Assert.NotNull(entry.Language);
            Assert.False(string.IsNullOrWhiteSpace(entry.Language));
            Assert.True(
                Regex.IsMatch(entry.Language, "^[a-z]{2}-[A-Z]{2}$"),
                $"Expected BCP-47 language-region tag for '{entry.Id}', got '{entry.Language}'.");
        }
    }

    /* Verifies MbrolaVoices.Ids performs case-insensitive lookups across known voice IDs */
    [Fact]
    public void MbrolaVoices_Ids_MatchesCaseInsensitively()
    {
        // Arrange
        const string uppercaseId = "MB-US1";
        const string mixedCaseId = "Mb-Br4";

        // Act
        bool containsUppercase = MbrolaVoices.Ids.Contains(uppercaseId);
        bool containsMixedCase = MbrolaVoices.Ids.Contains(mixedCaseId);

        // Assert
        Assert.True(containsUppercase);
        Assert.True(containsMixedCase);
    }

    /* Verifies ResamplePcm16Cubic returns an empty array for empty PCM16 input */
    [Fact]
    public void ResamplePcm16Cubic_WithEmptyInput_ReturnsEmptyByteArray()
    {
        // Arrange
        ReadOnlySpan<short> empty = ReadOnlySpan<short>.Empty;

        // Act
        byte[] result = MbrolaWorker.ResamplePcm16Cubic(empty, 16000, 22050);

        // Assert
        Assert.Empty(result);
    }

    /* Verifies upsampling from 16000 Hz to 22050 Hz produces the exact expected PCM16 byte count */
    [Theory]
    [InlineData(1)]
    [InlineData(160)]
    [InlineData(1600)]
    public void ResamplePcm16Cubic_Upsampling16000To22050_ReturnsExactOutputByteLength(int sampleCount)
    {
        // Arrange
        short[] input = new short[sampleCount];
        int expectedByteLength = (int)((long)input.Length * 22050 / 16000) * 2;

        // Act
        byte[] result = MbrolaWorker.ResamplePcm16Cubic(input, 16000, 22050);

        // Assert
        Assert.Equal(expectedByteLength, result.Length);
    }

    /* Verifies all-zero silence remains strictly zero after cubic resampling */
    [Fact]
    public void ResamplePcm16Cubic_WithAllZeroSilence_RemainsAllZero()
    {
        // Arrange
        short[] silence = new short[320];

        // Act
        byte[] resultBytes = MbrolaWorker.ResamplePcm16Cubic(silence, 16000, 22050);
        short[] resultSamples = MemoryMarshal.Cast<byte, short>(resultBytes).ToArray();

        // Assert
        Assert.NotEmpty(resultSamples);
        Assert.All(resultSamples, sample => Assert.Equal((short)0, sample));
    }

    /* Verifies a constant DC signal at 10000 preserves exact amplitude 10000 across every resampled output sample */
    [Fact]
    public void ResamplePcm16Cubic_WithConstantDcSignal_PreservesConstantAmplitude()
    {
        // Arrange
        short[] dcInput = Enumerable.Repeat((short)10000, 320).ToArray();

        // Act
        byte[] resultBytes = MbrolaWorker.ResamplePcm16Cubic(dcInput, 16000, 22050);
        short[] resultSamples = MemoryMarshal.Cast<byte, short>(resultBytes).ToArray();

        // Assert
        Assert.Equal((int)((long)dcInput.Length * 22050 / 16000), resultSamples.Length);
        Assert.All(resultSamples, sample => Assert.Equal((short)10000, sample));
    }

    /* Verifies Catmull-Rom overshoot/undershoot on a sharp MinValue-to-MaxValue step clamps cleanly without short wraparound */
    [Fact]
    public void ResamplePcm16Cubic_WithSharpMinToMaxStep_ClampsWithoutIntegerWraparound()
    {
        // Arrange
        const int halfLength = 16;
        short[] stepInput = new short[halfLength * 2];
        Array.Fill(stepInput, short.MinValue, 0, halfLength);
        Array.Fill(stepInput, short.MaxValue, halfLength, halfLength);

        const int sourceRate = 16000;
        const int targetRate = 22050;
        double step = (double)sourceRate / targetRate;

        // Act
        byte[] resultBytes = MbrolaWorker.ResamplePcm16Cubic(stepInput, sourceRate, targetRate);
        short[] resultSamples = MemoryMarshal.Cast<byte, short>(resultBytes).ToArray();

        // Assert
        Assert.NotEmpty(resultSamples);
        for (int i = 0; i < resultSamples.Length; i++)
        {
            double srcPos = i * step;
            if (srcPos <= halfLength - 1)
            {
                Assert.Equal(short.MinValue, resultSamples[i]);
            }
            else if (srcPos >= halfLength)
            {
                Assert.Equal(short.MaxValue, resultSamples[i]);
            }
        }
    }

    /* Verifies downsampling from 48000 Hz to 22050 Hz produces the exact shortened PCM16 byte count */
    [Theory]
    [InlineData(16)]
    [InlineData(480)]
    [InlineData(4800)]
    public void ResamplePcm16Cubic_Downsampling48000To22050_ReturnsExactShortenedOutputByteLength(int sampleCount)
    {
        // Arrange
        short[] input = new short[sampleCount];
        int expectedByteLength = (int)((long)input.Length * 22050 / 48000) * 2;

        // Act
        byte[] result = MbrolaWorker.ResamplePcm16Cubic(input, 48000, 22050);

        // Assert
        Assert.Equal(expectedByteLength, result.Length);
        Assert.True(result.Length < input.Length * sizeof(short));
    }

    /* Verifies non-positive source or target sample rates return an empty array without dividing by zero */
    [Theory]
    [InlineData(0, 22050)]
    [InlineData(16000, 0)]
    [InlineData(-16000, 22050)]
    [InlineData(16000, -22050)]
    [InlineData(-16000, -22050)]
    public void ResamplePcm16Cubic_WithNonPositiveSampleRate_ReturnsEmptyWithoutDividingByZero(
        int sourceRate,
        int targetRate)
    {
        // Arrange
        short[] input = [1000, -1000, 2000, -2000];

        // Act
        byte[] result = MbrolaWorker.ResamplePcm16Cubic(input, sourceRate, targetRate);

        // Assert
        Assert.Empty(result);
    }
}
