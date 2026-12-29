using MoonTTS.Domain.ValueObjects;
using Xunit;

namespace MoonTTS.Tests.Domain;

/* File Structure:
        - ModelIdTests (Class)
            - Unselected_DefaultState_HasEmptyPartsAndIsUnselected()
            - DefaultStruct_WithoutArguments_EqualsUnselected()
            - Constructor_WithValidParts_SetsPropertiesAndFormatsToString()
            - Constructor_WithNestedSlashInModelName_PreservesModelName()
            - Constructor_WithInvalidEngineId_ThrowsArgumentException(string? engineId)
            - Constructor_WithInvalidModelName_ThrowsArgumentException(string? modelName)
            - TryParse_WithValidId_ReturnsTrueAndParsesParts(string input, string expectedEngine, string expectedModel)
            - TryParse_WithNullOrWhitespace_ReturnsTrueAndUnselected(string? input)
            - TryParse_WithMalformedInput_ReturnsFalseAndUnselected(string input)
            - EqualityAndGetHashCode_WithMatchingIds_AreEqual()
            - Equality_WithMismatchedIds_AreNotEqual()
*/

/* Unit tests for ModelId value object parsing, validation, and equality */
public sealed class ModelIdTests
{
    /* Verifies ModelId.Unselected reports unselected state with empty segments */
    [Fact]
    public void Unselected_DefaultState_HasEmptyPartsAndIsUnselected()
    {
        // Arrange
        ModelId unselected = ModelId.Unselected;

        // Act
        string formatted = unselected.ToString();

        // Assert
        Assert.True(unselected.IsUnselected);
        Assert.Equal(string.Empty, unselected.EngineId);
        Assert.Equal(string.Empty, unselected.ModelName);
        Assert.Equal(string.Empty, formatted);
    }

    /* Verifies default(ModelId) behaves identically to ModelId.Unselected */
    [Fact]
    public void DefaultStruct_WithoutArguments_EqualsUnselected()
    {
        // Arrange
        ModelId defaultValue = default;

        // Act
        bool equalsUnselected = defaultValue == ModelId.Unselected;

        // Assert
        Assert.True(equalsUnselected);
        Assert.True(defaultValue.IsUnselected);
        Assert.Equal(ModelId.Unselected.GetHashCode(), defaultValue.GetHashCode());
    }

    /* Verifies valid engineId and modelName populate properties and format as engineId/modelName */
    [Fact]
    public void Constructor_WithValidParts_SetsPropertiesAndFormatsToString()
    {
        // Arrange
        string engineId = "kokoro";
        string modelName = "v1";

        // Act
        var modelId = new ModelId(engineId, modelName);

        // Assert
        Assert.False(modelId.IsUnselected);
        Assert.Equal("kokoro", modelId.EngineId);
        Assert.Equal("v1", modelId.ModelName);
        Assert.Equal("kokoro/v1", modelId.ToString());
    }

    /* Verifies model names containing slashes are preserved while engineId remains the prefix */
    [Fact]
    public void Constructor_WithNestedSlashInModelName_PreservesModelName()
    {
        // Arrange
        string engineId = "engine";
        string modelName = "sub/model";

        // Act
        var modelId = new ModelId(engineId, modelName);

        // Assert
        Assert.False(modelId.IsUnselected);
        Assert.Equal("engine", modelId.EngineId);
        Assert.Equal("sub/model", modelId.ModelName);
        Assert.Equal("engine/sub/model", modelId.ToString());
    }

