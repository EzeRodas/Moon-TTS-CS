using System.Reflection;
using System.Runtime.Versioning;
using System.Text.Json;
using MoonTTS.Avalonia.Services;
using MoonTTS.Domain.Entities;
using MoonTTS.Infrastructure.Persistence;
using MoonTTS.Tests.Attributes;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Avalonia;

/* File Structure:
        - LocalizationServiceTests (Class)
            - _pathProvider
            - _sut
            - LocalizationServiceTests()
            - Dispose()
            - GetLocalesDir()
            - FindSolutionRoot()
            - WriteCustomLocale(string fileName, string content)
            - BundledLocales_EnAndEs_MatchAllUiStringsPropertiesAndAreNonEmpty(string localeFileName)
            - GetAvailableLanguages_WhenLocalesDirectoryMissing_ReturnsBuiltInLanguagesOnly()
            - GetAvailableLanguages_WhenPathProviderFails_ReturnsBuiltInLanguagesOnly()
            - GetAvailableLanguages_WithCustomPacksAndBuiltInDuplicates_DeduplicatesAndSortsAlphabetically()
            - GetAvailableLanguages_WithReverseOrderCustomPacks_SortsAlphabeticallyAndResolvesDisplayNames()
            - GetAvailableLanguages_WithUnsafeFilenameInLocalesDir_IgnoresUnsafeLocaleFile()
            - SetLanguage_WithCustomOverride_UpdatesCurrentLanguageStringsAndRaisesEvent()
            - SetLanguage_WithNullWhitespaceAndBoundaryLengthCodes_LoadsExpectedCustomOverride(string? inputCode, string fileCode, string expectedCurrentLanguage)
            - SetLanguage_WithNonExistentCustomCode_DoesNotThrowAndReturnsEnglishDefaults()
            - SetLanguage_WithMalformedCustomJson_DoesNotThrowAndFallsBackToDefaults()
            - SetLanguage_WithExclusivelyLockedCustomFile_DoesNotThrowAndFallsBackToDefaults()
            - SetLanguage_WithUnreadableCustomFile_DoesNotThrowAndFallsBackToDefaults()
            - SetLanguage_WithUnsafeOrTraversalLanguageCode_DoesNotReadOutsideLocalesDirectory(string unsafeCode)
            - SetLanguage_WithUnsafeLanguageCode_DoesNotPersistUnsafeCodeInCurrentLanguage()
*/

/* Unit tests for LocalizationService bundled locale schemas, language discovery, overrides, and path safety */
public sealed class LocalizationServiceTests : IDisposable
{
    /* Isolated temporary directory provider for custom locale packs */
    private readonly TestPathProvider _pathProvider;

    /* System under test */
    private readonly LocalizationService _sut;

    /* Initializes an isolated path provider and LocalizationService per test */
    public LocalizationServiceTests()
    {
        _pathProvider = new TestPathProvider();
        _sut = new LocalizationService(_pathProvider);
    }

    /* Cleans up the temporary root directory created by TestPathProvider */
    public void Dispose() => _pathProvider.Dispose();

    /* Resolves and creates the temporary locales directory path */
    private string GetLocalesDir()
    {
        var result = _pathProvider.GetLocalesDirectory();
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        Directory.CreateDirectory(result.Value);
        return result.Value;
    }

