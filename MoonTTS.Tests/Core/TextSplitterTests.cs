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
            - SplitIntoSentences_WithMaxSentenceLengthBoundary_SplitsOnlyWhenExceeded()
            - SplitIntoSentences_WithTrailingTextWithoutPunctuation_ReturnsTailChunk()
            - SplitIntoSentences_WithProtectedPeriodBoundariesWithLongSides_DoesNotSplit(string input)
            - SplitIntoSentences_WithLongTitleSignatureAtOrPastCutoff_Splits()
            - SplitIntoSentences_WithTrailingDoubleDot_PreservesText()
            - SplitIntoSentences_WithStrongTerminatorLowercaseAndDigit_HandlesNextLetterRules()
            - SplitIntoSentences_WithShortTrailingMergeBoundaries_RespectsMinLengthAndCap()
            - SplitIntoSentences_WithLongClauseMinLengthBoundaries_EnforcesThirtyCharSides()
            - SplitIntoSentences_WithMultipleClauseDelimiters_PicksEarliestValidDelimiter()
            - SplitIntoSentences_WithRepeatedDelimiterAndSecondLoopCheck_StopsAtMaxSentenceLength()
            - SplitIntoSentences_WithHardChunkFallbackBoundaries_HandlesSpacesAndUnbrokenTokens()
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

    /* Verifies exact MaxSentenceLength (100) stays intact while MaxSentenceLength + 1 (101) splits on delimiter */
    [Fact]
    public void SplitIntoSentences_WithMaxSentenceLengthBoundary_SplitsOnlyWhenExceeded()
    {
        // Arrange
        string exact100 = new string('a', 49) + ", " + new string('b', 49);
        string over101 = new string('a', 49) + ", " + new string('b', 50);

        // Act
        List<string> result100 = TextSplitter.SplitIntoSentences(exact100);
        List<string> result101 = TextSplitter.SplitIntoSentences(over101);

        // Assert
        Assert.Single(result100);
        Assert.Equal(exact100, result100[0]);
        Assert.Equal(2, result101.Count);
        Assert.Equal(new string('a', 49) + ",", result101[0]);
        Assert.Equal(new string('b', 50), result101[1]);
    }

    /* Verifies trailing text without terminal punctuation is returned intact as the final chunk */
    [Fact]
    public void SplitIntoSentences_WithTrailingTextWithoutPunctuation_ReturnsTailChunk()
    {
        // Arrange
        string input = "A sentence without any ending punctuation mark at all";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Single(result);
        Assert.Equal(input, result[0]);
    }

    /* Verifies each period-protection rule prevents splitting when both sides exceed MinChunkLength */
    [Theory]
    [InlineData("The committee discussed the budget approx. three hours before making any final decision.")]
    [InlineData("The weary traveler hesitated for a moment.. Then walked steadily down the winding road.")]
    [InlineData("The university invited author J. Tolkien to speak about mythology and ancient legends.")]
    [InlineData("During the morning lecture Dr. Anderson explained the entire architecture very clearly.")]
    [InlineData("The committee invited our friends Prof. Anderson to deliver the opening keynote speech.")]
    public void SplitIntoSentences_WithProtectedPeriodBoundariesWithLongSides_DoesNotSplit(string input)
    {
        // Arrange / Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Single(result);
        Assert.Equal(input, result[0]);
    }

    /* Verifies long title signature past TitleLongWindowCutoff (40) or non-title below cutoff splits cleanly */
    [Fact]
    public void SplitIntoSentences_WithLongTitleSignatureAtOrPastCutoff_Splits()
    {
        // Arrange — exact 40 chars up to and including period triggers cutoff
        string atCutoff = "The committee invited good friends Prof. Anderson delivered the opening keynote.";
        string nonTitleShort = "The committee greeted the president. Everyone applauded loudly in the auditorium.";

        // Act
        List<string> cutoffResult = TextSplitter.SplitIntoSentences(atCutoff);
        List<string> nonTitleResult = TextSplitter.SplitIntoSentences(nonTitleShort);

        // Assert
        Assert.Equal(2, cutoffResult.Count);
        Assert.Equal("The committee invited good friends Prof.", cutoffResult[0]);
        Assert.Equal("Anderson delivered the opening keynote.", cutoffResult[1]);
        Assert.Equal(2, nonTitleResult.Count);
        Assert.Equal("The committee greeted the president.", nonTitleResult[0]);
        Assert.Equal("Everyone applauded loudly in the auditorium.", nonTitleResult[1]);
    }

    /* Verifies double-dot ellipsis at end of string is preserved intact */
    [Fact]
    public void SplitIntoSentences_WithTrailingDoubleDot_PreservesText()
    {
        // Arrange
        string input = "The weary traveler finally stopped moving..";

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Single(result);
        Assert.Equal(input, result[0]);
    }

    /* Verifies strong terminators respect lowercase continuations, digits, and trailing punctuation-only tails */
    [Fact]
    public void SplitIntoSentences_WithStrongTerminatorLowercaseAndDigit_HandlesNextLetterRules()
    {
        // Arrange
        string lowerAfterBang = "Wait a minute and think about this! he shouted loudly across the crowded hallway.";
        string digitsThenLower = "What a surprising result to discover! 42 people arrived at the auditorium early.";
        string punctOnlyTail = "This is a complete sentence right here! ()";

        // Act
        List<string> lowerResult = TextSplitter.SplitIntoSentences(lowerAfterBang);
        List<string> digitResult = TextSplitter.SplitIntoSentences(digitsThenLower);
        List<string> punctResult = TextSplitter.SplitIntoSentences(punctOnlyTail);

        // Assert
        Assert.Single(lowerResult);
        Assert.Equal(lowerAfterBang, lowerResult[0]);
        Assert.Equal(2, digitResult.Count);
        Assert.Equal("What a surprising result to discover!", digitResult[0]);
        Assert.Equal("42 people arrived at the auditorium early.", digitResult[1]);
        Assert.Single(punctResult);
        Assert.Equal(punctOnlyTail, punctResult[0]);
    }

    /* Verifies MergeShortSegments exact MinChunkLength (25) and trailing merge cap (140) boundaries */
    [Fact]
    public void SplitIntoSentences_WithShortTrailingMergeBoundaries_RespectsMinLengthAndCap()
    {
        // Arrange
        string exact25First = "First part exact lengths!";
        string longSecond = "Second sentence is also long enough.";
        string seg120 = new string('a', 119) + ".";
        string seg121 = new string('a', 120) + ".";
        string short19 = "B" + new string('b', 17) + ".";
        string seg40 = new string('a', 39) + ".";
        string exact25Tail = "B" + new string('b', 23) + ".";
        string singleShort = "Short tail only.";

        // Act
        List<string> exact25FirstResult = TextSplitter.SplitIntoSentences($"{exact25First} {longSecond}");
        List<string> merge140Result = TextSplitter.SplitIntoSentences($"{seg120} {short19}");
        List<string> noMerge141Result = TextSplitter.SplitIntoSentences($"{seg121} {short19}");
        List<string> exact25TailResult = TextSplitter.SplitIntoSentences($"{seg40} {exact25Tail}");
        List<string> singleShortResult = TextSplitter.SplitIntoSentences(singleShort);

        // Assert
        Assert.Equal(2, exact25FirstResult.Count);
        Assert.Equal(exact25First, exact25FirstResult[0]);
        Assert.Equal(longSecond, exact25FirstResult[1]);
        Assert.Single(merge140Result);
        Assert.Equal($"{seg120} {short19}", merge140Result[0]);
        Assert.Equal(2, noMerge141Result.Count);
        Assert.Equal(seg121, noMerge141Result[0]);
        Assert.Equal(short19, noMerge141Result[1]);
        Assert.Equal(2, exact25TailResult.Count);
        Assert.Equal(seg40, exact25TailResult[0]);
        Assert.Equal(exact25Tail, exact25TailResult[1]);
        Assert.Single(singleShortResult);
        Assert.Equal(singleShort, singleShortResult[0]);
    }

    /* Verifies SplitLongClause rejects 29-char sides and accepts exact 30-char MinClauseLength sides */
    [Fact]
    public void SplitIntoSentences_WithLongClauseMinLengthBoundaries_EnforcesThirtyCharSides()
    {
        // Arrange
        string left29ThenValid = new string('a', 27) + ", " + new string('b', 40) + ", " + new string('c', 40);
        string left30 = new string('a', 28) + ", " + new string('b', 72);
        string right30 = new string('a', 70) + ", " + new string('b', 30);
        string right29 = new string('a', 71) + ", " + new string('b', 29);

        // Act
        List<string> left29Result = TextSplitter.SplitIntoSentences(left29ThenValid);
        List<string> left30Result = TextSplitter.SplitIntoSentences(left30);
        List<string> right30Result = TextSplitter.SplitIntoSentences(right30);
        List<string> right29Result = TextSplitter.SplitIntoSentences(right29);

        // Assert
        Assert.Equal(2, left29Result.Count);
        Assert.Equal(new string('a', 27) + ", " + new string('b', 40) + ",", left29Result[0]);
        Assert.Equal(new string('c', 40), left29Result[1]);
        Assert.Equal(2, left30Result.Count);
        Assert.Equal(new string('a', 28) + ",", left30Result[0]);
        Assert.Equal(new string('b', 72), left30Result[1]);
        Assert.Equal(2, right30Result.Count);
        Assert.Equal(new string('a', 70) + ",", right30Result[0]);
        Assert.Equal(new string('b', 30), right30Result[1]);
        Assert.Single(right29Result);
        Assert.Equal(right29, right29Result[0]);
    }

    /* Verifies earlier valid delimiter wins when multiple distinct clause delimiters appear */
    [Fact]
    public void SplitIntoSentences_WithMultipleClauseDelimiters_PicksEarliestValidDelimiter()
    {
        // Arrange — comma appears in ClauseDelimiters before semicolon, but semicolon is earlier in text
        string input = new string('a', 35) + "; " + new string('b', 30) + ", " + new string('c', 35);

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Equal(2, result.Count);
        Assert.Equal(new string('a', 35) + ";", result[0]);
        Assert.Equal(new string('b', 30) + ", " + new string('c', 35), result[1]);
    }

    /* Verifies SplitLongClause loop exits once remaining length is at or below MaxSentenceLength */
    [Fact]
    public void SplitIntoSentences_WithRepeatedDelimiterAndSecondLoopCheck_StopsAtMaxSentenceLength()
    {
        // Arrange — after splitting at index 42, remaining length is 92 (<= 100) while 134 + 42 > 100
        string input = new string('a', 40) + ", " + new string('b', 40) + ", " + new string('c', 50);

        // Act
        List<string> result = TextSplitter.SplitIntoSentences(input);

        // Assert
        Assert.Equal(2, result.Count);
        Assert.Equal(new string('a', 40) + ",", result[0]);
        Assert.Equal(new string('b', 40) + ", " + new string('c', 50), result[1]);
    }

    /* Verifies hard-chunk fallback exact boundaries, space search cutoff, unbroken tokens, and post-split trimming */
    [Fact]
    public void SplitIntoSentences_WithHardChunkFallbackBoundaries_HandlesSpacesAndUnbrokenTokens()
    {
        // Arrange
        string exact180 = new string('a', 90) + " " + new string('b', 89);
        string spaceAt30 = new string('a', 30) + " " + new string('b', 150);
        string spaceAt31 = new string('a', 31) + " " + new string('b', 149);
        string unbroken200 = new string('x', 200);
        string runOn299 = string.Join(' ', Enumerable.Repeat("word", 60));
        string spaceAtExact180Tail = new string('a', 100) + " " + new string('b', 180);
        string clausePlusTail125 = new string('a', 58) + ", " + new string('b', 50) + " " + new string('c', 74);

        // Act
        List<string> exact180Result = TextSplitter.SplitIntoSentences(exact180);
        List<string> spaceAt30Result = TextSplitter.SplitIntoSentences(spaceAt30);
        List<string> spaceAt31Result = TextSplitter.SplitIntoSentences(spaceAt31);
        List<string> unbrokenResult = TextSplitter.SplitIntoSentences(unbroken200);
        List<string> runOnResult = TextSplitter.SplitIntoSentences(runOn299);
        List<string> exactTailResult = TextSplitter.SplitIntoSentences(spaceAtExact180Tail);
        List<string> clauseTailResult = TextSplitter.SplitIntoSentences(clausePlusTail125);

        // Assert
        Assert.Single(exact180Result);
        Assert.Equal(exact180, exact180Result[0]);
        Assert.Equal(2, spaceAt30Result.Count);
        Assert.Equal(spaceAt30[..180], spaceAt30Result[0]);
        Assert.Equal("b", spaceAt30Result[1]);
        Assert.Equal(2, spaceAt31Result.Count);
        Assert.Equal(new string('a', 31), spaceAt31Result[0]);
        Assert.Equal(new string('b', 149), spaceAt31Result[1]);
        Assert.Equal(2, unbrokenResult.Count);
        Assert.Equal(new string('x', 180), unbrokenResult[0]);
        Assert.Equal(new string('x', 20), unbrokenResult[1]);
        Assert.True(runOnResult.Count >= 3);
        Assert.True(runOnResult[0].Length <= 100);
        Assert.Equal(runOn299, string.Join(' ', runOnResult));
        Assert.Equal(2, exactTailResult.Count);
        Assert.Equal(new string('a', 100), exactTailResult[0]);
        Assert.Equal(new string('b', 180), exactTailResult[1]);
        Assert.Equal(2, clauseTailResult.Count);
        Assert.Equal(new string('a', 58) + ",", clauseTailResult[0]);
        Assert.Equal(new string('b', 50) + " " + new string('c', 74), clauseTailResult[1]);
    }
}
