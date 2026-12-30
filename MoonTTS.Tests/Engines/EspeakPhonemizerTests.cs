using System.Text;
using MoonTTS.Engine.Kitten;
using Xunit;

namespace MoonTTS.Tests.Engines;

/* File Structure:
        - EspeakPhonemizerTests (Class)
            - IsLanguageSupported_WithKnownAndUnknownCodes_ReturnsExpectedResult(string language, bool expected)
            - Tokenize_WithEmptyOrWhitespace_ReturnsBoundaryTokensOnly(string input)
            - Tokenize_WithKnownAndUnknownSymbols_WrapsKnownIdsAndSkipsUnknowns()
            - Tokenize_WithParentheses_MapsToCommaIdWhenPresentAndSkipsWhenAbsent()
            - ApplyEnglishPostProcessing_WithMisakiAndEspeakSymbols_NormalizesAccurately(string input, string expected)
            - ApplyGenericEspeakPostProcessing_WithDiphthongsTiesHyphensAndGuillemets_NormalizesAccurately(string input, string expected)
            - HindiFlapWordRegex_WithPrecomposedDecomposedAndOtherChars_MatchesExpected(string input, bool expected)
            - HindiFlapInsideWordRegex_WithFlapInsideWordVsBeforePunctuation_ReplacesOnlyInsideWord(string input, string expected)
            - ClauseOrTokenRegex_WithEnglishSentence_SplitsIntoClausesWhitespaceAndPunctuation()
            - ClauseOrTokenRegex_WithHindiDevanagariAndNfdAccents_KeepsCombiningMarksInsideWords()
            - HindiFlapWordRegex_AfterNfcNormalization_MatchesDecomposedDevanagariFlap()
*/

