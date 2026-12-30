using MoonTTS.Engine.Kokoro;
using MoonTTS.Engine.Protocol;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - KokoroVoicesTests (Class)
            - KokoroVoices_Ids_AreNonEmptyUniqueAndNonBlank()
            - KokoroVoices_Describe_MatchesIdsCountAndFormatsEveryVoice()
            - KokoroVoices_Describe_MapsAllLanguagePrefixesAndCapitalizesNames(string voiceId, string expectedLanguage, string expectedName)
            - KokoroVoices_ZhV11Model_ResolvesCuratedElevenVoicesWithReadableNames()
            - KokoroVoices_IsZhV11Model_AndGetIds_ReturnExpectedVoiceSet(string? modelId, bool expectedIsZh)
*/

/* Unit tests for KokoroVoices catalog metadata, language mapping, and model-scoped voice selection */
public sealed class KokoroVoicesTests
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

    /* Verifies Kokoro v1.1-zh exposes its 11 curated voices with readable names and expected language tags */
    [Fact]
    public void KokoroVoices_ZhV11Model_ResolvesCuratedElevenVoicesWithReadableNames()
    {
        // Arrange
        const string modelId = "kokoro-v1.1-zh-fp16";

        // Act
        List<VoiceEntry> entries = KokoroVoices.Describe(modelId);

        // Assert
        Assert.Equal(11, KokoroVoices.ZhV11Ids.Length);
        Assert.Equal(KokoroVoices.ZhV11Ids.Length, entries.Count);
        Assert.Equal(entries.Count, entries.Select(e => e.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(entries, entry =>
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Name));
            Assert.True(char.IsUpper(entry.Name![0]));
            Assert.Contains(entry.Language, new[] { "en-US", "en-GB", "zh" });
        });
        Assert.Equal("Maple", entries.Single(e => e.Id == "af_maple").Name);
        Assert.Equal("Female 001", entries.Single(e => e.Id == "zf_001").Name);
        Assert.Equal("Male 009", entries.Single(e => e.Id == "zm_009").Name);
    }

    /* Verifies IsZhV11Model and GetIds select v1.1-zh voices only for v1.1-zh model identifiers */
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("kokoro-v1.0", false)]
    [InlineData("kokoro-v1.0-fp16", false)]
    [InlineData("kokoro-v1.1-zh-fp16", true)]
    [InlineData("KOKORO-V1.1-ZH-FP16", true)]
    public void KokoroVoices_IsZhV11Model_AndGetIds_ReturnExpectedVoiceSet(string? modelId, bool expectedIsZh)
    {
        // Act
        bool isZh = KokoroVoices.IsZhV11Model(modelId);
        string[] ids = KokoroVoices.GetIds(modelId);

        // Assert
        Assert.Equal(expectedIsZh, isZh);
        Assert.Same(expectedIsZh ? KokoroVoices.ZhV11Ids : KokoroVoices.Ids, ids);
    }
}
