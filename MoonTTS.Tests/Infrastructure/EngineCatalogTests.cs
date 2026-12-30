using MoonTTS.Domain.ValueObjects;
using MoonTTS.Engine.Protocol;
using MoonTTS.Infrastructure.Tts;
using MoonTTS.Tests.Attributes;
using MoonTTS.Tests.Fakes;
using Xunit;

namespace MoonTTS.Tests.Infrastructure;

/* File Structure:
        - EngineCatalogTests (Class)
            - _pathProvider
            - EngineCatalogTests()
            - Dispose()
            - GetEnginesDir()
            - WriteManifest(string folderName, string json)
            - GetEngines_WithValidManifests_DiscoversSortedEnginesAndPopulatesMetadata()
            - LookupMethods_WithExactShortAmbiguousAndBlankQueries_ReturnExpectedMatches()
            - GetEngines_WithMissingInvalidCorruptOrDuplicateManifests_SkipsBrokenAndKeepsValid()
            - GetEngines_WithExecutablePathTraversal_RejectsEscapingEngine()
            - Refresh_AfterNewEngineFolderAdded_DiscoversNewEngine()
            - GetEngines_WhenPathProviderFails_ReturnsEmptyListWithoutThrowing()
            - GetEngines_WhenExplicitDirectoryDoesNotExist_ReturnsEmptyList()
            - GetEngines_WhenManifestHasNullModelsArray_SkipsInvalidEngineWithoutThrowing()
            - GetEngines_WhenManifestModelHasNullDownloadFiles_SkipsInvalidEngineWithoutThrowing()
            - GetEngines_WhenExecutableIsSymlinkPointingOutsideEngineFolder_RejectsEngine()
            - GetEngines_WhenManifestModelsContainNullEntry_SkipsNullAndValidatesRemainingModels()
            - GetEngines_WhenExecutableIsChainedSymlinkEscapingEngineFolder_RejectsEngine()
            - RepoEngineManifests_PinAllUrlsAndProvideValidSha256Checksums()
*/

/* Unit tests for EngineCatalog manifest discovery, lookup semantics, traversal protection, and refresh caching */
public sealed class EngineCatalogTests : IDisposable
{
    /* Isolated temporary directory provider for each test instance */
    private readonly TestPathProvider _pathProvider;

    /* Initializes an isolated temporary root directory */
    public EngineCatalogTests()
    {
        _pathProvider = new TestPathProvider();
    }

    /* Deletes the temporary directory created for the test */
    public void Dispose() => _pathProvider.Dispose();

