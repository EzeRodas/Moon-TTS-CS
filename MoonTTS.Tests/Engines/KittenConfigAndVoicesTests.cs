using System.Text.Json;
using MoonTTS.Engine.Kitten;
using MoonTTS.Engine.Protocol;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - KittenConfigAndVoicesTests (Class)
            - _tempDir
            - KittenConfigAndVoicesTests()
            - Dispose()
            - Deserialize_KittenRepoConfigAndVocab_ParsesAllPropertiesViaAotContext()
            - ResolveOnnxFile_WithWeightPresentInModelFiles_ReturnsMappedFile()
            - ResolveOnnxFile_WhenWeightMissingBlankOrMapNull_FallsBackToModelFile()
            - BuildCatalog_FiltersUnsupportedMissingEmptyAndBlankEntries_FormatsAndSortsCorrectly()
            - Describe_WithCatalogItems_MapsToProtocolVoiceEntries()
            - ResolveVoice_WithEmptyCatalog_ReturnsNull()
            - ResolveVoice_WithNullOrWhitespaceId_UsesDefaultLanguageOrFirstEntry(string? voiceId)
            - ResolveVoice_WithExactIdMatchCaseInsensitive_ReturnsMatchingItem()
            - ResolveVoice_WithUnambiguousShortKeyOrName_ReturnsMatchingItem(string query)
            - ResolveVoice_WithAmbiguousShortKey_DisambiguatesByDefaultLanguageOrFirstMatch()
            - ResolveVoice_WithUnknownKey_FallsBackToFirstCatalogItem()
            - Deserialize_KittenRepoConfig_PreservesCaseInsensitiveDictionaryLookups()
            - TouchFile(string fileName) : void
*/

/* Unit tests for KittenJsonContext, KittenLanguageEntry, and KittenVoices catalog and resolution logic */
public sealed class KittenConfigAndVoicesTests : IDisposable
{
    /* Isolated temporary directory mimicking a downloaded KittenTTS model folder */
    private readonly string _tempDir;

    /* Creates a unique temporary model directory for each test instance */
    public KittenConfigAndVoicesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"moontts-kitten-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    /* Removes the temporary model directory created for the test */
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /* Verifies AOT deserialization of KittenRepoConfig and vocab Dictionary<string, int> via KittenJsonContext */
    [Fact]
    public void Deserialize_KittenRepoConfigAndVocab_ParsesAllPropertiesViaAotContext()
    {
        // Arrange
        const string configJson = """
            {
              "sample_rate": 24000,
              "phonemizer": "v2",
              "default_weights": "int4",
              "default_language": "es",
              "languages": {
                "es": {
                  "model": "kitten-es",
                  "model_file": "es_int8.onnx",
                  "model_files": {
                    "int8": "es_int8.onnx",
                    "int4": "es_int4.onnx"
                  },
                  "voices": "voices_es.npz"
                }
              },
              "voices": {
                "es": [
                  { "key": "lucia", "name": "Lucia", "description": "Warm" }
                ]
              }
            }
            """;
        const string vocabJson = """{ "a": 1, "b": 2, ",": 3 }""";

        // Act
        KittenRepoConfig? config = JsonSerializer.Deserialize(configJson, KittenJsonContext.Default.KittenRepoConfig);
        Dictionary<string, int>? vocab = JsonSerializer.Deserialize(vocabJson, KittenJsonContext.Default.DictionaryStringInt32);

        // Assert
        Assert.NotNull(config);
        Assert.Equal(24000, config.SampleRate);
        Assert.Equal("v2", config.Phonemizer);
        Assert.Equal("int4", config.DefaultWeights);
        Assert.Equal("es", config.DefaultLanguage);
        Assert.True(config.Languages.ContainsKey("es"));
        Assert.Equal("kitten-es", config.Languages["es"].Model);
        Assert.Equal("es_int4.onnx", config.Languages["es"].ResolveOnnxFile("int4"));
        Assert.Equal("voices_es.npz", config.Languages["es"].Voices);
        Assert.Single(config.Voices["es"]);
        Assert.Equal("lucia", config.Voices["es"][0].Key);
        Assert.Equal("Lucia", config.Voices["es"][0].Name);
        Assert.Equal("Warm", config.Voices["es"][0].Description);

        Assert.NotNull(vocab);
        Assert.Equal(3, vocab.Count);
        Assert.Equal(1, vocab["a"]);
        Assert.Equal(2, vocab["b"]);
        Assert.Equal(3, vocab[","]);
    }