    /* Walks up from AppContext.BaseDirectory to locate the repository root containing MoonTTS.slnx */
    private static string FindSolutionRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MoonTTS.slnx")))
                return dir.FullName;

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate MoonTTS.slnx walking up from AppContext.BaseDirectory.");
    }

    /* Writes a custom locale JSON file inside the isolated locales directory */
    private string WriteCustomLocale(string fileName, string content)
    {
        string path = Path.Combine(GetLocalesDir(), fileName);
        File.WriteAllText(path, content);
        return path;
    }

    /* Verifies bundled en.json and es.json define every UiStrings property with no missing/extra keys and non-whitespace values */
    [Theory]
    [InlineData("en.json")]
    [InlineData("es.json")]
    public void BundledLocales_EnAndEs_MatchAllUiStringsPropertiesAndAreNonEmpty(string localeFileName)
    {
        // Arrange
        string root = FindSolutionRoot();
        string localePath = Path.Combine(root, "MoonTTS.Avalonia", "Assets", "Locales", localeFileName);
        Assert.True(File.Exists(localePath), $"Missing bundled locale file: {localePath}");

        string json = File.ReadAllText(localePath);
        PropertyInfo[] stringProps = typeof(UiStrings)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string))
            .ToArray();
        HashSet<string> expectedKeys = stringProps.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);

        // Act
        using JsonDocument document = JsonDocument.Parse(json);
        UiStrings? deserialized = JsonSerializer.Deserialize(json, AppJsonContext.Default.UiStrings);

        // Assert
        Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        var jsonKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonProperty prop in document.RootElement.EnumerateObject())
        {
            Assert.True(jsonKeys.Add(prop.Name), $"Duplicate key '{prop.Name}' in {localeFileName}.");
            Assert.Equal(JsonValueKind.String, prop.Value.ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(prop.Value.GetString()), $"Empty JSON value for '{prop.Name}' in {localeFileName}.");
        }

        List<string> missingKeys = expectedKeys.Except(jsonKeys, StringComparer.Ordinal).OrderBy(k => k).ToList();
        List<string> extraKeys = jsonKeys.Except(expectedKeys, StringComparer.Ordinal).OrderBy(k => k).ToList();
        Assert.Empty(missingKeys);
        Assert.Empty(extraKeys);

        Assert.NotNull(deserialized);
        foreach (PropertyInfo prop in stringProps)
        {
            string? value = prop.GetValue(deserialized) as string;
            Assert.False(string.IsNullOrWhiteSpace(value), $"Deserialized UiStrings.{prop.Name} was empty for {localeFileName}.");
        }
    }

    /* Verifies GetAvailableLanguages returns only built-in languages when the locales directory does not exist */
    [Fact]
    public void GetAvailableLanguages_WhenLocalesDirectoryMissing_ReturnsBuiltInLanguagesOnly()
    {
        // Arrange
        var dirResult = _pathProvider.GetLocalesDirectory();
        Assert.True(dirResult.IsSuccess);
        Assert.False(Directory.Exists(dirResult.Value));

        // Act
        IReadOnlyList<LanguageOption> languages = _sut.GetAvailableLanguages();

        // Assert
        Assert.Equal(
            new LanguageOption[]
            {
                new("en", "English"),
                new("es", "Español")
            },
            languages);
    }

    /* Verifies GetAvailableLanguages falls back to built-in languages when the path provider fails */
    [Fact]
    public void GetAvailableLanguages_WhenPathProviderFails_ReturnsBuiltInLanguagesOnly()
    {
        // Arrange
        _pathProvider.FailureMessage = "Locales directory unavailable";

        // Act
        IReadOnlyList<LanguageOption> languages = _sut.GetAvailableLanguages();

        // Assert
        Assert.Equal(
            new LanguageOption[]
            {
                new("en", "English"),
                new("es", "Español")
            },
            languages);
    }

    /* Verifies GetAvailableLanguages discovers custom JSON packs, deduplicates built-in codes, and sorts custom languages alphabetically */
    [Fact]
    public void GetAvailableLanguages_WithCustomPacksAndBuiltInDuplicates_DeduplicatesAndSortsAlphabetically()
    {
        // Arrange
        WriteCustomLocale("en.json", "{}");
        WriteCustomLocale("ES.json", "{}");
        WriteCustomLocale("fr.json", "{}");
        WriteCustomLocale("de.json", "{}");
        WriteCustomLocale("ignored.txt", "not json");

        // Act
        IReadOnlyList<LanguageOption> languages = _sut.GetAvailableLanguages();

        // Assert
        Assert.Equal(4, languages.Count);
        Assert.Equal(new LanguageOption("en", "English"), languages[0]);
        Assert.Equal(new LanguageOption("es", "Español"), languages[1]);

        IReadOnlyList<LanguageOption> custom = languages.Skip(2).ToList();
        Assert.Equal(2, custom.Count);
        Assert.True(
            string.Compare(custom[0].DisplayName, custom[1].DisplayName, StringComparison.CurrentCultureIgnoreCase) <= 0,
            $"Expected custom languages sorted alphabetically, got '{custom[0].DisplayName}' before '{custom[1].DisplayName}'.");
        Assert.Equal("de", custom[0].Code);
        Assert.Equal("fr", custom[1].Code);
    }

    /* Verifies GetAvailableLanguages sorts reverse-ordered custom packs alphabetically by resolved native display name */
    [Fact]
    public void GetAvailableLanguages_WithReverseOrderCustomPacks_SortsAlphabeticallyAndResolvesDisplayNames()
    {
        // Arrange
        WriteCustomLocale("zz.json", "{}");
        WriteCustomLocale("fr.json", "{}");
        WriteCustomLocale("de.json", "{}");

        // Act
        IReadOnlyList<LanguageOption> languages = _sut.GetAvailableLanguages();

        // Assert
        Assert.Equal(
            new LanguageOption[]
            {
                new("en", "English"),
                new("es", "Español"),
                new("de", "Deutsch"),
                new("fr", "Français"),
                new("zz", "ZZ")
            },
            languages);
    }

    /* Verifies GetAvailableLanguages ignores custom JSON files whose names fail IsSafeLanguageCode */
    [Fact]
    public void GetAvailableLanguages_WithUnsafeFilenameInLocalesDir_IgnoresUnsafeLocaleFile()
    {
        // Arrange
        WriteCustomLocale("en$1.json", "{}");
        WriteCustomLocale("fr.json", "{}");

        // Act
        IReadOnlyList<LanguageOption> languages = _sut.GetAvailableLanguages();

        // Assert
        Assert.DoesNotContain(languages, l => string.Equals(l.Code, "en$1", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(languages, l => string.Equals(l.Code, "fr", StringComparison.OrdinalIgnoreCase));
    }

    /* Verifies SetLanguage applies partial custom locale overrides while preserving English defaults for omitted keys and raises LanguageChanged */
    [Fact]
    public void SetLanguage_WithCustomOverride_UpdatesCurrentLanguageStringsAndRaisesEvent()
    {
        // Arrange
        WriteCustomLocale("fr.json", """
            {
              "TrayOpen": "Ouvrir Moon-TTS",
              "GeneralTab": "Général"
            }
            """);
        int changedCount = 0;
        _sut.LanguageChanged += () => changedCount++;

        // Act
        _sut.SetLanguage("  FR  ");

        // Assert
        Assert.Equal("fr", _sut.CurrentLanguage);
        Assert.Equal("Ouvrir Moon-TTS", _sut.Strings.TrayOpen);
        Assert.Equal("Général", _sut.Strings.GeneralTab);
        Assert.Equal("Exit", _sut.Strings.TrayExit);
        Assert.Equal(1, changedCount);
    }

    /* Verifies SetLanguage handles null, whitespace, min-length (1), max-length (32), and BCP-47 identifier codes */
    [Theory]
    [InlineData(null, "en", "en")]
    [InlineData("", "en", "en")]
    [InlineData("   ", "en", "en")]
    [InlineData("a", "a", "a")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("PT-BR_1", "pt-br_1", "pt-br_1")]
    public void SetLanguage_WithNullWhitespaceAndBoundaryLengthCodes_LoadsExpectedCustomOverride(
        string? inputCode,
        string fileCode,
        string expectedCurrentLanguage)
    {
        // Arrange
        string marker = $"Custom-{fileCode}";
        WriteCustomLocale($"{fileCode}.json", $$"""{"TrayOpen":"{{marker}}"}""");

        // Act
        _sut.SetLanguage(inputCode);

        // Assert
        Assert.Equal(expectedCurrentLanguage, _sut.CurrentLanguage);
        Assert.Equal(marker, _sut.Strings.TrayOpen);
    }

    /* Verifies SetLanguage with a non-existent custom code does not throw and falls back to English defaults */
    [Fact]
    public void SetLanguage_WithNonExistentCustomCode_DoesNotThrowAndReturnsEnglishDefaults()
    {
        // Arrange
        int changedCount = 0;
        _sut.LanguageChanged += () => changedCount++;

        // Act
        _sut.SetLanguage("xx");

        // Assert
        Assert.Equal("xx", _sut.CurrentLanguage);
        Assert.Equal("Open Moon-TTS", _sut.Strings.TrayOpen);
        Assert.Equal("Exit", _sut.Strings.TrayExit);
        Assert.Equal(1, changedCount);
    }

    /* Verifies malformed custom JSON falls back to default strings without throwing when AssetLoader is unavailable */
    [Fact]
    public void SetLanguage_WithMalformedCustomJson_DoesNotThrowAndFallsBackToDefaults()
    {
        // Arrange
        WriteCustomLocale("zz.json", "{ malformed json");
        int changedCount = 0;
        _sut.LanguageChanged += () => changedCount++;

        // Act
        _sut.SetLanguage("zz");

        // Assert
        Assert.Equal("zz", _sut.CurrentLanguage);
        Assert.Equal("Open Moon-TTS", _sut.Strings.TrayOpen);
        Assert.Equal(1, changedCount);
    }

    /* Verifies an exclusively locked custom locale file triggers IOException fallback without throwing */
    [Fact]
    public void SetLanguage_WithExclusivelyLockedCustomFile_DoesNotThrowAndFallsBackToDefaults()
    {
        // Arrange
        string path = WriteCustomLocale("lockedio.json", """{"TrayOpen":"SHOULD_NOT_LOAD"}""");
        int changedCount = 0;
        _sut.LanguageChanged += () => changedCount++;

        using FileStream exclusiveLock = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        _sut.SetLanguage("lockedio");

        // Assert
        Assert.Equal("lockedio", _sut.CurrentLanguage);
        Assert.Equal("Open Moon-TTS", _sut.Strings.TrayOpen);
        Assert.Equal(1, changedCount);
    }

    /* Verifies an unreadable custom locale file triggers UnauthorizedAccessException fallback without throwing */
    [OsFact(TargetOs.Unix)]
    [UnsupportedOSPlatform("windows")]
    public void SetLanguage_WithUnreadableCustomFile_DoesNotThrowAndFallsBackToDefaults()
    {
        // Arrange
        string path = WriteCustomLocale("locked.json", """{"TrayOpen":"SHOULD_NOT_LOAD"}""");
        int changedCount = 0;
        _sut.LanguageChanged += () => changedCount++;

        File.SetUnixFileMode(path, UnixFileMode.None);
        try
        {
            // Act
            _sut.SetLanguage("locked");
        }
        finally
        {
            if (File.Exists(path))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        // Assert
        Assert.Equal("locked", _sut.CurrentLanguage);
        Assert.Equal("Open Moon-TTS", _sut.Strings.TrayOpen);
        Assert.Equal(1, changedCount);
    }

    /* Verifies unsafe or path-traversal language codes never read files outside the locales directory */
    [Theory]
    [InlineData("../secret")]
    [InlineData("en/../../x")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("en$1")]
    public void SetLanguage_WithUnsafeOrTraversalLanguageCode_DoesNotReadOutsideLocalesDirectory(string unsafeCode)
    {
        // Arrange
        string localesDir = GetLocalesDir();
        string configDir = Path.GetDirectoryName(localesDir)!;
        File.WriteAllText(Path.Combine(configDir, "secret.json"), """{"TrayOpen":"LEAKED_PARENT"}""");
        File.WriteAllText(Path.Combine(_pathProvider.RootDirectory, "x.json"), """{"TrayOpen":"LEAKED_ROOT"}""");
        WriteCustomLocale("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.json", """{"TrayOpen":"LEAKED_OVERLONG"}""");
        WriteCustomLocale("en$1.json", """{"TrayOpen":"LEAKED_UNSAFE_CHAR"}""");

        // Act
        _sut.SetLanguage(unsafeCode);

        // Assert
        Assert.DoesNotContain("LEAKED", _sut.Strings.TrayOpen, StringComparison.Ordinal);
        Assert.Equal("Open Moon-TTS", _sut.Strings.TrayOpen);
    }

    /* Verifies unsafe language codes are normalized to "en" instead of persisted in CurrentLanguage */
    [Fact]
    public void SetLanguage_WithUnsafeLanguageCode_DoesNotPersistUnsafeCodeInCurrentLanguage()
    {
        // Arrange
        Assert.Equal("en", _sut.CurrentLanguage);

        // Act
        _sut.SetLanguage("../secret");

        // Assert
        Assert.Equal("en", _sut.CurrentLanguage);
        Assert.Equal("Open Moon-TTS", _sut.Strings.TrayOpen);
    }
}