/* Unit tests for pure C# language checks, tokenization, IPA post-processing, and regex helpers in EspeakPhonemizer */
public sealed class EspeakPhonemizerTests
{
    /* Verifies IsLanguageSupported accepts configured language codes case-insensitively and rejects empty/unknown codes */
    [Theory]
    [InlineData("en", true)]
    [InlineData("EN-US", true)]
    [InlineData("en-gb", true)]
    [InlineData("de", true)]
    [InlineData("es", true)]
    [InlineData("it", true)]
    [InlineData("pt", true)]
    [InlineData("ru", true)]
    [InlineData("hi", true)]
    [InlineData("fr", true)]
    [InlineData("da", true)]
    [InlineData("fi", true)]
    [InlineData("ko", true)]
    [InlineData("nl", true)]
    [InlineData("sv", true)]
    [InlineData("sw", true)]
    [InlineData("tr", true)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("zz", false)]
    public void IsLanguageSupported_WithKnownAndUnknownCodes_ReturnsExpectedResult(string language, bool expected)
    {
        // Act
        bool actual = EspeakPhonemizer.IsLanguageSupported(language);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies empty and whitespace phonemized text produce only the [0, 10, 0] framing tokens */
    [Theory]
    [InlineData("")]
    [InlineData("   \t  ")]
    public void Tokenize_WithEmptyOrWhitespace_ReturnsBoundaryTokensOnly(string input)
    {
        // Arrange
        var vocab = new Dictionary<string, int> { ["a"] = 1, [","] = 4 };

        // Act
        long[] tokens = EspeakPhonemizer.Tokenize(input, vocab);

        // Assert
        Assert.Equal(new long[] { 0, 10, 0 }, tokens);
    }

    /* Verifies Tokenize wraps mapped character IDs with [0, ..., 10, 0] and skips unknown symbols */
    [Fact]
    public void Tokenize_WithKnownAndUnknownSymbols_WrapsKnownIdsAndSkipsUnknowns()
    {
        // Arrange
        var vocab = new Dictionary<string, int>
        {
            ["h"] = 12,
            ["ə"] = 25,
            ["l"] = 30
        };

        // Act
        long[] tokens = EspeakPhonemizer.Tokenize("h?ə!l", vocab);

        // Assert
        Assert.Equal(new long[] { 0, 12, 25, 30, 10, 0 }, tokens);
    }

    /* Verifies '(' and ')' fall back to the comma token ID when present in vocab and are skipped otherwise */
    [Fact]
    public void Tokenize_WithParentheses_MapsToCommaIdWhenPresentAndSkipsWhenAbsent()
    {
        // Arrange
        var vocabWithComma = new Dictionary<string, int> { [","] = 4, ["a"] = 7 };
        var vocabWithoutComma = new Dictionary<string, int> { ["a"] = 7 };

        // Act
        long[] withComma = EspeakPhonemizer.Tokenize("(a)", vocabWithComma);
        long[] withoutComma = EspeakPhonemizer.Tokenize("(a)", vocabWithoutComma);

        // Assert
        Assert.Equal(new long[] { 0, 4, 7, 4, 10, 0 }, withComma);
        Assert.Equal(new long[] { 0, 7, 10, 0 }, withoutComma);
    }

    /* Verifies English post-processing normalizes diphthongs, syllabic marks, length marks, flaps, glottals, and ties */
    [Theory]
    [InlineData("a^ɪ", "I")]
    [InlineData("e^ɪ", "A")]
    [InlineData("o^ʊ", "O")]
    [InlineData("a^ʊ", "W")]
    [InlineData("l\u0329", "ᵊl")]
    [InlineData("iː", "i")]
    [InlineData("ɜː", "ɜɹ")]
    [InlineData("ɾ", "T")]
    [InlineData("ʔ", "t")]
    [InlineData("k^a", "ka")]
    [InlineData("hə^l o^ʊ bɑtl\u0329 ɾe^ɪːʔ", "hᵊl O bɑtᵊl TAt")]
    public void ApplyEnglishPostProcessing_WithMisakiAndEspeakSymbols_NormalizesAccurately(string input, string expected)
    {
        // Act
        string actual = EspeakPhonemizer.ApplyEnglishPostProcessing(input);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies generic non-English post-processing maps diphthongs, strips ties/hyphens, and restores guillemets */
    [Theory]
    [InlineData("", "")]
    [InlineData("t^s", "ʦ")]
    [InlineData("d^ʒ", "ʤ")]
    [InlineData("a^ɪ", "I")]
    [InlineData("ə^ʊ", "Q")]
    [InlineData("a^b-c", "abc")]
    [InlineData("«t^s-d^ʒ»", "(ʦʤ)")]
    public void ApplyGenericEspeakPostProcessing_WithDiphthongsTiesHyphensAndGuillemets_NormalizesAccurately(string input, string expected)
    {
        // Act
        string actual = EspeakPhonemizer.ApplyGenericEspeakPostProcessing(input);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies HindiFlapWordRegex detects precomposed and decomposed retroflex flaps and rejects non-flap text */
    [Theory]
    [InlineData("\u095c", true)]
    [InlineData("\u095d", true)]
    [InlineData("\u0921\u093c", true)]
    [InlineData("\u0922\u093c", true)]
    [InlineData("\u0921", false)]
    [InlineData("hello", false)]
    [InlineData("", false)]
    public void HindiFlapWordRegex_WithPrecomposedDecomposedAndOtherChars_MatchesExpected(string input, bool expected)
    {
        // Act
        bool actual = EspeakPhonemizer.HindiFlapWordRegex().IsMatch(input);

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies HindiFlapInsideWordRegex replaces "r." only inside words and leaves "r." before whitespace/punctuation unchanged */
    [Theory]
    [InlineData("kr.a", "kɽa")]
    [InlineData("r.h", "ɽh")]
    [InlineData("kr.", "kr.")]
    [InlineData("kr. a", "kr. a")]
    [InlineData("kr.,", "kr.,")]
    [InlineData("kr..", "kr..")]
    [InlineData("kr.?", "kr.?")]
    [InlineData("kr.!", "kr.!")]
    [InlineData("kr.;", "kr.;")]
    [InlineData("kr.:", "kr.:")]
    [InlineData("kr.…", "kr.…")]
    public void HindiFlapInsideWordRegex_WithFlapInsideWordVsBeforePunctuation_ReplacesOnlyInsideWord(string input, string expected)
    {
        // Act
        string actual = EspeakPhonemizer.HindiFlapInsideWordRegex().Replace(input, "ɽ");

        // Assert
        Assert.Equal(expected, actual);
    }

    /* Verifies ClauseOrTokenRegex splits standard English text into contiguous word clauses, whitespace, and punctuation */
    [Fact]
    public void ClauseOrTokenRegex_WithEnglishSentence_SplitsIntoClausesWhitespaceAndPunctuation()
    {
        // Arrange
        const string text = "Hello, world! It's 2026.";

        // Act
        string[] tokens = EspeakPhonemizer.ClauseOrTokenRegex()
            .Matches(text)
            .Select(m => m.Value)
            .ToArray();

        // Assert
        Assert.Equal(
            new[] { "Hello", ",", " ", "world", "!", " ", "It's 2026", "." },
            tokens);
    }

    /* Verifies ClauseOrTokenRegex keeps Unicode combining marks attached inside Devanagari and NFD words */
    [Fact]
    public void ClauseOrTokenRegex_WithHindiDevanagariAndNfdAccents_KeepsCombiningMarksInsideWords()
    {
        // Arrange
        const string hindiClause = "नमस्ते दुनिया";
        const string nfdWord = "cafe\u0301";

        // Act
        string[] hindiTokens = EspeakPhonemizer.ClauseOrTokenRegex()
            .Matches(hindiClause)
            .Select(m => m.Value)
            .ToArray();
        string[] nfdTokens = EspeakPhonemizer.ClauseOrTokenRegex()
            .Matches(nfdWord)
            .Select(m => m.Value)
            .ToArray();

        // Assert
        Assert.Equal(new[] { "नमस्ते दुनिया" }, hindiTokens);
        Assert.Equal(new[] { "cafe\u0301" }, nfdTokens);
    }

    /* Verifies NFC normalization preserves Devanagari flap detection and composes NFD Latin accents */
    [Fact]
    public void HindiFlapWordRegex_AfterNfcNormalization_MatchesDecomposedDevanagariFlap()
    {
        // Arrange
        string nfdLatin = "cafe\u0301".Normalize(NormalizationForm.FormC);
        string normalizedHindi = "\u0921\u093c".Normalize(NormalizationForm.FormC);

        // Assert
        Assert.Equal("café", nfdLatin);
        Assert.Matches(EspeakPhonemizer.HindiFlapWordRegex(), normalizedHindi);
    }
}