    /* Verifies ResolveOnnxFile returns the mapped filename when the requested weight exists in ModelFiles */
    [Fact]
    public void ResolveOnnxFile_WithWeightPresentInModelFiles_ReturnsMappedFile()
    {
        // Arrange
        var entry = new KittenLanguageEntry
        {
            ModelFile = "default.onnx",
            ModelFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["int8"] = "model_int8.onnx",
                ["int4"] = "model_int4.onnx"
            }
        };

        // Act
        string resolved = entry.ResolveOnnxFile("int4");

        // Assert
        Assert.Equal("model_int4.onnx", resolved);
    }

    /* Verifies ResolveOnnxFile falls back to ModelFile when the weight is missing, mapped to blank, or ModelFiles is null */
    [Fact]
    public void ResolveOnnxFile_WhenWeightMissingBlankOrMapNull_FallsBackToModelFile()
    {
        // Arrange
        var withMap = new KittenLanguageEntry
        {
            ModelFile = "fallback.onnx",
            ModelFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["blank"] = "   "
            }
        };
        var withoutMap = new KittenLanguageEntry
        {
            ModelFile = "fallback.onnx",
            ModelFiles = null
        };

        // Act
        string missingResult = withMap.ResolveOnnxFile("fp16");
        string blankResult = withMap.ResolveOnnxFile("blank");
        string nullMapResult = withoutMap.ResolveOnnxFile("int8");

        // Assert
        Assert.Equal("fallback.onnx", missingResult);
        Assert.Equal("fallback.onnx", blankResult);
        Assert.Equal("fallback.onnx", nullMapResult);
    }

    /* Verifies BuildCatalog filters invalid entries, formats DisplayName with/without description, and sorts English first then native name then voice name */
    [Fact]
    public void BuildCatalog_FiltersUnsupportedMissingEmptyAndBlankEntries_FormatsAndSortsCorrectly()
    {
        // Arrange
        const string prefix = "tiny_";
        TouchFile("en_int8.onnx");
        TouchFile($"{prefix}voices_en.npz");
        TouchFile("de_int8.onnx");
        TouchFile($"{prefix}voices_de.npz");
        TouchFile("es_int8.onnx");
        TouchFile($"{prefix}voices_es.npz");
        TouchFile("fr_int8.onnx");
        TouchFile($"{prefix}voices_fr.npz");
        TouchFile("zz_int8.onnx");
        TouchFile($"{prefix}voices_zz.npz");
        TouchFile("it_int8.onnx");
        TouchFile($"{prefix}voices_it.npz");
        TouchFile("pt_int8.onnx");

        var config = new KittenRepoConfig
        {
            Languages = new Dictionary<string, KittenLanguageEntry>(StringComparer.OrdinalIgnoreCase)
            {
                ["zz"] = new() { ModelFile = "zz_int8.onnx", Voices = "voices_zz.npz" },
                ["pt"] = new() { ModelFile = "pt_int8.onnx", Voices = "voices_pt.npz" },
                ["nl"] = new() { ModelFile = "nl_int8.onnx", Voices = "voices_nl.npz" },
                ["it"] = new() { ModelFile = "it_int8.onnx", Voices = "voices_it.npz" },
                ["fr"] = new() { ModelFile = "fr_int8.onnx", Voices = "voices_fr.npz" },
                ["es"] = new() { ModelFile = "es_int8.onnx", Voices = "voices_es.npz" },
                ["de"] = new() { ModelFile = "de_int8.onnx", Voices = "voices_de.npz" },
                ["en"] = new() { ModelFile = "en_int8.onnx", Voices = "voices_en.npz" }
            },
            Voices = new Dictionary<string, List<KittenVoiceDescriptor>>(StringComparer.OrdinalIgnoreCase)
            {
                ["zz"] = [new() { Key = "ghost", Name = "Ghost" }],
                ["pt"] = [new() { Key = "ana", Name = "Ana" }],
                ["nl"] = [new() { Key = "bram", Name = "Bram" }],
                ["it"] = [],
                ["fr"] = [new() { Key = "celine", Name = "Celine", Description = "Soft" }],
                ["es"] = [new() { Key = "mateo", Name = "Mateo", Description = "Deep" }],
                ["de"] = [new() { Key = "   ", Name = "BlankKey" }, new() { Key = "hans", Name = "Hans" }],
                ["en"] =
                [
                    new() { Key = "zara", Name = "Zara", Description = "Bright" },
                    new() { Key = "abel", Name = "  ", Description = "" }
                ]
            }
        };

        // Act
        List<KittenVoiceItem> catalog = KittenVoices.BuildCatalog(config, _tempDir, "int8", prefix);

        // Assert
        Assert.Equal(5, catalog.Count);
        Assert.Equal(
            new[] { "en:abel", "en:zara", "de:hans", "es:mateo", "fr:celine" },
            catalog.Select(v => v.Id).ToArray());

        Assert.Equal("abel", catalog[0].Name);
        Assert.Equal("English · abel", catalog[0].DisplayName);
        Assert.Equal("en-US", catalog[0].Bcp47);

        Assert.Equal("English · Zara (Bright)", catalog[1].DisplayName);
        Assert.Equal("Deutsch · Hans", catalog[2].DisplayName);
        Assert.Equal("de-DE", catalog[2].Bcp47);
        Assert.Equal("Español · Mateo (Deep)", catalog[3].DisplayName);
        Assert.Equal("es-ES", catalog[3].Bcp47);
        Assert.Equal("Français · Celine (Soft)", catalog[4].DisplayName);
        Assert.Equal("fr-FR", catalog[4].Bcp47);
    }

    /* Verifies Describe projects KittenVoiceItem records into protocol VoiceEntry DTOs */
    [Fact]
    public void Describe_WithCatalogItems_MapsToProtocolVoiceEntries()
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog =
        [
            new("en:eleanor", "en", "eleanor", "Eleanor", "English · Eleanor (Calm)", "en-US"),
            new("fr:celine", "fr", "celine", "Celine", "Français · Celine", "fr-FR")
        ];

        // Act
        List<VoiceEntry> entries = KittenVoices.Describe(catalog);

        // Assert
        Assert.Equal(2, entries.Count);
        Assert.Equal("en:eleanor", entries[0].Id);
        Assert.Equal("English · Eleanor (Calm)", entries[0].Name);
        Assert.Equal("en-US", entries[0].Language);
        Assert.Equal("fr:celine", entries[1].Id);
        Assert.Equal("Français · Celine", entries[1].Name);
        Assert.Equal("fr-FR", entries[1].Language);
    }

    /* Verifies ResolveVoice returns null when the voice catalog is empty */
    [Fact]
    public void ResolveVoice_WithEmptyCatalog_ReturnsNull()
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog = [];

        // Act
        KittenVoiceItem? resolved = KittenVoices.ResolveVoice(catalog, "en:eleanor", "en");

        // Assert
        Assert.Null(resolved);
    }

    /* Verifies null or whitespace voice IDs resolve to the first voice in defaultLanguage or catalog[0] */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveVoice_WithNullOrWhitespaceId_UsesDefaultLanguageOrFirstEntry(string? voiceId)
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog =
        [
            new("en:eleanor", "en", "eleanor", "Eleanor", "English · Eleanor", "en-US"),
            new("es:lucia", "es", "lucia", "Lucia", "Español · Lucia", "es-ES")
        ];

        // Act
        KittenVoiceItem? matchDefault = KittenVoices.ResolveVoice(catalog, voiceId, "es");
        KittenVoiceItem? fallbackFirst = KittenVoices.ResolveVoice(catalog, voiceId, "de");

        // Assert
        Assert.Equal("es:lucia", matchDefault?.Id);
        Assert.Equal("en:eleanor", fallbackFirst?.Id);
    }

    /* Verifies exact lang:key matches succeed case-insensitively and ignore surrounding whitespace */
    [Fact]
    public void ResolveVoice_WithExactIdMatchCaseInsensitive_ReturnsMatchingItem()
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog =
        [
            new("en:eleanor", "en", "eleanor", "Eleanor", "English · Eleanor", "en-US"),
            new("fr:celine", "fr", "celine", "Celine", "Français · Celine", "fr-FR")
        ];

        // Act
        KittenVoiceItem? resolved = KittenVoices.ResolveVoice(catalog, "  FR:CELINE  ", "en");

        // Assert
        Assert.Equal("fr:celine", resolved?.Id);
    }

    /* Verifies unambiguous short VoiceKey or Name queries resolve to the matching catalog item */
    [Theory]
    [InlineData("aria_key")]
    [InlineData("ARIA_KEY")]
    [InlineData("Aria Display")]
    public void ResolveVoice_WithUnambiguousShortKeyOrName_ReturnsMatchingItem(string query)
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog =
        [
            new("en:eleanor", "en", "eleanor", "Eleanor", "English · Eleanor", "en-US"),
            new("es:aria_key", "es", "aria_key", "Aria Display", "Español · Aria Display", "es-ES")
        ];

        // Act
        KittenVoiceItem? resolved = KittenVoices.ResolveVoice(catalog, query, "en");

        // Assert
        Assert.Equal("es:aria_key", resolved?.Id);
    }

    /* Verifies ambiguous short keys prefer defaultLanguage and fall back to the first matching entry */
    [Fact]
    public void ResolveVoice_WithAmbiguousShortKey_DisambiguatesByDefaultLanguageOrFirstMatch()
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog =
        [
            new("en:alex", "en", "alex", "Alex", "English · Alex", "en-US"),
            new("de:alex", "de", "alex", "Alex", "Deutsch · Alex", "de-DE")
        ];

        // Act
        KittenVoiceItem? preferredGerman = KittenVoices.ResolveVoice(catalog, "alex", "de");
        KittenVoiceItem? fallbackFirstMatch = KittenVoices.ResolveVoice(catalog, "alex", "fr");

        // Assert
        Assert.Equal("de:alex", preferredGerman?.Id);
        Assert.Equal("en:alex", fallbackFirstMatch?.Id);
    }

    /* Verifies unknown voice IDs fall back to catalog[0] */
    [Fact]
    public void ResolveVoice_WithUnknownKey_FallsBackToFirstCatalogItem()
    {
        // Arrange
        IReadOnlyList<KittenVoiceItem> catalog =
        [
            new("en:eleanor", "en", "eleanor", "Eleanor", "English · Eleanor", "en-US"),
            new("es:lucia", "es", "lucia", "Lucia", "Español · Lucia", "es-ES")
        ];

        // Act
        KittenVoiceItem? resolved = KittenVoices.ResolveVoice(catalog, "nonexistent", "es");

        // Assert
        Assert.Equal("en:eleanor", resolved?.Id);
    }

    /* Verifies deserialized KittenRepoConfig dictionaries preserve case-insensitive key lookups */
    [Fact]
    public void Deserialize_KittenRepoConfig_PreservesCaseInsensitiveDictionaryLookups()
    {
        // Arrange
        const string json = """
            {
              "sample_rate": 24000,
              "phonemizer": "v2",
              "default_weights": "int8",
              "default_language": "en",
              "languages": {
                "en": {
                  "model": "kitten-en",
                  "model_file": "fallback.onnx",
                  "model_files": {
                    "int8": "model_int8.onnx"
                  },
                  "voices": "voices_en.npz"
                }
              },
              "voices": {
                "en": [
                  { "key": "eleanor", "name": "Eleanor", "description": "Calm" }
                ]
              }
            }
            """;

        // Act
        KittenRepoConfig? config = JsonSerializer.Deserialize(json, KittenJsonContext.Default.KittenRepoConfig);

        // Assert
        Assert.NotNull(config);
        Assert.True(config.Languages.ContainsKey("EN"));
        Assert.True(config.Voices.ContainsKey("EN"));
        Assert.Equal("model_int8.onnx", config.Languages["en"].ResolveOnnxFile("INT8"));
    }

    /* Creates an empty placeholder file inside the temporary model directory */
    private void TouchFile(string fileName)
    {
        File.WriteAllBytes(Path.Combine(_tempDir, fileName), []);
    }
}