    /* Verifies null, empty, whitespace, or slash-containing engineId throws ArgumentException */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("kok/oro")]
    public void Constructor_WithInvalidEngineId_ThrowsArgumentException(string? engineId)
    {
        // Arrange
        string modelName = "v1";

        // Act
        Action act = () => _ = new ModelId(engineId!, modelName);

        // Assert
        ArgumentException ex = Assert.Throws<ArgumentException>(act);
        Assert.Equal("engineId", ex.ParamName);
        Assert.Equal($"Invalid engine id '{engineId}'. (Parameter 'engineId')", ex.Message);
    }

    /* Verifies null, empty, or whitespace modelName throws ArgumentException */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Constructor_WithInvalidModelName_ThrowsArgumentException(string? modelName)
    {
        // Arrange
        string engineId = "kokoro";

        // Act
        Action act = () => _ = new ModelId(engineId, modelName!);

        // Assert
        ArgumentException ex = Assert.Throws<ArgumentException>(act);
        Assert.Equal("modelName", ex.ParamName);
        Assert.Equal("Model name cannot be empty. (Parameter 'modelName')", ex.Message);
    }

    /* Verifies TryParse parses standard and nested-slash model identifiers */
    [Theory]
    [InlineData("kokoro/v1", "kokoro", "v1")]
    [InlineData("engine/sub/model", "engine", "sub/model")]
    public void TryParse_WithValidId_ReturnsTrueAndParsesParts(
        string input,
        string expectedEngine,
        string expectedModel
    )
    {
        // Arrange
        string value = input;

        // Act
        bool parsed = ModelId.TryParse(value, out ModelId modelId);

        // Assert
        Assert.True(parsed);
        Assert.False(modelId.IsUnselected);
        Assert.Equal(expectedEngine, modelId.EngineId);
        Assert.Equal(expectedModel, modelId.ModelName);
        Assert.Equal(input, modelId.ToString());
    }

    /* Verifies TryParse treats null, empty, and whitespace strings as Unselected */
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_WithNullOrWhitespace_ReturnsTrueAndUnselected(string? input)
    {
        // Arrange
        string? value = input;

        // Act
        bool parsed = ModelId.TryParse(value, out ModelId modelId);

        // Assert
        Assert.True(parsed);
        Assert.True(modelId.IsUnselected);
        Assert.Equal(ModelId.Unselected, modelId);
    }

    /* Verifies TryParse rejects malformed inputs and outputs Unselected */
    [Theory]
    [InlineData("/model")]
    [InlineData("/v1")]
    [InlineData("engine/")]
    [InlineData("kokoro/")]
    [InlineData("noslash")]
    [InlineData("  /model")]
    [InlineData("engine/  ")]
    public void TryParse_WithMalformedInput_ReturnsFalseAndUnselected(string input)
    {
        // Arrange
        string value = input;

        // Act
        bool parsed = ModelId.TryParse(value, out ModelId modelId);

        // Assert
        Assert.False(parsed);
        Assert.True(modelId.IsUnselected);
        Assert.Equal(ModelId.Unselected, modelId);
    }

    /* Verifies value equality and GetHashCode match for identical ModelId values */
    [Fact]
    public void EqualityAndGetHashCode_WithMatchingIds_AreEqual()
    {
        // Arrange
        var left = new ModelId("kokoro", "v1");
        var right = new ModelId("kokoro", "v1");

        // Act
        bool equalsMethod = left.Equals(right);
        bool equalsOperator = left == right;
        bool notEqualsOperator = left != right;

        // Assert
        Assert.True(equalsMethod);
        Assert.True(equalsOperator);
        Assert.False(notEqualsOperator);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    /* Verifies ModelId instances with different engines, models, or Unselected are unequal */
    [Fact]
    public void Equality_WithMismatchedIds_AreNotEqual()
    {
        // Arrange
        var baseId = new ModelId("kokoro", "v1");
        var differentModel = new ModelId("kokoro", "v2");
        var differentEngine = new ModelId("piper", "v1");
        ModelId unselected = ModelId.Unselected;

        // Act
        bool sameEngineDiffModel = baseId == differentModel;
        bool diffEngineSameModel = baseId == differentEngine;
        bool comparedToUnselected = baseId == unselected;

        // Assert
        Assert.False(sameEngineDiffModel);
        Assert.False(diffEngineSameModel);
        Assert.False(comparedToUnselected);
        Assert.True(baseId != differentModel);
        Assert.True(baseId != differentEngine);
        Assert.True(baseId != unselected);
    }
}
