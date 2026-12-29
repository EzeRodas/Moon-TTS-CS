using MoonTTS.Core.Services;
using MoonTTS.Domain.Common;
using MoonTTS.Domain.Constants;
using MoonTTS.Domain.Entities;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - DictionaryManagerTests (Class)
            - AddEntry_WithEmptyOrWhitespaceOriginal_ReturnsFailure(string original)
            - AddEntry_WithEmptyOrWhitespaceSpelling_ReturnsFailure(string spelling)
            - AddEntry_AtMaxDictionaryEntriesLimit_ReturnsFailure()
            - AddEntry_OneBelowMaxDictionaryEntriesLimit_SucceedsAndReachesLimit()
            - AddEntry_WithOversizedStrings_TrimsOriginalAndSpellingToMaxLength()
            - AddEntry_WhenOriginalHasOver100LeadingSpacesBeforeWord_DoesNotStoreBlankEntry()
            - AddEntry_WithDuplicateCaseInsensitiveOriginal_ReturnsFailure()
            - AddEntry_WithCaseSensitiveEntries_AllowsDifferentCaseAndRejectsConflicts()
            - UpdateEntry_WithMissingId_ReturnsFailure()
            - UpdateEntry_WithEmptyOriginalOrSpelling_ReturnsFailure(string original, string spelling)
            - UpdateEntry_OnSelf_SucceedsAndRebuildsReplacementRules()
            - UpdateEntry_WhenConflictingWithAnotherEntry_ReturnsFailureWithoutModifyingEntries()
            - DeleteEntry_WithMissingId_ReturnsFailure()
            - DeleteEntry_WithExistingId_RemovesEntryAndStopsReplacing()
            - ReplaceText_WhenDictionaryIsEmpty_ReturnsInputUnchanged(string input)
            - ReplaceText_WithEmptyOrWhitespaceInput_ReturnsInputUnchanged(string input)
            - ReplaceText_WithCaseSensitiveAndInsensitiveEntries_RespectsCaseRules()
            - ReplaceText_WithOverlappingTerms_AppliesLongestMatchPrecedence()
            - ReplaceText_WithWordBoundaries_DoesNotReplacePartialWords()
            - ReplaceText_WithPunctuationEdgedOriginals_ReplacesCorrectly(string original, string spelling, string input, string expected)
*/

/* Unit tests for DictionaryManager CRUD validation, conflict detection, and regex text replacement */
public sealed class DictionaryManagerTests
{
    /* In-memory repository double that raises DictionaryChanged on SaveDictionary */
    private readonly InMemoryConfigurationRepository _repo;

    /* System under test */
    private readonly DictionaryManager _sut;

    /* Initializes a fresh repository and DictionaryManager per test */
    public DictionaryManagerTests()
    {
        _repo = new InMemoryConfigurationRepository();
        _sut = new DictionaryManager(_repo);
    }

    /* Verifies AddEntry rejects empty or whitespace original terms */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void AddEntry_WithEmptyOrWhitespaceOriginal_ReturnsFailure(string original)
    {
        // Arrange
        const string spelling = "replacement";

        // Act
        Result result = _sut.AddEntry(original, spelling);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Original word cannot be empty.", result.ErrorMessage);
        Assert.Empty(_sut.GetEntries());
        Assert.Equal(0, _repo.SaveDictionaryCount);
    }

    /* Verifies AddEntry rejects empty or whitespace replacement spellings */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    public void AddEntry_WithEmptyOrWhitespaceSpelling_ReturnsFailure(string spelling)
    {
        // Arrange
        const string original = "API";

        // Act
        Result result = _sut.AddEntry(original, spelling);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Replacement spelling cannot be empty.", result.ErrorMessage);
        Assert.Empty(_sut.GetEntries());
        Assert.Equal(0, _repo.SaveDictionaryCount);
    }

