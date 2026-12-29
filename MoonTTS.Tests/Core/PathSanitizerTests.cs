using MoonTTS.Core.Utilities;
using Xunit;

namespace MoonTTS.Tests.Core;

/* File Structure:
        - PathSanitizerTests (Class)
            - SanitizeFolderName_WithEmptyOrAllInvalidInput_ReturnsDefaultFallback(string input)
            - SanitizeFolderName_WithInvalidCharacters_ReplacesAndTrimsBoundaries()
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

    /* Verifies Windows reserved device names receive the _profile suffix case-insensitively */
    [Theory]
    [InlineData("CON", "CON_profile")]
    [InlineData("con", "con_profile")]
    [InlineData("PRN", "PRN_profile")]
    [InlineData("AUX", "AUX_profile")]
    [InlineData("NUL", "NUL_profile")]
    [InlineData("COM1", "COM1_profile")]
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
