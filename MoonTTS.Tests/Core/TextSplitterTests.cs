using MoonTTS.Core.Utilities;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - TextSplitterTests (Class)
            - SplitIntoSentences_WithEmptyOrWhitespace_ReturnsEmptyList(string? input)
            - SplitIntoSentences_WithExcessiveWhitespace_NormalizesSpaces()
            - SplitIntoSentences_WithStandardTerminators_SplitsLongSentences()
            - SplitIntoSentences_WithQuotedTerminator_KeepsClosingQuoteAttached()
            - SplitIntoSentences_WithProtectedPeriodBoundaries_DoesNotSplitPrematurely(string input)
            - SplitIntoSentences_WithShortSegments_MergesIntoBalancedChunks()
            - SplitIntoSentences_WithLongClauseDelimiter_SplitsOnNaturalDelimiter()
            - SplitIntoSentences_WithPunctuationFreeRunOn_HardSplitsWithoutDroppingWords()
            - SplitIntoSentences_WithMultilingualAndEmojiText_PreservesBoundariesAndSurrogates()
*/

/* Unit tests for TextSplitter sentence boundary heuristics and chunk balancing */
public sealed class TextSplitterTests
{
    /* Verifies null, empty, and whitespace-only strings return an empty list */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t  ")]
    public void SplitIntoSentences_WithEmptyOrWhitespace_ReturnsEmptyList(string input)
    {
        // Arrange / Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Empty(result);
    }

    /* Verifies mixed whitespace sequences are collapsed into single spaces */
    [Fact]
    public void SplitIntoSentences_WithExcessiveWhitespace_NormalizesSpaces()
    {
        // Arrange
        string input = "  Hello   world\r\n\tthis  is   normalized.  ";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Single(result);
        Assert.Equal("Hello world this is normalized.", result[0]);
    }

    /* Verifies long sentences terminated by period, exclamation, or question mark are split cleanly */
    [Fact]
    public void SplitIntoSentences_WithStandardTerminators_SplitsLongSentences()
    {
        // Arrange
        string input = "First sentence has enough length to stand alone. Second sentence shouts with real excitement! Third sentence asks a clear question?";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Equal(3, result.Count);
        Assert.Equal("First sentence has enough length to stand alone.", result[0]);
        Assert.Equal("Second sentence shouts with real excitement!", result[1]);
        Assert.Equal("Third sentence asks a clear question?", result[2]);
    }

    /* Verifies closing quotation marks remain attached to the terminating sentence */
    [Fact]
    public void SplitIntoSentences_WithQuotedTerminator_KeepsClosingQuoteAttached()
    {
        // Arrange
        string input = "She stood up and said \"Hello there, my friend.\" Then she walked quietly into the room.";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Equal(2, result.Count);
        Assert.EndsWith("friend.\"", result[0]);
        Assert.StartsWith("Then she", result[1]);
    }

    /* Verifies lowercase continuations, ellipses, initials, acronyms, and titles do not trigger false splits */
    [Theory]
    [InlineData("Use e.g. samples when testing this sentence splitter carefully.")]
    [InlineData("Wait... really? Let us verify this stays together cleanly.")]
    [InlineData("Mr. J. R. R. Tolkien wrote several very famous fantasy books.")]
    [InlineData("The U.S.A. economy grew steadily over that entire decade.")]
    [InlineData("Dr. Smith and Prof. Moriarty met near the old train station.")]
    public void SplitIntoSentences_WithProtectedPeriodBoundaries_DoesNotSplitPrematurely(string input)
    {
        // Arrange / Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Single(result);
        Assert.Equal(input, result[0]);
    }

    /* Verifies adjacent short segments below MinChunkLength are merged together */
    [Fact]
    public void SplitIntoSentences_WithShortSegments_MergesIntoBalancedChunks()
    {
        // Arrange
        string input = "Hi! Yes. Okay. Sure. Fine.";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Single(result);
        Assert.Equal("Hi! Yes. Okay. Sure. Fine.", result[0]);
    }

    /* Verifies sentences exceeding 100 characters split on natural clause delimiters */
    [Fact]
    public void SplitIntoSentences_WithLongClauseDelimiter_SplitsOnNaturalDelimiter()
    {
        // Arrange
        string input = "This opening clause is long enough to be meaningful, and the second clause continues calmly with enough words to exceed one hundred characters total.";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.True(result.Count >= 2);
        Assert.EndsWith(",", result[0]);
        Assert.All(result, chunk => Assert.True(chunk.Length <= 100 || !chunk.Contains(", ")));
    }

    /* Verifies punctuation-free run-on sentences exceeding 180 chars are split without losing words */
    [Fact]
    public void SplitIntoSentences_WithPunctuationFreeRunOn_HardSplitsWithoutDroppingWords()
    {
        // Arrange
        string input = string.Join(' ', Enumerable.Repeat("word", 50));

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.True(result.Count >= 2);
        Assert.Equal(input, string.Join(' ', result));
    }

    /* Verifies CJK, Devanagari, Arabic global terminators and UTF-16 emoji surrogate pairs are handled cleanly */
    [Fact]
    public void SplitIntoSentences_WithMultilingualAndEmojiText_PreservesBoundariesAndSurrogates()
    {
        // Arrange — each CJK sentence is at least 25 chars so short-fragment merging does not collapse them
        string cjk = "你好世界测试这是一个足够长的中文句子用于验证切分逻辑和标点符号。第二个中文句子也足够长而且包含😀表情用于测试代理对完整性！第三个中文句子在这里正常结束并且包含足够的字符数量？";
        string hindi = "यह एक पर्याप्त लंबा हिंदी वाक्य है।";
        string arabic = "هل هذه الجملة العربية طويلة بما يكفي؟";

        // Act
        List<string> cjkResult = TextSplitter.SplitIntoSentences(cjk);
        List<string> hindiResult = TextSplitter.SplitIntoSentences(hindi);
        List<string> arabicResult = TextSplitter.SplitIntoSentences(arabic);

        // Assert
        Assert.Contains("😀", string.Concat(cjkResult));
        Assert.Equal(3, cjkResult.Count);
        Assert.Single(hindiResult);
        Assert.Equal(hindi, hindiResult[0]);
        Assert.Single(arabicResult);
        Assert.Equal(arabic, arabicResult[0]);
    }
}
