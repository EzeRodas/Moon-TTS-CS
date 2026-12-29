using MoonTTS.Domain.ValueObjects;
using Xunit;

namespace MoonTTS.Tests.Domain;

/* File Structure:
        - ShortcutComboTests (Class)
            - ValidFunctionKeysData() : IEnumerable<object[]>
            - TryParse_WithValidCombos_NormalizesModifiersAndCanonicalOrder(string input, bool expectedCtrl, bool expectedAlt, bool expectedShift, bool expectedWin, string expectedMainKey, string expectedFormatted)
            - TryParse_WithInvalidInputs_ReturnsFalseAndNull(string? input)
            - IsFunctionKey_WithValidKeys_ReturnsTrue(string key)
            - IsFunctionKey_WithInvalidKeys_ReturnsFalse(string? key)
            - Constructor_WithNullOrEmptyMainKey_ThrowsArgumentNullException(string? mainKey)
            - Constructor_WithNonFunctionKeyAndNoModifiers_ThrowsArgumentException(string mainKey)
            - Constructor_WithStandaloneFunctionKey_SucceedsAndNormalizes()
            - EqualityAndHashCode_WithEquivalentCombos_AreEqual()
            - Equality_WithDifferentCombosOrNull_AreNotEqual()
            - TryParse_WithMultipleMainKeys_ReturnsFalse()
*/

/* Unit tests for ShortcutCombo parsing, function-key validation, normalization, and value equality */
public sealed class ShortcutComboTests
{
    /* Provides all valid standalone function keys F1 through F24 in uppercase, lowercase, and padded forms */
    public static IEnumerable<object[]> ValidFunctionKeysData()
    {
        for (int i = 1; i <= 24; i++)
        {
            yield return new object[] { $"F{i}" };
            yield return new object[] { $"f{i}" };
            yield return new object[] { $"  F{i}  " };
        }
    }

    /* Verifies TryParse handles aliases, standalone function keys, whitespace/case normalization, and canonical ToString order */
    [Theory]
    [InlineData("Ctrl+Alt+M", true, true, false, false, "M", "Ctrl+Alt+M")]
    [InlineData("Control+Super+k", true, false, false, true, "K", "Ctrl+Win+K")]
    [InlineData("Shift+Space", false, false, true, false, "SPACE", "Shift+SPACE")]
    [InlineData("F1", false, false, false, false, "F1", "F1")]
    [InlineData("F12", false, false, false, false, "F12", "F12")]
    [InlineData("F24", false, false, false, false, "F24", "F24")]
    [InlineData("  win + shift + alt + ctrl + a  ", true, true, true, true, "A", "Ctrl+Alt+Shift+Win+A")]
    [InlineData("  f7  ", false, false, false, false, "F7", "F7")]
    public void TryParse_WithValidCombos_NormalizesModifiersAndCanonicalOrder(
        string input,
        bool expectedCtrl,
        bool expectedAlt,
        bool expectedShift,
        bool expectedWin,
        string expectedMainKey,
        string expectedFormatted
    )
    {
        // Arrange
        string raw = input;

        // Act
        bool parsed = ShortcutCombo.TryParse(raw, out ShortcutCombo? combo);

        // Assert
        Assert.True(parsed);
        Assert.NotNull(combo);
        Assert.Equal(expectedCtrl, combo.HasCtrl);
        Assert.Equal(expectedAlt, combo.HasAlt);
        Assert.Equal(expectedShift, combo.HasShift);
        Assert.Equal(expectedWin, combo.HasWin);
        Assert.Equal(expectedMainKey, combo.MainKey);
        Assert.Equal(expectedFormatted, combo.ToString());
    }

    /* Verifies TryParse rejects empty, modifier-only, unmodified non-function, and out-of-range function keys */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+Shift")]
    [InlineData("A")]
    [InlineData("F0")]
    [InlineData("F25")]
    public void TryParse_WithInvalidInputs_ReturnsFalseAndNull(string? input)
    {
        // Arrange
        string? raw = input;

        // Act
        bool parsed = ShortcutCombo.TryParse(raw, out ShortcutCombo? combo);

        // Assert
        Assert.False(parsed);
        Assert.Null(combo);
    }

    /* Verifies IsFunctionKey accepts F1 through F24 across uppercase, lowercase, and padded inputs */
    [Theory]
    [MemberData(nameof(ValidFunctionKeysData))]
    public void IsFunctionKey_WithValidKeys_ReturnsTrue(string key)
    {
        // Arrange
        string candidate = key;

        // Act
        bool isFunctionKey = ShortcutCombo.IsFunctionKey(candidate);

        // Assert
        Assert.True(isFunctionKey);
    }

