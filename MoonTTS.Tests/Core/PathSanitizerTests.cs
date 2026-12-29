using MoonTTS.Core.Utilities;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - PathSanitizerTests (Class)
            - SanitizeFolderName_WithEmptyOrAllInvalidInput_ReturnsDefaultFallback(string input)
            - SanitizeFolderName_WithInvalidCharacters_ReplacesAndTrimsBoundaries()
            - SanitizeFolderName_WithNullCharacter_ReplacesWithUnderscore()
            - SanitizeFolderName_WithReservedWindowsNames_AppendsProfileSuffix(string input, string expected)
            - SanitizeFolderName_WithNormalOrPrefixOfReservedName_PreservesName(string input)
            - SanitizeFolderName_WithConsecutiveInvalidChars_CollapsesUnderscores(string input, string expected)
*/

/* Unit tests for PathSanitizer folder name safety across operating systems */
public sealed class PathSanitizerTests
{
    /* Verifies empty, whitespace, dot-only, and invalid-only strings fall back to DefaultFallbackName */
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData("///\\\\\\")]
    [InlineData("___")]
    public void SanitizeFolderName_WithEmptyOrAllInvalidInput_ReturnsDefaultFallback(string input)
    {
        // Arrange / Act
        string result = PathSanitizer.SanitizeFolderName(input);

        // Assert
        Assert.Equal(PathSanitizer.DefaultFallbackName, result);
    }

    /* Verifies path separators and illegal characters are replaced and leading/trailing punctuation trimmed */
    [Fact]
    public void SanitizeFolderName_WithInvalidCharacters_ReplacesAndTrimsBoundaries()
    {
        // Arrange
        string raw = "  ..my:bad*file?name\"<>|..  ";

        // Act
        string result = PathSanitizer.SanitizeFolderName(raw);

        // Assert
        Assert.Equal("my_bad_file_name", result);
    }

    /* Verifies the null character from Path.GetInvalidFileNameChars() is replaced with an underscore */
    [Fact]
    public void SanitizeFolderName_WithNullCharacter_ReplacesWithUnderscore()
    {
        // Arrange
        string raw = "foo\0bar";

        // Act
        string result = PathSanitizer.SanitizeFolderName(raw);

        // Assert
        Assert.Equal("foo_bar", result);
    }

    /* Verifies all 22 Windows reserved device names receive the _profile suffix case-insensitively */
    [Theory]
    [InlineData("CON", "CON_profile")]
    [InlineData("con", "con_profile")]
    [InlineData("PRN", "PRN_profile")]
    [InlineData("AUX", "AUX_profile")]
    [InlineData("NUL", "NUL_profile")]
    [InlineData("COM1", "COM1_profile")]
    [InlineData("COM2", "COM2_profile")]
    [InlineData("COM3", "COM3_profile")]
    [InlineData("COM4", "COM4_profile")]
    [InlineData("COM5", "COM5_profile")]
    [InlineData("COM6", "COM6_profile")]
    [InlineData("COM7", "COM7_profile")]
    [InlineData("COM8", "COM8_profile")]
    [InlineData("COM9", "COM9_profile")]
    [InlineData("LPT1", "LPT1_profile")]
    [InlineData("LPT2", "LPT2_profile")]
    [InlineData("LPT3", "LPT3_profile")]
    [InlineData("LPT4", "LPT4_profile")]
    [InlineData("LPT5", "LPT5_profile")]
    [InlineData("LPT6", "LPT6_profile")]
    [InlineData("LPT7", "LPT7_profile")]
    [InlineData("LPT8", "LPT8_profile")]
    [InlineData("LPT9", "LPT9_profile")]
    public void SanitizeFolderName_WithReservedWindowsNames_AppendsProfileSuffix(string input, string expected)
    {
        // Arrange / Act
        string result = PathSanitizer.SanitizeFolderName(input);

        // Assert
        Assert.Equal(expected, result);
    }

    /* Verifies normal names and names merely starting with reserved tokens remain unchanged */
    [Theory]
    [InlineData("Default")]
    [InlineData("Console")]
    [InlineData("Gaming Profile")]
    public void SanitizeFolderName_WithNormalOrPrefixOfReservedName_PreservesName(string input)
    {
        // Arrange / Act
        string result = PathSanitizer.SanitizeFolderName(input);

        // Assert
        Assert.Equal(input, result);
    }

    /* Verifies consecutive invalid characters collapse into a single underscore */
    [Theory]
    [InlineData("a///b", "a_b")]
    [InlineData("foo___bar", "foo_bar")]
    public void SanitizeFolderName_WithConsecutiveInvalidChars_CollapsesUnderscores(string input, string expected)
    {
        // Arrange / Act
        string result = PathSanitizer.SanitizeFolderName(input);

        // Assert
        Assert.Equal(expected, result);
    }
}