    /* Verifies AddEntry fails when the dictionary already contains MaxDictionaryEntries items */
    [Fact]
    public void AddEntry_AtMaxDictionaryEntriesLimit_ReturnsFailure()
    {
        // Arrange
        _repo.DictionaryEntries = Enumerable.Range(0, AppConstants.MaxDictionaryEntries)
            .Select(i => new DictionaryEntry
            {
                Original = $"term{i}",
                Spelling = $"spoken{i}"
            })
            .ToList();
        var manager = new DictionaryManager(_repo);

        // Act
        Result result = manager.AddEntry("overflow", "overflow");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal($"Dictionary has reached its maximum limit of {AppConstants.MaxDictionaryEntries} entries.", result.ErrorMessage);
        Assert.Equal(AppConstants.MaxDictionaryEntries, manager.GetEntries().Count);
        Assert.Equal(0, _repo.SaveDictionaryCount);
    }

    /* Verifies AddEntry succeeds when at MaxDictionaryEntries - 1 and reaches the exact limit */
    [Fact]
    public void AddEntry_OneBelowMaxDictionaryEntriesLimit_SucceedsAndReachesLimit()
    {
        // Arrange
        _repo.DictionaryEntries = Enumerable.Range(0, AppConstants.MaxDictionaryEntries - 1)
            .Select(i => new DictionaryEntry
            {
                Original = $"term{i}",
                Spelling = $"spoken{i}"
            })
            .ToList();
        var manager = new DictionaryManager(_repo);

        // Act
        Result addFinalResult = manager.AddEntry("finalterm", "final spoken");
        Result addExtraResult = manager.AddEntry("extratest", "extra spoken");

        // Assert
        Assert.True(addFinalResult.IsSuccess);
        Assert.True(addExtraResult.IsFailure);
        Assert.Equal(AppConstants.MaxDictionaryEntries, manager.GetEntries().Count);
    }

    /* Verifies AddEntry truncates original and spelling strings exceeding 100 characters */
    [Fact]
    public void AddEntry_WithOversizedStrings_TrimsOriginalAndSpellingToMaxLength()
    {
        // Arrange
        string oversizedOriginal = new('a', 150);
        string oversizedSpelling = new('b', 150);

        // Act
        Result result = _sut.AddEntry(oversizedOriginal, oversizedSpelling);

        // Assert
        Assert.True(result.IsSuccess);
        DictionaryEntry entry = Assert.Single(_sut.GetEntries());
        Assert.Equal(100, entry.Original.Length);
        Assert.Equal(100, entry.Spelling.Length);
        Assert.Equal(new string('a', 100), entry.Original);
        Assert.Equal(new string('b', 100), entry.Spelling);
    }

    /* Verifies AddEntry trims leading whitespace before truncating so oversized leading spaces never persist a blank entry */
    [Fact]
    public void AddEntry_WhenOriginalHasOver100LeadingSpacesBeforeWord_DoesNotStoreBlankEntry()
    {
        // Arrange
        string paddedOriginal = new string(' ', 105) + "hello";

        // Act
        Result result = _sut.AddEntry(paddedOriginal, "greeting");

        // Assert
        Assert.True(
            result.IsFailure || !string.IsNullOrWhiteSpace(Assert.Single(_sut.GetEntries()).Original));
    }

    /* Verifies AddEntry rejects duplicate entries ignoring case when default case-insensitive mode is used */
    [Fact]
    public void AddEntry_WithDuplicateCaseInsensitiveOriginal_ReturnsFailure()
    {
        // Arrange
        _sut.AddEntry("Api", "A P I");

        // Act
        Result result = _sut.AddEntry("API", "Application Interface");

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("An entry for 'API' already exists.", result.ErrorMessage);
        Assert.Single(_sut.GetEntries());
    }

    /* Verifies case-sensitive entries allow differing case variants while rejecting exact or insensitive conflicts */
    [Fact]
    public void AddEntry_WithCaseSensitiveEntries_AllowsDifferentCaseAndRejectsConflicts()
    {
        // Arrange
        Result first = _sut.AddEntry("Aws", "A W S", caseSensitive: true);

        // Act
        Result differentCase = _sut.AddEntry("aws", "amazon web services", caseSensitive: true);
        Result exactDuplicate = _sut.AddEntry("Aws", "duplicate", caseSensitive: true);
        Result insensitiveConflict = _sut.AddEntry("AWS", "insensitive", caseSensitive: false);

        // Assert
        Assert.True(first.IsSuccess);
        Assert.True(differentCase.IsSuccess);
        Assert.True(exactDuplicate.IsFailure);
        Assert.True(insensitiveConflict.IsFailure);
        Assert.Equal(2, _sut.GetEntries().Count);
    }