    /* Resolves the active temporary engines directory path */
    private string GetEnginesDir()
    {
        var result = _pathProvider.GetEnginesDirectory();
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value);
        return result.Value;
    }

    /* Creates an engine folder and writes its engine.json manifest */
    private string WriteManifest(string folderName, string json)
    {
        string engineDir = Path.Combine(GetEnginesDir(), folderName);
        Directory.CreateDirectory(engineDir);
        File.WriteAllText(Path.Combine(engineDir, EngineManifest.FileName), json);
        return engineDir;
    }

    /* Verifies valid engine.json folders are discovered in sorted order with full and fallback ModelMetadata */
    [Fact]
    public void GetEngines_WithValidManifests_DiscoversSortedEnginesAndPopulatesMetadata()
    {
        // Arrange
        string zetaDir = WriteManifest("z-folder", """
        {
          "id": "zeta",
          "executable": "zeta-worker",
          "models": [
            { "id": "   ", "displayName": "Ignored Blank" },
            { "id": "basic" }
          ]
        }
        """);

        string alphaDir = WriteManifest("a-folder", """
        {
          "id": "alpha",
          "displayName": "Alpha Engine",
          "executable": "bin/alpha-worker",
          "models": [
            {
              "id": "v1",
              "displayName": "Alpha V1",
              "size": 250,
              "ramUsage": 1024,
              "cpuUsage": "Medium",
              "languages": ["en-US", "es-ES"],
              "downloadFiles": {
                "model.onnx": "https://example.com/model.onnx",
                "tokens.txt": "https://example.com/tokens.txt"
              },
              "fileChecksums": {
                "MODEL.ONNX": "sha256-abc",
                "tokens.txt": "sha256-def"
              }
            }
          ]
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();
        var availableModels = sut.GetAvailableModels().ToList();

        // Assert
        Assert.Equal(2, engines.Count);

        var first = engines[0];
        Assert.Equal("alpha", first.Id);
        Assert.Equal("Alpha Engine", first.DisplayName);
        Assert.Equal(alphaDir, first.RootDirectory);
        Assert.Equal(Path.GetFullPath(Path.Combine(alphaDir, "bin/alpha-worker")), first.ExecutablePath);
        var alphaModel = Assert.Single(first.Models);
        Assert.Equal(new ModelId("alpha", "v1"), alphaModel.Id);
        Assert.Equal("Alpha V1", alphaModel.DisplayName);
        Assert.Equal(250, alphaModel.Size);
        Assert.Equal(1024, alphaModel.RamUsage);
        Assert.Equal("Medium", alphaModel.CpuUsage);
        Assert.NotNull(alphaModel.Languages);
        Assert.Equal(new[] { "en-US", "es-ES" }, alphaModel.Languages);
        Assert.Equal("https://example.com/model.onnx", alphaModel.DownloadFiles["model.onnx"]);
        Assert.Equal("https://example.com/tokens.txt", alphaModel.DownloadFiles["tokens.txt"]);
        Assert.NotNull(alphaModel.FileChecksums);
        Assert.Equal("sha256-abc", alphaModel.FileChecksums["model.onnx"]);
        Assert.Equal("sha256-def", alphaModel.FileChecksums["TOKENS.TXT"]);

        var second = engines[1];
        Assert.Equal("zeta", second.Id);
        Assert.Equal("zeta", second.DisplayName);
        Assert.Equal(zetaDir, second.RootDirectory);
        Assert.Equal(Path.GetFullPath(Path.Combine(zetaDir, "zeta-worker")), second.ExecutablePath);
        var zetaModel = Assert.Single(second.Models);
        Assert.Equal(new ModelId("zeta", "basic"), zetaModel.Id);
        Assert.Equal("basic", zetaModel.DisplayName);
        Assert.Null(zetaModel.Size);
        Assert.Null(zetaModel.RamUsage);
        Assert.Null(zetaModel.CpuUsage);
        Assert.Null(zetaModel.Languages);
        Assert.Null(zetaModel.FileChecksums);
        Assert.Empty(zetaModel.DownloadFiles);

        Assert.Equal(2, availableModels.Count);
    }

    /* Verifies GetEngine, GetModelMetadata, and FindModel across exact, short, ambiguous, and blank queries */
    [Fact]
    public void LookupMethods_WithExactShortAmbiguousAndBlankQueries_ReturnExpectedMatches()
    {
        // Arrange
        WriteManifest("kokoro", """
        {
          "id": "kokoro",
          "displayName": "Kokoro",
          "executable": "worker",
          "models": [
            { "id": "af-v1", "displayName": "AF V1" },
            { "id": "shared", "displayName": "Kokoro Shared" }
          ]
        }
        """);

        WriteManifest("piper", """
        {
          "id": "piper",
          "displayName": "Piper",
          "executable": "worker",
          "models": [
            { "id": "amy", "displayName": "Amy" },
            { "id": "shared", "displayName": "Piper Shared" }
          ]
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act & Assert - GetEngine (exact Ordinal match)
        var kokoroEngine = sut.GetEngine("kokoro");
        Assert.NotNull(kokoroEngine);
        Assert.Equal("Kokoro", kokoroEngine.DisplayName);
        Assert.Null(sut.GetEngine("KOKORO"));
        Assert.Null(sut.GetEngine("unknown"));

        // Act & Assert - GetModelMetadata
        Assert.Null(sut.GetModelMetadata(ModelId.Unselected));
        Assert.Null(sut.GetModelMetadata(new ModelId("kokoro", "missing")));
        var meta = sut.GetModelMetadata(new ModelId("kokoro", "af-v1"));
        Assert.NotNull(meta);
        Assert.Equal("AF V1", meta.DisplayName);

        // Act & Assert - FindModel
        var exactCaseInsensitive = sut.FindModel("  KOKORO/AF-V1  ");
        Assert.NotNull(exactCaseInsensitive);
        Assert.Equal(new ModelId("kokoro", "af-v1"), exactCaseInsensitive.Id);

        var unambiguousShort = sut.FindModel("AMY");
        Assert.NotNull(unambiguousShort);
        Assert.Equal(new ModelId("piper", "amy"), unambiguousShort.Id);

        var disambiguated = sut.FindModel("PIPER/SHARED");
        Assert.NotNull(disambiguated);
        Assert.Equal(new ModelId("piper", "shared"), disambiguated.Id);

        Assert.Null(sut.FindModel("shared"));
        Assert.Null(sut.FindModel(string.Empty));
        Assert.Null(sut.FindModel("   "));
        Assert.Null(sut.FindModel(null!));
        Assert.Null(sut.FindModel("nonexistent"));
    }

    /* Verifies folders without manifests, invalid manifests, corrupt JSON, and duplicate engine IDs are skipped without hiding valid engines */
    [Fact]
    public void GetEngines_WithMissingInvalidCorruptOrDuplicateManifests_SkipsBrokenAndKeepsValid()
    {
        // Arrange
        Directory.CreateDirectory(Path.Combine(GetEnginesDir(), "01-no-manifest"));

        WriteManifest("02-missing-id", """
        {
          "id": "   ",
          "executable": "worker"
        }
        """);

        WriteManifest("03-slash-in-id", """
        {
          "id": "bad/id",
          "executable": "worker"
        }
        """);

        WriteManifest("04-missing-executable", """
        {
          "id": "missing-exe",
          "executable": ""
        }
        """);

        WriteManifest("05-corrupt-json", "{ broken json !!!");

        WriteManifest("06-first-dup", """
        {
          "id": "dup-engine",
          "displayName": "First Winner",
          "executable": "worker-1"
        }
        """);

        WriteManifest("07-second-dup", """
        {
          "id": "dup-engine",
          "displayName": "Second Duplicate",
          "executable": "worker-2"
        }
        """);

        WriteManifest("08-valid-sibling", """
        {
          "id": "valid-sibling",
          "displayName": "Valid Sibling",
          "executable": "worker"
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        Assert.Equal(2, engines.Count);
        Assert.Equal("dup-engine", engines[0].Id);
        Assert.Equal("First Winner", engines[0].DisplayName);
        Assert.Equal("valid-sibling", engines[1].Id);
    }

    /* Verifies executable paths attempting directory traversal outside the engine folder are rejected */
    [Fact]
    public void GetEngines_WithExecutablePathTraversal_RejectsEscapingEngine()
    {
        // Arrange
        WriteManifest("01-parent-escape", """
        {
          "id": "evil-parent",
          "executable": "../evil"
        }
        """);

        WriteManifest("02-sibling-escape", """
        {
          "id": "evil-sibling",
          "executable": "../03-valid/worker"
        }
        """);

        WriteManifest("03-valid", """
        {
          "id": "safe-engine",
          "executable": "bin/worker"
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        var valid = Assert.Single(engines);
        Assert.Equal("safe-engine", valid.Id);
    }

    /* Verifies Refresh re-scans disk and picks up engine folders added after the initial scan */
    [Fact]
    public void Refresh_AfterNewEngineFolderAdded_DiscoversNewEngine()
    {
        // Arrange
        WriteManifest("01-alpha", """
        {
          "id": "alpha",
          "executable": "worker",
          "models": [ { "id": "a1" } ]
        }
        """);

        var sut = new EngineCatalog(_pathProvider);
        Assert.Single(sut.GetEngines());

        WriteManifest("02-beta", """
        {
          "id": "beta",
          "executable": "worker",
          "models": [ { "id": "b1" } ]
        }
        """);

        // Cached list should still contain only alpha prior to Refresh
        Assert.Single(sut.GetEngines());

        // Act
        sut.Refresh();
        var refreshed = sut.GetEngines();

        // Assert
        Assert.Equal(2, refreshed.Count);
        Assert.NotNull(sut.GetEngine("beta"));
        Assert.NotNull(sut.FindModel("b1"));
    }

    /* Verifies IPathProvider failure yields an empty catalog without throwing */
    [Fact]
    public void GetEngines_WhenPathProviderFails_ReturnsEmptyListWithoutThrowing()
    {
        // Arrange
        _pathProvider.FailureMessage = "Engines root unavailable";
        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();
        var models = sut.GetAvailableModels().ToList();

        // Assert
        Assert.Empty(engines);
        Assert.Empty(models);
        Assert.Null(sut.GetEngine("alpha"));
        Assert.Null(sut.FindModel("alpha/v1"));
    }

    /* Verifies explicit-directory constructor returns empty cleanly when the target directory does not exist */
    [Fact]
    public void GetEngines_WhenExplicitDirectoryDoesNotExist_ReturnsEmptyList()
    {
        // Arrange
        string missingDir = Path.Combine(_pathProvider.RootDirectory, "does-not-exist");
        var sut = new EngineCatalog(missingDir);

        // Act
        var engines = sut.GetEngines();

        // Assert
        Assert.Empty(engines);
    }

    /* Verifies TryLoadEngine skips manifests with a null models array without throwing */
    [Fact]
    public void GetEngines_WhenManifestHasNullModelsArray_SkipsInvalidEngineWithoutThrowing()
    {
        // Arrange
        WriteManifest("01-null-models", """
        {
          "id": "broken-null-models",
          "executable": "worker",
          "models": null
        }
        """);

        WriteManifest("02-valid", """
        {
          "id": "valid-engine",
          "executable": "worker",
          "models": [ { "id": "m1" } ]
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        var valid = Assert.Single(engines);
        Assert.Equal("valid-engine", valid.Id);
        Assert.DoesNotContain(engines, e => e.Id == "broken-null-models");
    }

    /* Verifies TryLoadEngine skips manifests whose models have a null downloadFiles map without throwing */
    [Fact]
    public void GetEngines_WhenManifestModelHasNullDownloadFiles_SkipsInvalidEngineWithoutThrowing()
    {
        // Arrange
        WriteManifest("01-null-downloads", """
        {
          "id": "broken-null-downloads",
          "executable": "worker",
          "models": [
            {
              "id": "m1",
              "downloadFiles": null
            }
          ]
        }
        """);

        WriteManifest("02-valid", """
        {
          "id": "valid-engine",
          "executable": "worker",
          "models": [ { "id": "m1" } ]
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        var valid = Assert.Single(engines);
        Assert.Equal("valid-engine", valid.Id);
        Assert.DoesNotContain(engines, e => e.Id == "broken-null-downloads");
    }

    /* Verifies TryResolveExecutable rejects symlinks whose final target escapes the engine folder */
    [OsFact(TargetOs.Unix)]
    public void GetEngines_WhenExecutableIsSymlinkPointingOutsideEngineFolder_RejectsEngine()
    {
        // Arrange
        string outsideExecutable = Path.Combine(_pathProvider.RootDirectory, "outside-worker");
        File.WriteAllText(outsideExecutable, "external payload");

        string symlinkEngineDir = WriteManifest("01-symlink-escape", """
        {
          "id": "symlink-escape",
          "executable": "worker-link"
        }
        """);

        string symlinkPath = Path.Combine(symlinkEngineDir, "worker-link");
        File.CreateSymbolicLink(symlinkPath, outsideExecutable);

        WriteManifest("02-valid", """
        {
          "id": "valid-engine",
          "executable": "worker"
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        var valid = Assert.Single(engines);
        Assert.Equal("valid-engine", valid.Id);
        Assert.DoesNotContain(engines, e => e.Id == "symlink-escape");
    }

    /* Verifies a null entry inside a manifest models array does not throw and remaining models are still validated */
    [Fact]
    public void GetEngines_WhenManifestModelsContainNullEntry_SkipsNullAndValidatesRemainingModels()
    {
        // Arrange
        WriteManifest("01-null-and-invalid", """
        {
          "id": "null-and-invalid",
          "executable": "worker",
          "models": [
            null,
            {
              "id": "broken-model",
              "downloadFiles": null
            }
          ]
        }
        """);

        WriteManifest("02-null-and-valid", """
        {
          "id": "null-and-valid",
          "executable": "worker",
          "models": [
            null,
            {
              "id": "   ",
              "downloadFiles": null
            },
            {
              "id": "valid-model",
              "displayName": "Valid Model",
              "downloadFiles": {}
            }
          ]
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        var validEngine = Assert.Single(engines);
        Assert.Equal("null-and-valid", validEngine.Id);
        Assert.DoesNotContain(engines, e => e.Id == "null-and-invalid");

        var model = Assert.Single(validEngine.Models);
        Assert.Equal(new ModelId("null-and-valid", "valid-model"), model.Id);
        Assert.Equal("Valid Model", model.DisplayName);
    }

    /* Verifies TryResolveExecutable follows chained symlinks to their final target and rejects chains escaping the engine folder */
    [OsFact(TargetOs.Unix)]
    public void GetEngines_WhenExecutableIsChainedSymlinkEscapingEngineFolder_RejectsEngine()
    {
        // Arrange
        string outsideExecutable = Path.Combine(_pathProvider.RootDirectory, "outside-chain-target");
        File.WriteAllText(outsideExecutable, "external payload");

        string chainedEngineDir = WriteManifest("01-chained-symlink", """
        {
          "id": "chained-escape",
          "executable": "link1"
        }
        """);

        string link2Path = Path.Combine(chainedEngineDir, "link2");
        string link1Path = Path.Combine(chainedEngineDir, "link1");
        File.CreateSymbolicLink(link2Path, outsideExecutable);
        File.CreateSymbolicLink(link1Path, link2Path);

        WriteManifest("02-valid", """
        {
          "id": "valid-engine",
          "executable": "worker"
        }
        """);

        var sut = new EngineCatalog(_pathProvider);

        // Act
        var engines = sut.GetEngines();

        // Assert
        var valid = Assert.Single(engines);
        Assert.Equal("valid-engine", valid.Id);
        Assert.DoesNotContain(engines, e => e.Id == "chained-escape");
    }

    /* Verifies every shipped engine manifest pins immutable URLs and provides a valid 64-char SHA-256 checksum per file */
    [Fact]
    public void RepoEngineManifests_PinAllUrlsAndProvideValidSha256Checksums()
    {
        // Locate repository root relative to test output directory
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "MoonTTS.slnx")))
            dir = Directory.GetParent(dir)?.FullName;

        Assert.NotNull(dir);
        string[] engineFolders = ["Kokoro", "Kitten", "Mbrola"];
        int totalFilesVerified = 0;

        foreach (string folder in engineFolders)
        {
            string manifestPath = Path.Combine(dir!, "Engines", folder, EngineManifest.FileName);
            Assert.True(File.Exists(manifestPath), $"Missing manifest: {manifestPath}");

            string engineDir = Path.Combine(GetEnginesDir(), folder.ToLowerInvariant());
            Directory.CreateDirectory(engineDir);
            File.Copy(manifestPath, Path.Combine(engineDir, EngineManifest.FileName), overwrite: true);
        }

        var catalog = new EngineCatalog(_pathProvider);
        var engines = catalog.GetEngines();
        Assert.Equal(engineFolders.Length, engines.Count);

        foreach (var engine in engines)
        {
            foreach (var model in engine.Models)
            {
                Assert.NotNull(model.FileChecksums);
                foreach (var (fileName, url) in model.DownloadFiles)
                {
                    Assert.DoesNotContain("/main/", url, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("/master/", url, StringComparison.OrdinalIgnoreCase);
                    Assert.True(
                        model.FileChecksums!.TryGetValue(fileName, out string? sha256)
                        && !string.IsNullOrEmpty(sha256)
                        && sha256.Length == 64
                        && sha256.All(Uri.IsHexDigit),
                        $"Missing or invalid SHA-256 checksum for '{engine.Id}/{model.Id.ModelName}/{fileName}'.");
                    totalFilesVerified++;
                }
            }
        }

        Assert.True(totalFilesVerified >= 100);
    }
}