    /* Verifies IsFunctionKey rejects out-of-range, malformed, empty, and null inputs */
    [Theory]
    [InlineData("F0")]
    [InlineData("F25")]
    [InlineData("F")]
    [InlineData("A1")]
    [InlineData("")]
    [InlineData(null)]
    public void IsFunctionKey_WithInvalidKeys_ReturnsFalse(string? key)
    {
        // Arrange
        string? candidate = key;

        // Act
        bool isFunctionKey = ShortcutCombo.IsFunctionKey(candidate);

        // Assert
        Assert.False(isFunctionKey);
    }

    /* Verifies constructor throws ArgumentNullException when mainKey is null or empty */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Constructor_WithNullOrEmptyMainKey_ThrowsArgumentNullException(string? mainKey)
    {
        // Arrange
        bool ctrl = true;

        // Act
        Action act = () => _ = new ShortcutCombo(ctrl, false, false, false, mainKey!);

        // Assert
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(act);
        Assert.Equal("mainKey", ex.ParamName);
        Assert.Contains("The shortcut must contain a main key.", ex.Message, StringComparison.Ordinal);
    }

    /* Verifies constructor throws ArgumentException when no modifier is present and mainKey is not F1-F24 */
    [Theory]
    [InlineData("A")]
    [InlineData("Space")]
    [InlineData("F0")]
    [InlineData("F25")]
    public void Constructor_WithNonFunctionKeyAndNoModifiers_ThrowsArgumentException(string mainKey)
    {
        // Arrange
        string key = mainKey;

        // Act
        Action act = () => _ = new ShortcutCombo(false, false, false, false, key);

        // Assert
        ArgumentException ex = Assert.Throws<ArgumentException>(act);
        Assert.Equal("mainKey", ex.ParamName);
        Assert.Equal(
            "The shortcut must contain at least one modifier key (Ctrl, Alt, Shift, or Win) or be a standalone function key (F1-F24). (Parameter 'mainKey')",
            ex.Message
        );
    }

    /* Verifies constructor accepts a standalone function key without modifiers and normalizes MainKey */
    [Fact]
    public void Constructor_WithStandaloneFunctionKey_SucceedsAndNormalizes()
    {
        // Arrange
        string rawKey = "  f12 ";

        // Act
        var combo = new ShortcutCombo(false, false, false, false, rawKey);

        // Assert
        Assert.False(combo.HasCtrl);
        Assert.False(combo.HasAlt);
        Assert.False(combo.HasShift);
        Assert.False(combo.HasWin);
        Assert.Equal("F12", combo.MainKey);
        Assert.Equal("F12", combo.ToString());
    }

    /* Verifies value equality, operators, object.Equals, and GetHashCode agree for equivalent combos */
    [Fact]
    public void EqualityAndHashCode_WithEquivalentCombos_AreEqual()
    {
        // Arrange
        var left = new ShortcutCombo(true, true, false, false, "m");
        var right = new ShortcutCombo(true, true, false, false, " M ");

        // Act
        bool typedEquals = left.Equals(right);
        bool objectEquals = left.Equals((object)right);
        bool sameRefEquals = left.Equals(left);
        bool eqOperator = left == right;
        bool neqOperator = left != right;

        // Assert
        Assert.True(typedEquals);
        Assert.True(objectEquals);
        Assert.True(sameRefEquals);
        Assert.True(eqOperator);
        Assert.False(neqOperator);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    /* Verifies value inequality holds across different modifiers, keys, null, and non-ShortcutCombo objects */
    [Fact]
    public void Equality_WithDifferentCombosOrNull_AreNotEqual()
    {
        // Arrange
        var baseCombo = new ShortcutCombo(true, false, false, false, "M");
        var differentKey = new ShortcutCombo(true, false, false, false, "K");
        var differentModifier = new ShortcutCombo(true, true, false, false, "M");

        // Act
        ShortcutCombo? nullCombo = null;
        bool diffKeyEquals = baseCombo.Equals(differentKey);
        bool diffModEquals = baseCombo.Equals(differentModifier);
        bool otherObjectEquals = baseCombo.Equals((object)"Ctrl+M");
        bool nullTypedEquals = baseCombo.Equals(nullCombo);
        bool eqOperatorNull = baseCombo == null;
        bool neqOperatorDiff = baseCombo != differentKey;

        // Assert
        Assert.False(diffKeyEquals);
        Assert.False(diffModEquals);
        Assert.False(nullTypedEquals);
        Assert.False(otherObjectEquals);
        Assert.False(eqOperatorNull);
        Assert.True(neqOperatorDiff);
    }

    /* Verifies TryParse returns false when multiple non-modifier keys appear in the combo */
    [Fact]
    public void TryParse_WithMultipleMainKeys_ReturnsFalse()
    {
        // Arrange
        string input = "Ctrl+A+B";

        // Act
        bool parsed = ShortcutCombo.TryParse(input, out ShortcutCombo? combo);

        // Assert
        Assert.False(parsed);
        Assert.Null(combo);
    }
}