    /* Verifies UpdateEntry returns failure when the target entry Id does not exist */
    [Fact]
    public void UpdateEntry_WithMissingId_ReturnsFailure()
    {
        // Arrange
        _sut.AddEntry("hello", "helo");
        Guid missingId = Guid.NewGuid();

        // Act
        Result result = _sut.UpdateEntry(missingId, "world", "wurld", caseSensitive: false);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal($"Dictionary entry with id {missingId} was not found.", result.ErrorMessage);
        Assert.Single(_sut.GetEntries());
    }

    /* Verifies UpdateEntry rejects empty or whitespace original or spelling values */
    [Theory]
    [InlineData("", "valid")]
    [InlineData("   ", "valid")]
    [InlineData("valid", "")]
    [InlineData("valid", "   ")]
    public void UpdateEntry_WithEmptyOriginalOrSpelling_ReturnsFailure(string original, string spelling)
    {
        // Arrange
        _sut.AddEntry("init", "initial");
        Guid id = _sut.GetEntries()[0].Id;

        // Act
        Result result = _sut.UpdateEntry(id, original, spelling, caseSensitive: false);

        // Assert
        Assert.True(result.IsFailure);
        DictionaryEntry entry = Assert.Single(_sut.GetEntries());
        Assert.Equal("init", entry.Original);
        Assert.Equal("initial", entry.Spelling);
    }

    /* Verifies UpdateEntry allows updating an entry in place and refreshes compiled replacement rules */
    [Fact]
    public void UpdateEntry_OnSelf_SucceedsAndRebuildsReplacementRules()
    {
        // Arrange
        _sut.AddEntry("TTS", "T T S", caseSensitive: false);
        Guid id = _sut.GetEntries()[0].Id;
        Assert.Equal("Use T T S now", _sut.ReplaceText("Use TTS now"));

        // Act
        Result result = _sut.UpdateEntry(id, "tts", "Text To Speech", caseSensitive: true);

        // Assert
        Assert.True(result.IsSuccess);
        DictionaryEntry updated = Assert.Single(_sut.GetEntries());
        Assert.Equal("tts", updated.Original);
        Assert.Equal("Text To Speech", updated.Spelling);
        Assert.True(updated.CaseSensitive);
        Assert.Equal("Use Text To Speech now", _sut.ReplaceText("Use tts now"));
        Assert.Equal("Use TTS now", _sut.ReplaceText("Use TTS now"));
    }

    /* Verifies UpdateEntry fails when renaming collides with a different entry and leaves entries intact */
    [Fact]
    public void UpdateEntry_WhenConflictingWithAnotherEntry_ReturnsFailureWithoutModifyingEntries()
    {
        // Arrange
        _sut.AddEntry("alpha", "alf");
        _sut.AddEntry("beta", "bet");
        Guid betaId = _sut.GetEntries().Single(e => e.Original == "beta").Id;

        // Act
        Result result = _sut.UpdateEntry(betaId, "ALPHA", "collision", caseSensitive: false);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal("Another entry for 'ALPHA' already exists.", result.ErrorMessage);
        DictionaryEntry betaEntry = _sut.GetEntries().Single(e => e.Id == betaId);
        Assert.Equal("beta", betaEntry.Original);
        Assert.Equal("bet", betaEntry.Spelling);
    }

    /* Verifies DeleteEntry returns failure when the target Id is not found */
    [Fact]
    public void DeleteEntry_WithMissingId_ReturnsFailure()
    {
        // Arrange
        _sut.AddEntry("hello", "helo");
        Guid missingId = Guid.NewGuid();

        // Act
        Result result = _sut.DeleteEntry(missingId);

        // Assert
        Assert.True(result.IsFailure);
        Assert.Equal($"Dictionary entry with id {missingId} was not found.", result.ErrorMessage);
        Assert.Single(_sut.GetEntries());
    }

    /* Verifies DeleteEntry removes the entry from the repository and stops ReplaceText from matching it */
    [Fact]
    public void DeleteEntry_WithExistingId_RemovesEntryAndStopsReplacing()
    {
        // Arrange
        _sut.AddEntry("foo", "bar");
        Guid id = _sut.GetEntries()[0].Id;
        Assert.Equal("say bar", _sut.ReplaceText("say foo"));

        // Act
        Result result = _sut.DeleteEntry(id);

        // Assert
        Assert.True(result.IsSuccess);
        Assert.Empty(_sut.GetEntries());
        Assert.Equal("say foo", _sut.ReplaceText("say foo"));
    }

    /* Verifies ReplaceText returns the input unchanged when the dictionary has no entries */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Nothing should change here.")]
    public void ReplaceText_WhenDictionaryIsEmpty_ReturnsInputUnchanged(string input)
    {
        // Arrange
        Assert.Empty(_sut.GetEntries());

        // Act
        string result = _sut.ReplaceText(input);

        // Assert
        Assert.Equal(input, result);
    }

    /* Verifies ReplaceText returns empty or whitespace input unchanged even when rules are configured */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public void ReplaceText_WithEmptyOrWhitespaceInput_ReturnsInputUnchanged(string input)
    {
        // Arrange
        _sut.AddEntry("hello", "world");

        // Act
        string result = _sut.ReplaceText(input);

        // Assert
        Assert.Equal(input, result);
    }

    /* Verifies ReplaceText honors exact case-sensitive rules without altering non-matching casing */
    [Fact]
    public void ReplaceText_WithCaseSensitiveAndInsensitiveEntries_RespectsCaseRules()
    {
        // Arrange
        _sut.AddEntry("Aws", "A W S", caseSensitive: true);
        _sut.AddEntry("api", "A P I", caseSensitive: false);

        // Act
        string result = _sut.ReplaceText("Aws calls the API while aws stays untouched.");

        // Assert
        Assert.Equal("A W S calls the A P I while aws stays untouched.", result);
    }

    /* Verifies ReplaceText matches longer phrases before shorter prefixes regardless of insertion order */
    [Fact]
    public void ReplaceText_WithOverlappingTerms_AppliesLongestMatchPrecedence()
    {
        // Arrange
        _sut.AddEntry("New York", "N Y");
        _sut.AddEntry("New York City", "Big Apple");

        // Act
        string result = _sut.ReplaceText("Welcome to New York City and New York.");

        // Assert
        Assert.Equal("Welcome to Big Apple and N Y.", result);
    }

    /* Verifies word boundaries prevent replacing short entries inside longer words */
    [Fact]
    public void ReplaceText_WithWordBoundaries_DoesNotReplacePartialWords()
    {
        // Arrange
        _sut.AddEntry("cat", "feline");

        // Act
        string result = _sut.ReplaceText("The cat saw a catfish and scattered.");

        // Assert
        Assert.Equal("The feline saw a catfish and scattered.", result);
    }

    /* Verifies originals starting or ending with punctuation still match and replace properly */
    [Theory]
    [InlineData("C#", "C sharp", "I code in C# every day.", "I code in C sharp every day.")]
    [InlineData(".NET", "dot net", "Built with .NET 10 runtime.", "Built with dot net 10 runtime.")]
    [InlineData("C++", "C plus plus", "Writing C++ code cleanly.", "Writing C plus plus code cleanly.")]
    public void ReplaceText_WithPunctuationEdgedOriginals_ReplacesCorrectly(
        string original,
        string spelling,
        string input,
        string expected)
    {
        // Arrange
        _sut.AddEntry(original, spelling);

        // Act
        string result = _sut.ReplaceText(input);

        // Assert
        Assert.Equal(expected, result);
    }
}
